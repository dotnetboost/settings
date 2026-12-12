using DotNetBoost.Settings.Core.Attributes;
using DotNetBoost.Settings.Core.Interfaces;
using DotNetBoost.Settings.Core.Models;
using DotNetBoost.Settings.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace DotNetBoost.Settings.Core;

/// <summary>Fluent builder returned by <c>services.AddSettings()</c>.</summary>
public sealed class SettingBuilder
{
    /// <summary>The service collection being configured. Providers add their registrations here.</summary>
    public IServiceCollection Services { get; }

    internal bool    ProviderConfigured        { get; set; }
    internal string? ProviderName              { get; set; }
    internal bool    SupportsWriteParticipants { get; set; }

    /// <summary>
    /// The options instance handed to <c>SettingManager</c> through DI. Builder methods mutate
    /// this object rather than a private copy, so configuration applied anywhere in the chain
    /// reaches the manager.
    /// </summary>
    internal SettingOptions Options { get; }

    internal TimeSpan CacheDuration
    {
        get => Options.CacheDuration;
        set => Options.CacheDuration = value;
    }

    /// <summary>Creates a builder over <paramref name="services"/> and registers its options.</summary>
    public SettingBuilder(IServiceCollection services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Options  = new SettingOptions();
        Services.AddSingleton(Options);
    }

    /// <summary>
    /// Declares <typeparamref name="T"/> as a group this copy of the library serves, under
    /// <paramref name="route"/>.
    /// <para>
    /// Once a container declares any group, <c>MapSettingsEndpoints</c> maps exactly the
    /// declared ones and no longer scans the loaded assemblies for <c>[SettingGroup]</c>
    /// classes, so a declared class needs no attribute. A container that declares none maps
    /// every attributed class, as before.
    /// </para>
    /// </summary>
    /// <typeparam name="T">The settings class.</typeparam>
    /// <param name="route">
    /// The route segment. <c>null</c>: the class's <c>[SettingGroup]</c> route; a class with
    /// neither is refused by <see cref="Build"/>.
    /// </param>
    /// <param name="configure">Optional per-group authorization; see <see cref="SettingGroupOptions"/>.</param>
    public SettingBuilder AddGroup<T>(string? route = null, Action<SettingGroupOptions>? configure = null)
        where T : class, new()
        => AddGroup(typeof(T), route, configure);

    /// <summary>
    /// Declares <paramref name="type"/> as a group this copy of the library serves. See
    /// <see cref="AddGroup{T}"/>. <see cref="Build"/> refuses a class without a public
    /// parameterless constructor.
    /// </summary>
    public SettingBuilder AddGroup(Type type, string? route = null, Action<SettingGroupOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(type);

        var options = new SettingGroupOptions();
        configure?.Invoke(options);

        // Registered now and checked by Build(), with every other registration it reads, so a
        // mistake is reported with all the others rather than one at a time.
        var resolved = route ?? type.GetCustomAttribute<SettingGroupAttribute>()?.Route ?? string.Empty;
        Services.AddSingleton(new SettingGroupRegistration(
            type, resolved.Trim('/'), Blank(options.Policy), Blank(options.WritePolicy)));

        return this;

        static string? Blank(string? policy) => string.IsNullOrWhiteSpace(policy) ? null : policy;
    }

    /// <summary>
    /// Validates the builder configuration and returns the service collection.
    /// Call once at the end of the configuration chain.
    /// </summary>
    /// <remarks>
    /// Checks the <c>[SettingGroup]</c> classes and the projector registrations made on this
    /// builder. It is a guard, not a guarantee: registrations added to the service collection
    /// <em>after</em> this call — a test host's <c>ConfigureServices</c>, a plain
    /// <c>AddScoped&lt;ISettingProjector&lt;T&gt;, Fake&gt;()</c> later in <c>Program.cs</c> —
    /// are not seen here and still win by last-wins, which is what keeps the test-override
    /// seam open.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// No provider is configured, a <c>[SettingGroup]</c> class breaks a naming rule, a
    /// declared group has no route, shares a route, name or type with another or has no public
    /// parameterless constructor, a settings group has two different projectors registered, or
    /// a write participant is registered for a provider that cannot commit what it enlists.
    /// </exception>
    public IServiceCollection Build()
    {
        if (!ProviderConfigured)
        {
            throw new InvalidOperationException(
                "No settings provider configured. " +
                "Call UseEntityFrameworkCore(), UseDapper(), or UseMongoDb() first.");
        }

        SettingBuilderValidator.Validate(AppDomain.CurrentDomain.GetAssemblies());
        SettingBuilderValidator.ValidateGroups(Services);
        SettingBuilderValidator.ValidateProjectors(Services);
        SettingBuilderValidator.ValidateWriteParticipants(Services, ProviderName, SupportsWriteParticipants);
        return Services;
    }
}

