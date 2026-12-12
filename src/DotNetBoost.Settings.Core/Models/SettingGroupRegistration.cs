namespace DotNetBoost.Settings.Core.Models;

/// <summary>
/// One group declared with <see cref="SettingBuilder.AddGroup{T}"/>, registered as a singleton
/// for whoever serves the groups — <c>MapSettingsEndpoints</c> reads them from the container a
/// copy of the library is registered in.
/// </summary>
/// <remarks>
/// Declaring a group is about <em>serving</em> it, not storing it:
/// <c>ISettingManager.For&lt;T&gt;()</c> reads and writes any class, declared or not.
/// </remarks>
/// <param name="Type">The settings class.</param>
/// <param name="Route">The route segment its endpoints live under.</param>
/// <param name="Policy">An authorization policy for every route of the group, or <c>null</c>.</param>
/// <param name="WritePolicy">An authorization policy for its write alone, or <c>null</c>.</param>
public sealed record SettingGroupRegistration(Type Type, string Route, string? Policy, string? WritePolicy);
