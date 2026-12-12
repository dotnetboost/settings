using DotNetBoost.Settings.API;
using DotNetBoost.Settings.Core;
using DotNetBoost.Settings.Core.Attributes;
using DotNetBoost.Settings.Core.Interfaces;
using DotNetBoost.Settings.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Net.Http.Headers;
using Microsoft.Extensions.Primitives;
using System.Text.Json;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Generates REST endpoints for the settings groups: those declared with <c>AddGroup</c>, or
/// every <c>[SettingGroup]</c> class in the loaded assemblies when none is declared.
/// </summary>
public static class SettingsMinimalApiExtensions
{
    private static readonly ConcurrentDictionary<Type, Func<ISettingManager, object>>
        AccessorFactories = new();

    private static readonly ConcurrentDictionary<Type, Func<object, bool, CancellationToken, Task<object?>>>
        GetterDelegates = new();

    private static readonly ConcurrentDictionary<Type, Func<object, object, string?, CancellationToken, Task>>
        SetterDelegates = new();

    private static readonly ConcurrentDictionary<Type, Func<object, CancellationToken, Task<string>>>
        VersionDelegates = new();

    private static readonly ConcurrentDictionary<Type, Type> ProjectorTypes = new();

    private static readonly ConcurrentDictionary<Type, Func<object, object, CancellationToken, Task<object>>>
        ProjectorDelegates = new();

    /// <summary>
    /// OpenAPI tag the generated endpoints are grouped under, matching how the sibling
    /// DotNetBoost packages tag theirs. Without it every consumer has to wrap the call in
    /// <c>MapGroup("")</c> purely to carry a tag.
    /// </summary>
    private const string EndpointTag = "Settings";

    private static readonly JsonSerializerOptions JsonOpts =
        new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Registers GET and POST endpoints for every <c>[SettingGroup]</c>-decorated class, or for
    /// the groups declared with <c>AddGroup</c> when the container has any.
    /// </summary>
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
        => endpoints.MapSettingsEndpoints(requireIfMatch: false);

    /// <summary>
    /// Registers GET and POST endpoints for every <c>[SettingGroup]</c>-decorated class, or for
    /// the groups declared with <c>AddGroup</c> when the container has any.
    /// </summary>
    /// <param name="endpoints">The route builder.</param>
    /// <param name="requireIfMatch">
    /// When true, a POST without an <c>If-Match</c> header is rejected with
    /// <c>428 Precondition Required</c> instead of writing unconditionally. Turn this on once
    /// every client round-trips the <c>ETag</c> returned by GET.
    /// </param>
    /// <param name="includeDiscovery">
    /// When true (the default), also registers <c>GET /api/settings</c> listing the registered
    /// groups and <c>GET /api/settings/{route}/schema</c> describing one group's properties.
    /// <para>
    /// Neither returns a stored value. The schema endpoint is covered by its group's
    /// <c>[Authorize]</c> like the group's other endpoints; the list is anonymous, and what it
    /// reveals is the set of route segments and persistence keys — which the per-group
    /// endpoints, anonymous by default and named after the class, already make guessable. Turn
    /// it off if you would rather not publish that inventory.
    /// </para>
    /// </param>
    public static void MapSettingsEndpoints(
        this IEndpointRouteBuilder endpoints, bool requireIfMatch, bool includeDiscovery = true)
        => endpoints.MapSettingsEndpoints(o =>
        {
            o.RequireIfMatch   = requireIfMatch;
            o.IncludeDiscovery = includeDiscovery;
        });