/// <summary>Guards against configuring more than one storage provider on a builder.</summary>
public static class SettingBuilderGuard
{
    /// <summary>
    /// Records <paramref name="providerName"/> as the builder's provider, one that does not
    /// accept write participants.
    /// </summary>
    /// <exception cref="InvalidOperationException">A provider is already configured.</exception>
    public static void EnsureProviderNotConfigured(SettingBuilder builder, string providerName)
        => EnsureProviderNotConfigured(builder, providerName, supportsWriteParticipants: false);

    /// <summary>
    /// Records <paramref name="providerName"/> as the builder's provider.
    /// </summary>
    /// <param name="builder">The builder being configured.</param>
    /// <param name="providerName">Named in error messages.</param>
    /// <param name="supportsWriteParticipants">
    /// Whether the provider's store implements <see cref="IEnlistingSettingStore"/>, so an
    /// <see cref="ISettingWriteParticipant"/> can enlist in its writes.
    /// <see cref="SettingBuilder.Build"/> refuses a participant when this is <c>false</c>.
    /// </param>
    /// <exception cref="InvalidOperationException">A provider is already configured.</exception>
    public static void EnsureProviderNotConfigured(
        SettingBuilder builder, string providerName, bool supportsWriteParticipants)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);

        if (builder.ProviderConfigured)
        {
            throw new InvalidOperationException(
                $"A settings provider ('{builder.ProviderName}') is already configured. " +
                $"Cannot also configure '{providerName}'.");
        }

        builder.ProviderConfigured        = true;
        builder.ProviderName              = providerName;
        builder.SupportsWriteParticipants = supportsWriteParticipants;
    }
}

/// <summary>
/// Startup validation for <c>[SettingGroup]</c> classes — blank routes, blank explicit names,
/// duplicate group names or routes — and for projector and write-participant registrations. Run by
/// <see cref="SettingBuilder.Build"/>.
/// </summary>
public static class SettingBuilderValidator
{
    /// <summary>Validates every <c>[SettingGroup]</c> class found in <paramref name="assemblies"/>.</summary>
    /// <exception cref="InvalidOperationException">A rule was violated; the message lists offenders.</exception>
    public static void Validate(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var types = assemblies.SelectMany(SafeTypes)
            .Select(t => (Type: t, Attr: t.GetCustomAttribute<SettingGroupAttribute>()))
            .Where(x => x.Attr is not null).ToList();
        Run(types!);
    }

    /// <summary>Validates the <c>[SettingGroup]</c> classes among <paramref name="types"/>.</summary>
    /// <exception cref="InvalidOperationException">A rule was violated; the message lists offenders.</exception>
    public static void Validate(IEnumerable<Type> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var tagged = types
            .Select(t => (Type: t, Attr: t.GetCustomAttribute<SettingGroupAttribute>()))
            .Where(x => x.Attr is not null).ToList();
        Run(tagged!);
    }

