using Microsoft.AspNetCore.Http;

namespace DotNetBoost.Settings.API;

/// <summary>
/// How <c>MapSettingsEndpoints(o =&gt; …)</c> maps a copy of the library: under which prefix,
/// over which container, and with which request rules.
/// </summary>
public sealed class SettingEndpointOptions
{
    /// <summary>The base path the endpoints are mapped under.</summary>
    public const string DefaultPrefix = "api/settings";

    /// <summary>The base path. Default: <c>api/settings</c>.</summary>
    public string Prefix { get; set; } = DefaultPrefix;

    /// <summary>
    /// When true, a <c>POST</c> without an <c>If-Match</c> header is refused with
    /// <c>428 Precondition Required</c>.
    /// </summary>
    public bool RequireIfMatch { get; set; }

    /// <summary>
    /// When true (the default), also maps <c>GET {prefix}</c>, which lists the groups, and
    /// <c>GET {prefix}/{route}/schema</c>, which describes one.
    /// </summary>
    public bool IncludeDiscovery { get; set; } = true;

    /// <summary>
    /// The container the copy is registered in, read once at map time for its declared groups
    /// (<c>SettingGroupRegistration</c>) and each group's projection type. <c>null</c>: the
    /// application's own container. Requires <see cref="RequestServices"/>.
    /// </summary>
    public IServiceProvider? Container { get; set; }

    /// <summary>
    /// Where a request's <c>ISettingManager</c>, validators, schema contributors and projectors
    /// come from — typically a scope of <see cref="Container"/> the application creates per
    /// request. <c>null</c>: <see cref="HttpContext.RequestServices"/>. Required when
    /// <see cref="Container"/> is set.
    /// </summary>
    public Func<HttpContext, IServiceProvider>? RequestServices { get; set; }
}
