namespace DotNetBoost.Settings.Core;

/// <summary>
/// Optional rules for one group declared with <see cref="SettingBuilder.AddGroup{T}"/>.
/// <para>
/// Authorization policy <em>names</em> only: Core takes no ASP.NET Core dependency, and the API
/// package applies them to the group's endpoints. A group declared without either behaves like
/// one found by the <c>[SettingGroup]</c> scan.
/// </para>
/// </summary>
public sealed class SettingGroupOptions
{
    /// <summary>
    /// An authorization policy for every route of the group — read, schema and write. It adds to
    /// a <c>[Authorize]</c> on the class rather than replacing it: an endpoint needs every policy
    /// it carries, so a declaration can tighten the attribute, never loosen it. <c>null</c>: none
    /// of its own.
    /// </summary>
    public string? Policy { get; set; }

    /// <summary>
    /// An authorization policy for the write (<c>POST</c>) alone, in addition to
    /// <see cref="Policy"/>. <c>null</c>: a write needs what a read needs.
    /// </summary>
    public string? WritePolicy { get; set; }
}
