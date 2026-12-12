using DotNetBoost.Settings.Core;
using DotNetBoost.Settings.Core.Attributes;
using DotNetBoost.Settings.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetBoost.Settings.UnitTests;

/// <summary>
/// <c>AddGroup</c> says which groups a copy of the library serves, beside its store. What it
/// registers is read by <c>MapSettingsEndpoints</c>; what it gets wrong is refused by
/// <c>Build()</c>, through <see cref="SettingBuilderValidator.ValidateGroups"/>, which these
/// call directly: <c>Build()</c> also scans this test assembly, whose duplicate groups are there
/// on purpose for other tests. ProviderTests pins that <c>Build()</c> runs it.
/// </summary>
public class GroupDeclarationTests
{
    [Fact]
    public void AddGroup_RegistersOneRegistration_PerGroup()
    {
        var services = new ServiceCollection();

        services.AddSettings()
            .AddGroup<UnattributedSettings>("plain")
            .AddGroup<AttributedSettings>();

        var registrations = Registrations(services);
        Assert.Equal(2, registrations.Count);
        Assert.Contains(new SettingGroupRegistration(typeof(UnattributedSettings), "plain", null, null), registrations);
    }

    [Fact]
    public void AddGroup_WithoutARoute_TakesTheAttributes()
    {
        var services = new ServiceCollection();

        services.AddSettings().AddGroup<AttributedSettings>();

        Assert.Equal("declared-attributed", Assert.Single(Registrations(services)).Route);
    }

    [Fact]
    public void AddGroup_ARoute_OverridesTheAttributes()
    {
        var services = new ServiceCollection();

        services.AddSettings().AddGroup<AttributedSettings>("/elsewhere/");

        Assert.Equal("elsewhere", Assert.Single(Registrations(services)).Route);
    }

    [Fact]
    public void AddGroup_CarriesItsPolicies()
    {
        var services = new ServiceCollection();

        services.AddSettings().AddGroup<UnattributedSettings>("plain", g =>
        {
            g.Policy      = "settings.read";
            g.WritePolicy = "settings.write";
        });

        var registration = Assert.Single(Registrations(services));
        Assert.Equal("settings.read",  registration.Policy);
        Assert.Equal("settings.write", registration.WritePolicy);
    }

    [Fact]
    public void AddGroup_ByType_RegistersTheSameAsGeneric()
    {
        var generic = new ServiceCollection();
        generic.AddSettings().AddGroup<UnattributedSettings>("plain");

        var byType = new ServiceCollection();
        byType.AddSettings().AddGroup(typeof(UnattributedSettings), "plain");

        Assert.Equal(Registrations(generic), Registrations(byType));
    }

    [Fact]
    public void ValidateGroups_AcceptsDistinctGroups()
    {
        var services = new ServiceCollection();
        services.AddSettings().AddGroup<UnattributedSettings>("plain").AddGroup<AttributedSettings>();

        SettingBuilderValidator.ValidateGroups(services);
    }

    [Fact]
    public void ValidateGroups_WithNoDeclarations_DoesNothing()
        => SettingBuilderValidator.ValidateGroups(new ServiceCollection());

    [Fact]
    public void ValidateGroups_RefusesAGroupWithNoRoute()
    {
        var services = new ServiceCollection();
        services.AddSettings().AddGroup<UnattributedSettings>();

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains("no route", ex.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(UnattributedSettings), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateGroups_RefusesTwoGroupsOnOneRoute()
    {
        var services = new ServiceCollection();
        services.AddSettings().AddGroup<UnattributedSettings>("same").AddGroup<AttributedSettings>("SAME");

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains("Route 'same'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateGroups_RefusesATypeDeclaredTwice()
    {
        var services = new ServiceCollection();
        services.AddSettings().AddGroup<UnattributedSettings>("one").AddGroup<UnattributedSettings>("two");

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains("declared 2 times", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateGroups_RefusesAClassWithoutAParameterlessConstructor()
    {
        var services = new ServiceCollection();
        services.AddSettings().AddGroup(typeof(NoDefaultConstructorSettings), "ctor");

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains(nameof(NoDefaultConstructorSettings), ex.Message, StringComparison.Ordinal);
        Assert.Contains("parameterless constructor", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Two declared groups resolving to one persistence key would share rows.</summary>
    [Fact]
    public void ValidateGroups_RefusesTwoGroupsWithOneName()
    {
        var services = new ServiceCollection();
        services.AddSettings()
            .AddGroup<UnattributedSettings>("one")
            .AddGroup<Elsewhere.UnattributedSettings>("two");

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains($"Name '{nameof(UnattributedSettings)}'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateGroups_ListsEveryProblem_InOneMessage()
    {
        var services = new ServiceCollection();
        services.AddSettings()
            .AddGroup<UnattributedSettings>()
            .AddGroup(typeof(NoDefaultConstructorSettings), "ctor");

        var ex = Assert.Throws<InvalidOperationException>(() => SettingBuilderValidator.ValidateGroups(services));
        Assert.Contains("no route", ex.Message, StringComparison.Ordinal);
        Assert.Contains("parameterless constructor", ex.Message, StringComparison.Ordinal);
    }

    private static List<SettingGroupRegistration> Registrations(IServiceCollection services)
        => services
            .Where(d => d.ServiceType == typeof(SettingGroupRegistration))
            .Select(d => (SettingGroupRegistration)d.ImplementationInstance!)
            .ToList();

    public class UnattributedSettings
    {
        public string? Value { get; set; }
    }

    [SettingGroup("declared-attributed", Name = "declared-group")]
    public class AttributedSettings
    {
        public string? Value { get; set; }
    }

    /// <summary>A class of the same name in another scope: the same persistence key.</summary>
    public static class Elsewhere
    {
        public class UnattributedSettings
        {
            public string? Value { get; set; }
        }
    }

    public class NoDefaultConstructorSettings(string value)
    {
        public string Value { get; set; } = value;
    }
}