    /// <summary>
    /// Registers the settings endpoints as <paramref name="configure"/> describes: under which
    /// prefix, over which container, with which request rules.
    /// <para>
    /// <b>Which groups.</b> If the container has any group declared with <c>AddGroup</c>,
    /// exactly those are mapped, at <c>{prefix}/{route}</c>, and the loaded assemblies are not
    /// scanned. If it has none, every <c>[SettingGroup]</c> class is mapped.
    /// </para>
    /// <para>
    /// <b>Authorization</b> comes in three layers, all of which must pass: whatever the caller
    /// puts on the returned route group, which covers every endpoint including the list; a
    /// group's <c>[Authorize]</c>; and a declared group's <c>Policy</c>, plus its
    /// <c>WritePolicy</c> on the <c>POST</c>.
    /// </para>
    /// </summary>
    /// <returns>The route group every endpoint is mapped in, for conventions that apply to all of them.</returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="SettingEndpointOptions.Container"/> is set without
    /// <see cref="SettingEndpointOptions.RequestServices"/>: one container's groups served from
    /// another's manager would read the wrong store.
    /// </exception>
    public static RouteGroupBuilder MapSettingsEndpoints(
        this IEndpointRouteBuilder endpoints, Action<SettingEndpointOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new SettingEndpointOptions();
        configure(options);

        if (options.Container is not null && options.RequestServices is null)
        {
            throw new InvalidOperationException(
                "SettingEndpointOptions.Container is set but RequestServices is not. The endpoints would " +
                "map that container's groups and then serve them from the application's own ISettingManager, " +
                "which reads a different store. Set RequestServices to resolve from a scope of the container.");
        }

        var prefix = (options.Prefix ?? string.Empty).Trim('/');
        if (prefix.Length == 0)
            throw new InvalidOperationException("SettingEndpointOptions.Prefix must not be empty.");

        var container = options.Container ?? endpoints.ServiceProvider;
        Func<HttpContext, IServiceProvider> services = options.RequestServices ?? (ctx => ctx.RequestServices);

        // Names must be unique across the application, so a second mapping under another prefix
        // scopes its own; the default prefix keeps the names earlier releases published.
        var names = string.Equals(prefix, SettingEndpointOptions.DefaultPrefix, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : NameScope(prefix);

        var groups = ResolveGroups(container);
        var root   = endpoints.MapGroup(prefix).WithTags(EndpointTag);

        foreach (var g in groups)
        {
            var group = root.MapGroup(g.Route);

            if (g.Authorize is not null)
                group.RequireAuthorization(g.Authorize);

            // Added beside the attribute, never instead of it: an endpoint requires every
            // policy it carries, so a declaration can only tighten what the class says.
            if (g.Policy is not null)
                group.RequireAuthorization(g.Policy);

            // One resolve per group at map time. A projector itself is scoped and cannot be
            // resolved here, which is exactly why the response type has to be declared
            // separately rather than discovered from the projector.
            var declared = container.GetKeyedService<SettingProjectionDescriptor>(g.Type)?.Projection;

            RegisterGet(group, g.Type, declared, services, names);
            var post = RegisterPost(group, g.Type, options.RequireIfMatch, services, names);

            if (g.WritePolicy is not null)
                post.RequireAuthorization(g.WritePolicy);

            // Inside the same group, so it inherits the RequireAuthorization above: a group's
            // endpoints should not disagree about who may look at it.
            if (options.IncludeDiscovery) RegisterSchemaGet(group, g, services, names);
        }

        if (options.IncludeDiscovery) RegisterGroupList(root, groups, names);

        return root;
    }

    /// <summary>One group as it is mapped: what it serves and who may reach it.</summary>
    private sealed record MappedGroup(
        Type Type, string Route, string Name, AuthorizeAttribute? Authorize, string? Policy, string? WritePolicy)
    {
        public bool HasOwnAuthorization => Authorize is not null || Policy is not null || WritePolicy is not null;
    }

    /// <summary>
    /// The declared groups when the container has any; otherwise every <c>[SettingGroup]</c>
    /// class in the loaded assemblies, which is all earlier releases knew how to map.
    /// </summary>
    private static List<MappedGroup> ResolveGroups(IServiceProvider container)
    {
        var declared = container.GetServices<SettingGroupRegistration>().ToList();

        if (declared.Count > 0)
        {
            return declared
                .Select(r => new MappedGroup(
                    r.Type,
                    r.Route,
                    SettingGroupAttribute.ResolveName(r.Type),
                    r.Type.GetCustomAttribute<AuthorizeAttribute>(),
                    r.Policy,
                    r.WritePolicy))
                .ToList();
        }

        return AppDomain.CurrentDomain
            .GetAssemblies()
            .SelectMany(SafeTypes)
            .Where(t => t.GetCustomAttribute<SettingGroupAttribute>() is not null)
            .Select(t => new MappedGroup(
                t,
                t.GetCustomAttribute<SettingGroupAttribute>()!.Route,
                SettingGroupAttribute.ResolveName(t),
                t.GetCustomAttribute<AuthorizeAttribute>(),
                Policy: null,
                WritePolicy: null))
            .ToList();
    }

    /// <summary><c>api/admin/settings</c> → <c>ApiAdminSettings</c>, the prefix of every endpoint name.</summary>
    private static string NameScope(string prefix)
    {
        var sb = new System.Text.StringBuilder(prefix.Length);
        var upper = true;

        foreach (var c in prefix)
        {
            if (!char.IsLetterOrDigit(c)) { upper = true; continue; }
            sb.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }

        return sb.ToString();
    }

    /// <summary>
    /// <c>GET {prefix}</c> — the mapped groups. Routes and persistence keys only; nothing here
    /// reads the store.
    /// </summary>
    private static void RegisterGroupList(RouteGroupBuilder root, List<MappedGroup> mapped, string names)
    {
        // Whether a group requires authorization also depends on what the caller puts on the
        // returned route group, which happens after this method returns. That is read from the
        // list endpoint's own metadata — it sits in the same route group — on the first request.
        IReadOnlyList<SettingGroupDescriptor>? groups = null;

        root.MapGet("/", (HttpContext ctx) =>
            {
                groups ??= Describe(mapped, ctx.GetEndpoint()?.Metadata);
                return Results.Ok(groups);
            })
            .WithName($"{names}ListSettingGroups")
            .WithSummary("Lists the registered settings groups. Returns no values.")
            .Produces<IReadOnlyList<SettingGroupDescriptor>>();

        static List<SettingGroupDescriptor> Describe(List<MappedGroup> mapped, EndpointMetadataCollection? metadata)
        {
            var anonymous  = metadata?.GetMetadata<IAllowAnonymous>() is not null;
            var everywhere = !anonymous && metadata?.GetMetadata<IAuthorizeData>() is not null;

            return mapped
                .Select(g => new SettingGroupDescriptor(
                    Route:                 g.Route,
                    Name:                  g.Name,
                    RequiresAuthorization: !anonymous && (everywhere || g.HasOwnAuthorization)))
                .OrderBy(g => g.Route, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// <c>GET {prefix}/{route}/schema</c> — what the group's properties are, so a client
    /// can generate a form from the class instead of guessing at the shape of a response.
    /// </summary>
    private static void RegisterSchemaGet(
        RouteGroupBuilder group, MappedGroup mapped, Func<HttpContext, IServiceProvider> services, string names)
    {
        var type = mapped.Type;

        // The property list is a fact about the class, so it is built once. Constraints are
        // resolved per request, because a contributor is a registered service.
        var properties = SettingSchema.Describe(type);

        group.MapGet("/schema", (HttpContext ctx) =>
        {
            var constraints = DescribeConstraints(services(ctx), type);

            var described = properties
                .Select(p => new SettingPropertyDescriptor(
                    Name:      JsonNamingPolicy.CamelCase.ConvertName(p.Name),
                    Type:      p.ClrType,
                    Nullable:  p.IsNullable,

                    // Withheld for a [Sensitive] property. This endpoint is meant to be safe
                    // to expose more widely than values are, and a compile-time default on a
                    // secret property is a value like any other.
                    Default:   p.IsSensitive ? null : p.DefaultValue,
                    Sensitive: p.IsSensitive,
                    Constraints: constraints.GetValueOrDefault(p.Name)))
                .ToList();

            return Results.Ok(new SettingGroupSchema(mapped.Route, mapped.Name, described));
        })
        .WithName($"{names}Schema{type.Name}")
        .WithSummary($"Describes the {type.Name} properties. Returns no values.")
        .Produces<SettingGroupSchema>();
    }

    /// <summary>
    /// Constraints for a group, merged across every registered contributor that can describe it.
    /// <para>
    /// Every applicable contributor is consulted, not just the first. Constraints are additive
    /// facts about a property rather than a decision, so two contributors describing different
    /// aspects of one group is the normal case: one publishing the validation rules, another
    /// publishing something this library cannot know about — an attribute belonging to a
    /// different package, say. First-match-wins would make registering the second silently
    /// delete the first's constraints, and which one survived would depend on registration
    /// order. That is deliberately unlike <c>ISettingValidator</c>, where first-match is right
    /// because running two validators over one property risks rejecting or reporting it twice.
    /// </para>
    /// <para>
    /// Merging is two levels deep: property name, then constraint name. On a collision — the
    /// same constraint on the same property from two contributors — the first registered wins
    /// and the clash is logged, because the alternative is an answer that depends on
    /// registration order.
    /// </para>
    /// </summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> DescribeConstraints(
        IServiceProvider sp, Type type)
    {
        // Split into first and rest so the common case — exactly one contributor — hands back
        // its own dictionary with nothing merged and nothing allocated.
        ISettingSchemaContributor? first = null;
        List<ISettingSchemaContributor>? rest = null;

        foreach (var candidate in sp.GetServices<ISettingSchemaContributor>())
        {
            if (!candidate.CanDescribe(type)) continue;

            if (first is null) first = candidate;
            else (rest ??= []).Add(candidate);
        }

        if (first is null) return EmptyConstraints;
        if (rest is null) return SafeDescribe(first, type, sp) ?? EmptyConstraints;

        var merged = new Dictionary<string, Dictionary<string, Claim>>(StringComparer.Ordinal);

        Merge(first, type, sp, merged);
        foreach (var contributor in rest) Merge(contributor, type, sp, merged);

        return merged.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyDictionary<string, object?>)entry.Value.ToDictionary(
                constraint => constraint.Key,
                constraint => constraint.Value.Value,
                StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Folds one contributor's constraints into <paramref name="merged"/>, keeping the first
    /// claim on any property/constraint pair and logging the loser.
    /// </summary>
    private static void Merge(
        ISettingSchemaContributor contributor,
        Type type,
        IServiceProvider sp,
        Dictionary<string, Dictionary<string, Claim>> merged)
    {
        var described = SafeDescribe(contributor, type, sp);
        if (described is null) return;

        var owner = contributor.GetType().Name;

        foreach (var (propertyName, constraints) in described)
        {
            if (constraints is null) continue;

            if (!merged.TryGetValue(propertyName, out var target))
                merged[propertyName] = target = new Dictionary<string, Claim>(StringComparer.Ordinal);

            foreach (var (constraintName, value) in constraints)
            {
                if (target.TryGetValue(constraintName, out var existing))
                {
                    // Logged rather than resolved quietly: two contributors disagreeing about
                    // the same constraint is a configuration problem, and silently taking
                    // either one makes the published schema depend on registration order.
                    if (Logger(sp) is { } logger)
                        LogConstraintClash(logger, existing.Owner, owner, type.Name, propertyName, constraintName, null);

                    continue;
                }

                target[constraintName] = new Claim(value, owner);
            }
        }
    }

    /// <summary>
    /// One contributor's constraints, or <c>null</c> when it failed.
    /// <para>
    /// A contributor is third-party code reflecting over validation rules, and a schema is a
    /// convenience, so one that cannot describe itself costs its own constraints and not the
    /// endpoint. Wrapped per contributor rather than around the whole loop: with several
    /// registered, one failing must not cost the others theirs.
    /// </para>
    /// </summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? SafeDescribe(
        ISettingSchemaContributor contributor, Type type, IServiceProvider sp)
    {
        try   { return contributor.Describe(type); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (Logger(sp) is { } logger)
                LogContributorFailed(logger, contributor.GetType().Name, type.Name, ex);

            return null;
        }
    }

    /// <summary>A constraint value and the contributor that claimed it, for the clash message.</summary>
    private readonly record struct Claim(object? Value, string Owner);

    private static ILogger? Logger(IServiceProvider sp)
        => sp.GetService<ILoggerFactory>()?.CreateLogger(LoggerCategory);

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> EmptyConstraints
        = new Dictionary<string, IReadOnlyDictionary<string, object?>>();

    private const string LoggerCategory = "DotNetBoost.Settings.API.Schema";

    private static readonly Action<ILogger, string, string, Exception?> LogContributorFailed =
        LoggerMessage.Define<string, string>(
            LogLevel.Warning, new EventId(1200, nameof(LogContributorFailed)),
            "Schema contributor {Contributor} failed for settings group {Group}; reporting no constraints.");

    private static readonly Action<ILogger, string, string, string, string, string, Exception?> LogConstraintClash =
        LoggerMessage.Define<string, string, string, string, string>(
            LogLevel.Warning, new EventId(1201, nameof(LogConstraintClash)),
            // Each placeholder appears once and in the order the arguments are passed:
            // LoggerMessage.Define binds them positionally, not by name.
            "Schema contributors {Winner} and {Loser} both describe {Group}.{Property}'s " +
            "'{Constraint}' constraint; keeping the first registered.");

    private static void RegisterGet(
        RouteGroupBuilder group, Type type, Type? declared, Func<HttpContext, IServiceProvider> services, string names)
    {
        // The handlers take HttpContext and resolve from `services` rather than binding
        // ISettingManager as a parameter, so a mapping over another container serves that
        // container's store. OpenAPI output is unchanged: services were never documented.
        group.MapGet("/", async (HttpContext ctx, CancellationToken ct) =>
        {
            var sp       = services(ctx);
            var accessor = GetAccessor(sp.GetRequiredService<ISettingManager>(), type);

            // Read the revision before the values, so the tag can never describe a state newer
            // than the body it is attached to.
            var version = await VersionDelegates.GetOrAdd(type, CreateVersionDelegate)(accessor, ct)
                .ConfigureAwait(false);

            var getter = GetterDelegates.GetOrAdd(type, CreateGetterDelegate);
            var result = await getter(accessor, false, ct).ConfigureAwait(false);

            // The tag describes the STORED revision and is set from the version read above —
            // deliberately before projection, and never derived from it. A tag covering
            // projected output would move with the request's language, or with data owned by
            // some other component, and If-Match would stop protecting the stored values.
            ctx.Response.Headers.ETag = $"\"{version}\"";

            // Resolved from the request scope: a projector is registered scoped and is
            // expected to depend on per-request state. Nothing registered means the group is
            // serialised exactly as before.
            var projectorType = ProjectorTypes.GetOrAdd(type, MakeProjectorType);
            if (sp.GetService(projectorType) is { } projector && result is not null)
            {
                result = await ProjectorDelegates.GetOrAdd(type, CreateProjectorDelegate)(projector, result, ct)
                    .ConfigureAwait(false);
            }

            return Results.Ok(result);
        })
        .WithName($"{names}Get{type.Name}")
        .WithSummary($"Returns the current {type.Name} settings.")

        // The projection when a typed projector declared one, otherwise the stored group.
        // POST below keeps accepting the group either way: advertising the projection as a
        // request body would promise a write the API refuses.
        .Produces(200, declared ?? type);
    }

    private static RouteHandlerBuilder RegisterPost(
        RouteGroupBuilder group, Type type, bool requireIfMatch, Func<HttpContext, IServiceProvider> services, string names)
    {
        return group.MapPost("/", async (HttpContext ctx) =>
        {
            var sp      = services(ctx);
            var ifMatch = ParseIfMatch(ctx.Request.Headers.IfMatch);

            // Presence is what the requirement is about, not whether a concrete tag came back:
            // "If-Match: *" is a valid precondition (RFC 9110 — the resource must exist), and
            // ParseIfMatch deliberately maps it to "no expectation".
            if (requireIfMatch && !ctx.Request.Headers.ContainsKey(HeaderNames.IfMatch))
            {
                return Results.Problem(
                    "This endpoint requires an If-Match header carrying the ETag returned by GET.",
                    statusCode: StatusCodes.Status428PreconditionRequired);
            }

            object? body;
            try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, type, JsonOpts, ctx.RequestAborted).ConfigureAwait(false); }
            catch (JsonException) { return Results.BadRequest("Invalid JSON payload."); }
            if (body is null) return Results.BadRequest("Request body is required.");

            var validationResult = await ValidateAsync(body, type, sp).ConfigureAwait(false);
            if (validationResult is not null) return validationResult;

            var accessor = GetAccessor(sp.GetRequiredService<ISettingManager>(), type);
            var setter   = SetterDelegates.GetOrAdd(type, CreateSetterDelegate);

            try
            {
                await setter(accessor, body, ifMatch, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (DotNetBoost.Settings.Core.SettingValidationException ex)
            {
                return Results.ValidationProblem(ex.Errors);
            }
            catch (DotNetBoost.Settings.Core.SettingConcurrencyException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status412PreconditionFailed);
            }

            return Results.NoContent();
        })
        .WithName($"{names}Update{type.Name}")
        .WithSummary($"Updates the {type.Name} settings.")
        .Accepts(type, "application/json")
        .Produces(204)
        .ProducesValidationProblem();
    }

    private static object GetAccessor(ISettingManager manager, Type type)
        => AccessorFactories.GetOrAdd(type, t =>
        {
            var param  = Expression.Parameter(typeof(ISettingManager), "m");
            var method = typeof(ISettingManager).GetMethod(nameof(ISettingManager.For))!.MakeGenericMethod(t);
            var body   = Expression.Convert(Expression.Call(param, method), typeof(object));
            return Expression.Lambda<Func<ISettingManager, object>>(body, param).Compile();
        })(manager);

    private static Func<object, bool, CancellationToken, Task<object?>> CreateGetterDelegate(Type type)
    {
        var accessorType = typeof(ISettingAccessor<>).MakeGenericType(type);
        var method       = accessorType.GetMethod("GetAsync", [typeof(bool), typeof(CancellationToken)])!;
        return async (accessor, refresh, ct) =>
        {
            var task = (Task)method.Invoke(accessor, [refresh, ct])!;
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result")!.GetValue(task);
        };
    }

    private static Func<object, object, string?, CancellationToken, Task> CreateSetterDelegate(Type type)
    {
        var accessorType = typeof(ISettingAccessor<>).MakeGenericType(type);
        var method       = accessorType.GetMethod("SetAsync", [type, typeof(string), typeof(CancellationToken)])!;
        return async (accessor, body, expectedVersion, ct) =>
        {
            var task = (Task)method.Invoke(accessor, [body, expectedVersion, ct])!;
            await task.ConfigureAwait(false);
        };
    }

    private static Type MakeProjectorType(Type type)
        => typeof(ISettingProjector<>).MakeGenericType(type);

    private static Func<object, object, CancellationToken, Task<object>> CreateProjectorDelegate(Type type)
    {
        var method = MakeProjectorType(type).GetMethod(
            nameof(ISettingProjector<object>.ProjectAsync), [type, typeof(CancellationToken)])!;

        return async (projector, group, ct) =>
        {
            var task = (Task<object>)method.Invoke(projector, [group, ct])!;
            return await task.ConfigureAwait(false);
        };
    }

    private static Func<object, CancellationToken, Task<string>> CreateVersionDelegate(Type type)
    {
        var accessorType = typeof(ISettingAccessor<>).MakeGenericType(type);
        var method       = accessorType.GetMethod("GetVersionAsync", [typeof(CancellationToken)])!;
        return async (accessor, ct) =>
        {
            var task = (Task<string>)method.Invoke(accessor, [ct])!;
            return await task.ConfigureAwait(false);
        };
    }

    /// <summary>
    /// Extracts a single entity tag from an If-Match header. Absent or <c>*</c> both mean
    /// "no expectation" — <c>*</c> asserts only that the resource exists, which it always does.
    /// </summary>
    private static string? ParseIfMatch(StringValues header)
    {
        var raw = header.ToString();
        if (string.IsNullOrWhiteSpace(raw) || raw == "*") return null;

        // Take the first tag and strip the quotes and any weak-validator prefix.
        var first = raw.Split(',')[0].Trim();
        if (first.StartsWith("W/", StringComparison.Ordinal)) first = first[2..];
        return first.Trim('"');
    }

    private static async Task<IResult?> ValidateAsync(object body, Type type, IServiceProvider sp)
    {
        var validator = sp.GetServices<ISettingValidator>().FirstOrDefault(v => v.CanValidate(type));
        if (validator is not null)
        {
            var (isValid, errors) = await validator.ValidateAsync(body).ConfigureAwait(false);
            return isValid ? null : Results.ValidationProblem(errors);
        }

        var ctx     = new ValidationContext(body);
        var results = new List<ValidationResult>();
        if (Validator.TryValidateObject(body, ctx, results, true)) return null;

        var errs = results.ToDictionary(
            r => r.MemberNames.FirstOrDefault() ?? "Error",
            r => new[] { r.ErrorMessage ?? "Invalid value" });

        return Results.ValidationProblem(errs);
    }

    private static IEnumerable<Type> SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null)!; }
    }
}