    /// <summary>
    /// Checks the groups declared with <see cref="SettingBuilder.AddGroup{T}"/>: each has a
    /// route and a public parameterless constructor, and no two share a type, a route or a
    /// resolved name. Two declarations of one type would serve one group twice; two on one route
    /// would make the second unreachable; two with one name would read and write each other's
    /// rows.
    /// </summary>
    /// <exception cref="InvalidOperationException">A rule was violated; the message lists every offender.</exception>
    public static void ValidateGroups(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var groups = services
            .Where(d => d.ServiceType == typeof(SettingGroupRegistration))
            .Select(d => d.ImplementationInstance)
            .OfType<SettingGroupRegistration>()
            .ToList();

        if (groups.Count == 0) return;

        var problems = new List<string>();

        foreach (var g in groups.Where(g => string.IsNullOrWhiteSpace(g.Route)))
        {
            problems.Add($"  {g.Type.FullName}: no route. Pass one to AddGroup, or put [SettingGroup(\"route\")] on the class.");
        }

        foreach (var g in groups.Where(g => g.Type.IsAbstract || g.Type.GetConstructor(Type.EmptyTypes) is null))
        {
            problems.Add($"  {g.Type.FullName}: needs to be a concrete class with a public parameterless constructor.");
        }

        foreach (var dup in groups.GroupBy(g => g.Type).Where(x => x.Count() > 1))
        {
            problems.Add($"  {dup.Key.FullName}: declared {dup.Count()} times.");
        }

        foreach (var dup in groups
                     .Where(g => !string.IsNullOrWhiteSpace(g.Route))
                     .DistinctBy(g => g.Type)
                     .GroupBy(g => g.Route, StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            problems.Add($"  Route '{dup.Key}': {string.Join(", ", dup.Select(g => g.Type.FullName))}.");
        }

        foreach (var dup in groups
                     .DistinctBy(g => g.Type)
                     .GroupBy(g => SettingGroupAttribute.ResolveName(g.Type), StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            problems.Add($"  Name '{dup.Key}': {string.Join(", ", dup.Select(g => g.Type.FullName))}. " +
                         "Set a distinct [SettingGroup] Name to separate them.");
        }

        if (problems.Count == 0) return;

        var sb = new StringBuilder("Invalid settings group declarations (AddGroup):");
        foreach (var problem in problems) sb.AppendLine().Append(problem);
        throw new InvalidOperationException(sb.ToString());
    }

    /// <summary>
    /// Rejects a settings group with two different projectors registered.
    /// <para>
    /// Projectors do not compose: <c>ProjectAsync</c> takes the <em>group</em>, so a second
    /// projector has nowhere to receive the first's output. Two registrations therefore mean
    /// the last one silently wins and the other is never even constructed — a response quietly
    /// missing half its shape. A group needing both translations and media wants one projector
    /// doing the join, not two registrations.
    /// </para>
    /// <para>
    /// The same implementation type registered twice is an idempotent mistake, not an
    /// ambiguity, and is collapsed rather than reported — matching the mercy
    /// <c>UseSchemaContributor</c> already extends.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A group has two different projectors; the message names the group and both.
    /// </exception>
    public static void ValidateProjectors(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var clashes = services
            .Where(d => d.ServiceType.IsGenericType
                     && d.ServiceType.GetGenericTypeDefinition() == typeof(ISettingProjector<>))
            .GroupBy(d => d.ServiceType)
            .Select(g => (Group: g.Key.GetGenericArguments()[0], Implementations: Describe(g)))
            .Where(x => x.Implementations.Count > 1)
            .ToList();

        if (clashes.Count == 0) return;

        var sb = new StringBuilder(
            "More than one ISettingProjector registered for a settings group. A projector takes the " +
            "group, so a second one has nowhere to receive the first's output: the last registration " +
            "would silently win and the other would never run. Register one projector that does the " +
            "whole shaping, or call ReplaceProjector<TSettings, TProjector>() to override one " +
            "deliberately.");

        foreach (var clash in clashes)
        {
            sb.AppendLine().Append(CultureInfo.InvariantCulture,
                $"  {clash.Group.FullName}: {string.Join(", ", clash.Implementations)}");
        }

        throw new InvalidOperationException(sb.ToString());
    }

    /// <summary>
    /// Refuses a write participant for a provider that has not declared it can commit what
    /// participants enlist. Running them anyway would look like an audit trail and not be one —
    /// the same trap as the <c>SettingAudits</c> table the Dapper bootstrap used to create and
    /// nothing wrote to.
    /// </summary>
    /// <param name="services">The registrations to check.</param>
    /// <param name="providerName">The configured provider, named in the message.</param>
    /// <param name="providerSupportsParticipants">
    /// What the provider declared through <see cref="SettingBuilderGuard"/>.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// A participant is registered and the provider does not support them; the message names
    /// the participants.
    /// </exception>
    public static void ValidateWriteParticipants(
        IServiceCollection services, string? providerName, bool providerSupportsParticipants)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (providerSupportsParticipants) return;

        var participants = services
            .Where(d => d.ServiceType == typeof(ISettingWriteParticipant))
            .Select(d => d.ImplementationType?.Name ?? "(factory registration)")
            .ToList();

        if (participants.Count == 0) return;

        throw new InvalidOperationException(
            $"The '{providerName}' settings provider cannot commit what a write participant enlists " +
            $"together with the write, so it does not accept participants. Registered: " +
            $"{string.Join(", ", participants)}. Use the Entity Framework Core provider, or an " +
            "ISettingWriteObserver if the work does not have to commit with the write.");
    }

    /// <summary>
    /// The distinct implementations registered for one group.
    /// <para>
    /// A descriptor registered by factory or instance has no <c>ImplementationType</c>, so it
    /// cannot be compared with anything. Those are counted individually rather than folded
    /// together — treating two unknowns as one would silently pass the case this guard most
    /// wants to catch.
    /// </para>
    /// </summary>
    private static List<string> Describe(IEnumerable<ServiceDescriptor> descriptors)
    {
        var named   = new HashSet<Type>();
        var unknown = new List<string>();

        foreach (var descriptor in descriptors)
        {
            if (descriptor.ImplementationType is { } type)
            {
                named.Add(type);
            }
            else
            {
                unknown.Add(descriptor.ImplementationInstance is { } instance
                    ? $"{instance.GetType().Name} (registered as an instance)"
                    : "(registered by factory)");
            }
        }

        return [.. named.Select(t => t.Name), .. unknown];
    }

    private static void Run(List<(Type Type, SettingGroupAttribute Attr)> list)
    {
        CheckEmptyRoutes(list);
        CheckBlankGroupNames(list);
        CheckDuplicateGroupNames(list);
        CheckDuplicateRoutes(list);
    }

    /// <summary>
    /// An explicitly supplied but blank <c>Name</c> silently falls back to the class name,
    /// which is never what the author meant. Fail loudly instead.
    /// </summary>
    private static void CheckBlankGroupNames(List<(Type Type, SettingGroupAttribute Attr)> list)
    {
        var bad = list.Where(x => x.Attr.Name is not null && string.IsNullOrWhiteSpace(x.Attr.Name)).ToList();
        if (bad.Count == 0) return;
        var sb = new StringBuilder("Blank SettingGroup Name values (omit Name to use the class name):");
        foreach (var x in bad) sb.AppendLine().Append(CultureInfo.InvariantCulture, $"  {x.Type.FullName}");
        throw new InvalidOperationException(sb.ToString());
    }

    private static void CheckEmptyRoutes(List<(Type Type, SettingGroupAttribute Attr)> list)
    {
        var bad = list.Where(x => string.IsNullOrWhiteSpace(x.Attr.Route)).ToList();
        if (bad.Count == 0) return;
        var sb = new StringBuilder("Empty SettingGroup route values:");
        foreach (var x in bad) sb.AppendLine().Append(CultureInfo.InvariantCulture, $"  {x.Type.FullName}");
        throw new InvalidOperationException(sb.ToString());
    }

    /// <summary>
    /// Two groups resolving to the same persistence key would read and write each other's
    /// rows. Compared on the resolved name, so same-named classes in different namespaces
    /// still collide unless one of them sets an explicit <c>Name</c>.
    /// </summary>
    private static void CheckDuplicateGroupNames(List<(Type Type, SettingGroupAttribute Attr)> list)
    {
        var dups = list.GroupBy(x => SettingGroupAttribute.ResolveName(x.Type), StringComparer.OrdinalIgnoreCase)
                       .Where(g => g.Count() > 1).ToList();
        if (dups.Count == 0) return;
        var sb = new StringBuilder(
            "Duplicate settings group names detected (set a distinct SettingGroup Name to separate them):");
        foreach (var g in dups) sb.AppendLine().Append(CultureInfo.InvariantCulture, $"  '{g.Key}': {string.Join(", ", g.Select(x => x.Type.FullName))}");
        throw new InvalidOperationException(sb.ToString());
    }

    private static void CheckDuplicateRoutes(List<(Type Type, SettingGroupAttribute Attr)> list)
    {
        var dups = list.GroupBy(x => x.Attr.Route, StringComparer.OrdinalIgnoreCase)
                       .Where(g => g.Count() > 1).ToList();
        if (dups.Count == 0) return;
        var sb = new StringBuilder("Duplicate SettingGroup route names detected:");
        foreach (var g in dups) sb.AppendLine().Append(CultureInfo.InvariantCulture, $"  Route '{g.Key}': {string.Join(", ", g.Select(x => x.Type.FullName))}");
        throw new InvalidOperationException(sb.ToString());
    }

    private static IEnumerable<Type> SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null)!; }
    }
}
