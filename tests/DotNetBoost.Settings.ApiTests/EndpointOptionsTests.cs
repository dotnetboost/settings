using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using DotNetBoost.Settings.API;
using DotNetBoost.Settings.Core.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetBoost.Settings.ApiTests;

/// <summary>
/// <c>MapSettingsEndpoints(o =&gt; …)</c>: a second copy of the library, registered in a second
/// container with its own store and its own declared groups, served under another prefix
/// beside the application's own copy — and the three layers of authorization over them.
/// </summary>
public class EndpointOptionsTests
{
    private const string AdminPrefix = "api/admin/settings";

    [Fact]
    public async Task SecondContainer_ServesItsOwnStore_AndTheMainContainerServesTheMainOne()
    {
        await using var host = await Host.StartAsync();

        var written = await host.Client.PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 45 });
        Assert.Equal(HttpStatusCode.NoContent, written.StatusCode);

        var second = await host.Client.GetFromJsonAsync<JsonElement>($"/{AdminPrefix}/second");
        Assert.Equal(45, second.GetProperty("retention").GetInt32());

        // The write went to the second container's store and nowhere else.
        Assert.Equal(1, await host.SecondStore.CountAsync(nameof(SecondSettings)));
        Assert.Equal(0, await host.MainStore.CountAsync(nameof(SecondSettings)));

        // And the main copy still serves the main store's seeded value.
        var main = await host.Client.GetFromJsonAsync<JsonElement>("/api/settings/api-test");
        Assert.Equal("stored.example.com", main.GetProperty("host").GetString());
    }

    [Fact]
    public async Task DeclaredGroups_AreTheOnlyGroupsMapped_UnderTheirPrefix()
    {
        await using var host = await Host.StartAsync();

        var list   = await host.Client.GetFromJsonAsync<List<JsonElement>>($"/{AdminPrefix}");
        var routes = list!.Select(g => g.GetProperty("route").GetString()).ToList();
        Assert.Equal(["second"], routes);

        // An attributed class the AppDomain scan would map is not mapped by a container that
        // declares its groups...
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"/{AdminPrefix}/api-test")).StatusCode);

        // ...and the declared, attribute-free class is not mapped by the main container's scan.
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/api/settings/second")).StatusCode);
        var mainRoutes = (await host.Client.GetFromJsonAsync<List<JsonElement>>("/api/settings"))!
            .Select(g => g.GetProperty("route").GetString()).ToList();
        Assert.Contains("api-test", mainRoutes);
        Assert.DoesNotContain("second", mainRoutes);
    }

    [Fact]
    public async Task DeclaredGroup_HasASchema_UnderItsDeclaredRoute()
    {
        await using var host = await Host.StartAsync();

        var schema = await host.Client.GetFromJsonAsync<JsonElement>($"/{AdminPrefix}/second/schema");

        Assert.Equal("second", schema.GetProperty("route").GetString());
        Assert.Equal(nameof(SecondSettings), schema.GetProperty("name").GetString());
    }

    [Fact]
    public async Task DeclaredGroup_KeepsTheETagProtocol()
    {
        await using var host = await Host.StartAsync();

        var get  = await host.Client.GetAsync($"/{AdminPrefix}/second");
        var etag = get.Headers.ETag!.Tag;

        await host.Client.PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 });

        using var stale = new HttpRequestMessage(HttpMethod.Post, $"/{AdminPrefix}/second")
        {
            Content = JsonContent.Create(new { Retention = 2 })
        };
        stale.Headers.TryAddWithoutValidation("If-Match", etag);

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await host.Client.SendAsync(stale)).StatusCode);
    }

    [Fact]
    public async Task Container_WithoutRequestServices_IsRefusedAtMapTime()
    {
        var second = new ServiceCollection();
        second.AddSingleton<ISettingStore, TestApp.StubStore>();
        second.AddSettings().AddGroup<SecondSettings>("second");
        await using var root = second.BuildServiceProvider();

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();

        var ex = Assert.Throws<InvalidOperationException>(
            () => app.MapSettingsEndpoints(o => o.Container = root));
        Assert.Contains("RequestServices", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndpointNames_UnderAnotherPrefix_AreScoped_SoTheyCannotCollide()
    {
        await using var host = await Host.StartAsync();

        var names = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .OfType<string>()
            .ToList();

        Assert.Contains("ApiAdminSettingsListSettingGroups", names);
        Assert.Contains($"ApiAdminSettingsGet{nameof(SecondSettings)}", names);
        Assert.Contains("ListSettingGroups", names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    // ── authorization ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Policy_RefusesEveryRouteOfItsGroup()
    {
        await using var host = await Host.StartAsync(groupOptions: g => g.Policy = "read");

        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("user").GetAsync($"/{AdminPrefix}/second")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("user").GetAsync($"/{AdminPrefix}/second/schema")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await host.As("user").PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await host.As("user", "read").GetAsync($"/{AdminPrefix}/second")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await host.As("user", "read").PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 })).StatusCode);
    }

    [Fact]
    public async Task WritePolicy_RefusesOnlyThePost()
    {
        await using var host = await Host.StartAsync(groupOptions: g => g.WritePolicy = "write");

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"/{AdminPrefix}/second")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"/{AdminPrefix}/second/schema")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await host.Client.PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await host.As("user").PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await host.As("user", "write").PostAsJsonAsync($"/{AdminPrefix}/second", new { Retention = 1 })).StatusCode);
    }

    /// <summary>
    /// <c>[Authorize]</c> on the class and a declared <c>Policy</c> both apply: a declaration
    /// can tighten the attribute, never loosen it.
    /// </summary>
    [Fact]
    public async Task AttributeAndPolicy_AreBothRequired()
    {
        await using var host = await Host.StartAsync(declare: s => s.AddGroup<SecuredSettings>(configure: g => g.Policy = "extra"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/{AdminPrefix}/api-secured")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("user").GetAsync($"/{AdminPrefix}/api-secured")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.As("user", "extra").GetAsync($"/{AdminPrefix}/api-secured")).StatusCode);
    }

    [Fact]
    public async Task ThePolicyOnTheReturnedGroup_CoversEveryGroup_AndTheList()
    {
        await using var host = await Host.StartAsync(onRoot: root => root.RequireAuthorization("admin"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/{AdminPrefix}/second")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync($"/{AdminPrefix}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.As("user").GetAsync($"/{AdminPrefix}/second")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.As("user", "admin").GetAsync($"/{AdminPrefix}/second")).StatusCode);

        // The main copy is a separate mapping, untouched by it.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/settings/api-test")).StatusCode);
    }

    [Fact]
    public async Task GroupList_ReportsRequiresAuthorization_FromAllThreeLayers()
    {
        // No layer: anonymous.
        await using (var none = await Host.StartAsync())
            Assert.False(await RequiresAuthorization(none.Client, "second"));

        // A declared Policy, or a WritePolicy alone.
        await using (var policy = await Host.StartAsync(groupOptions: g => g.Policy = "read"))
            Assert.True(await RequiresAuthorization(policy.As("user", "read"), "second"));

        await using (var write = await Host.StartAsync(groupOptions: g => g.WritePolicy = "write"))
            Assert.True(await RequiresAuthorization(write.Client, "second"));

        // The class's [Authorize].
        await using (var attribute = await Host.StartAsync(declare: s => s.AddGroup<SecuredSettings>()))
            Assert.True(await RequiresAuthorization(attribute.Client, "api-secured"));

        // The returned route group's policy, for every group.
        await using (var root = await Host.StartAsync(onRoot: r => r.RequireAuthorization("admin")))
            Assert.True(await RequiresAuthorization(root.As("user", "admin"), "second"));
    }

    /// <summary>
    /// The flag reads the list endpoint's own metadata, which includes every group it is mapped
    /// inside — so an existing caller of the unchanged overload, mapping inside a group that
    /// requires sign-in, sees <c>true</c> for every group, attribute or not. The changelog says so.
    /// </summary>
    [Fact]
    public async Task GroupList_InsideAnAuthorizedGroup_ReportsEveryGroupAsRequiringAuthorization()
    {
        await using var host = await Host.StartAsync(mainInsideSignedInGroup: true);
        var signedIn = host.As("user");

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("/api/settings")).StatusCode);

        var groups = (await signedIn.GetFromJsonAsync<List<JsonElement>>("/api/settings"))!;
        Assert.NotEmpty(groups);
        Assert.All(groups, g => Assert.True(g.GetProperty("requiresAuthorization").GetBoolean(), g.GetProperty("route").GetString()));
    }

    private static async Task<bool> RequiresAuthorization(HttpClient client, string route)
    {
        var list = await client.GetFromJsonAsync<List<JsonElement>>($"/{AdminPrefix}");
        return list!.Single(g => g.GetProperty("route").GetString() == route)
            .GetProperty("requiresAuthorization").GetBoolean();
    }

    // ── host ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The application's own copy, mapped as before, beside a second copy in a container the
    /// application builds itself and scopes per request.
    /// </summary>
    private sealed class Host : IAsyncDisposable
    {
        private static readonly string[] Permissions = ["read", "write", "extra", "admin"];

        private readonly WebApplication _app;
        private readonly ServiceProvider _second;

        public HttpClient Client { get; }
        public ISettingStore MainStore { get; }
        public ISettingStore SecondStore { get; }
        public IServiceProvider Services => _app.Services;

        private Host(WebApplication app, ServiceProvider second)
        {
            _app        = app;
            _second     = second;
            Client      = app.GetTestClient();
            MainStore   = app.Services.GetRequiredService<ISettingStore>();
            SecondStore = second.GetRequiredService<ISettingStore>();
        }

        /// <summary>A client signed in as <paramref name="user"/>, holding <paramref name="permissions"/>.</summary>
        public HttpClient As(string user, params string[] permissions)
        {
            var client = _app.GetTestClient();
            client.DefaultRequestHeaders.Add(HeaderAuthHandler.UserHeader, user);
            if (permissions.Length > 0)
                client.DefaultRequestHeaders.Add(HeaderAuthHandler.PermissionsHeader, string.Join(',', permissions));
            return client;
        }

        public static async Task<Host> StartAsync(
            Action<DotNetBoost.Settings.Core.SettingGroupOptions>? groupOptions = null,
            Action<DotNetBoost.Settings.Core.SettingBuilder>? declare = null,
            Action<RouteGroupBuilder>? onRoot = null,
            bool mainInsideSignedInGroup = false)
        {
            var second = new ServiceCollection();
            second.AddLogging();
            second.AddSingleton<ISettingStore, EmptyStore>();
            var settings = second.AddSettings();
            if (declare is not null) declare(settings);
            else settings.AddGroup<SecondSettings>("second", groupOptions);
            var secondRoot = second.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            builder.Services.AddSingleton<ISettingStore, TestApp.StubStore>();
            builder.Services.AddSettings();
            builder.Services.AddScoped(_ => new SecondScope(secondRoot.CreateScope()));

            builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(HeaderAuthHandler.SchemeName, null);
            builder.Services.AddAuthorization(o =>
            {
                foreach (var permission in Permissions)
                    o.AddPolicy(permission, p => p.RequireClaim(HeaderAuthHandler.PermissionClaim, permission));
            });

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();

            // The application's own copy through the unchanged overload — inside a group that
            // requires sign-in when asked, as an application with a signed-in area maps it.
            if (mainInsideSignedInGroup)
                app.MapGroup("").RequireAuthorization().MapSettingsEndpoints();
            else
                app.MapSettingsEndpoints();

            var root = app.MapSettingsEndpoints(o =>
            {
                o.Prefix          = AdminPrefix;
                o.Container       = secondRoot;
                o.RequestServices = http => http.RequestServices.GetRequiredService<SecondScope>().Services;
            });
            onRoot?.Invoke(root);

            await app.StartAsync();
            return new Host(app, secondRoot);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            await _second.DisposeAsync();
        }
    }

    /// <summary>A scope of the second container, owned by the request scope of the first.</summary>
    private sealed class SecondScope(IServiceScope scope) : IDisposable
    {
        public IServiceProvider Services => scope.ServiceProvider;
        public void Dispose() => scope.Dispose();
    }

    /// <summary>The second copy's store: the main one's behaviour, none of its seed.</summary>
    private sealed class EmptyStore : ISettingStore
    {
        private readonly TestApp.StubStore _inner = new();

        public Task<IReadOnlyList<DotNetBoost.Settings.Core.Models.Setting>> GetGroupAsync(string g, CancellationToken ct = default)
            => g == "api-test-group" ? Task.FromResult<IReadOnlyList<DotNetBoost.Settings.Core.Models.Setting>>([]) : _inner.GetGroupAsync(g, ct);
        public Task<DotNetBoost.Settings.Core.Models.Setting?> GetAsync(string g, string k, CancellationToken ct = default) => _inner.GetAsync(g, k, ct);
        public Task UpsertAsync(DotNetBoost.Settings.Core.Models.Setting s, CancellationToken ct = default) => _inner.UpsertAsync(s, ct);
        public Task UpsertManyAsync(IEnumerable<DotNetBoost.Settings.Core.Models.Setting> s, CancellationToken ct = default) => _inner.UpsertManyAsync(s, ct);
        public Task DeleteAsync(string g, string k, CancellationToken ct = default) => _inner.DeleteAsync(g, k, ct);
        public Task DeleteGroupAsync(string g, CancellationToken ct = default) => _inner.DeleteGroupAsync(g, ct);
        public Task<int> CountAsync(string g, CancellationToken ct = default)
            => g == "api-test-group" ? Task.FromResult(0) : _inner.CountAsync(g, ct);
    }

    /// <summary>
    /// Signs a request in from two headers: who, and which permissions. No header, no user —
    /// so a policy-protected route answers 401, and a signed-in user without the permission 403.
    /// </summary>
    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName        = "Header";
        public const string UserHeader        = "X-Test-User";
        public const string PermissionsHeader = "X-Test-Permissions";
        public const string PermissionClaim   = "permission";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(UserHeader, out var user))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim> { new(ClaimTypes.Name, user.ToString()) };
            foreach (var permission in Request.Headers[PermissionsHeader].ToString()
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                claims.Add(new Claim(PermissionClaim, permission));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }
    }
}

/// <summary>A group declared with <c>AddGroup</c> and carrying no <c>[SettingGroup]</c>.</summary>
public class SecondSettings
{
    public int Retention { get; set; } = 30;
}
