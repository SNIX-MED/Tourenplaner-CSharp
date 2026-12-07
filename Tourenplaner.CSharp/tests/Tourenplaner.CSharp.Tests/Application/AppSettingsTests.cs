using Tourenplaner.CSharp.Domain.Models;

using System.Text.Json;

namespace Tourenplaner.CSharp.Tests.Application;

public class AppSettingsTests
{
    [Fact]
    public void SidebarStartsCollapsedAndRemembersEachUsersLastState()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"UserPreferencesByUser":{"Mike":{}}}""")!;
        var mike = settings.ResolveUserPreference("Mike");
        Assert.True(mike.IsSidebarCollapsed);
        mike.IsSidebarCollapsed = false;
        settings.SetUserPreference("Mike", mike);

        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.False(restored.ResolveUserPreference("Mike").IsSidebarCollapsed);
        Assert.True(restored.ResolveUserPreference("Pascal").IsSidebarCollapsed);
    }

    [Fact]
    public void MapTopBarPreferencesKeepDefaultsAndRoundTripPerUser()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"UserPreferencesByUser":{"Mike":{}}}""")!;
        var mike = settings.ResolveUserPreference("Mike");
        Assert.Equal(new MapTopBarPreference(), mike.MapTopBar);
        Assert.False(mike.MapTopBar.ShowInfoCards);
        Assert.False(mike.MapTopBar.ShowUserSelection);
        Assert.True(mike.MapTopBar.ShowFilter);

        mike.MapTopBar = mike.MapTopBar with { ShowInfoCards = true, ShowFilter = false };
        settings.SetUserPreference("Mike", mike);
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;

        Assert.Equal(mike.MapTopBar, restored.ResolveUserPreference("Mike").MapTopBar);
        Assert.Equal(new MapTopBarPreference(), restored.ResolveUserPreference("Pascal").MapTopBar);
    }

    [Fact]
    public void TrafficRaster_DefaultsOffAndRequiresOptInForLegacyPreferences()
    {
        var defaults = new MapOverlayUserPreference();
        Assert.False(defaults.ShowTrafficFlow);
        Assert.False(defaults.ShowTrafficIncidents);
        var legacy = JsonSerializer.Deserialize<MapOverlayUserPreference>("{\"ShowTrafficFlow\":true,\"ShowTrafficIncidents\":true}")!;
        Assert.False(legacy.TrafficRasterOptInConfirmed);
        var confirmed = new MapOverlayUserPreference { ShowTrafficFlow = true, TrafficRasterOptInConfirmed = true };
        var restored = JsonSerializer.Deserialize<MapOverlayUserPreference>(JsonSerializer.Serialize(confirmed))!;
        Assert.True(restored.TrafficRasterOptInConfirmed);
        Assert.True(restored.ShowTrafficFlow);
        Assert.True(restored.UseDepartAtTraffic);
    }

    [Fact]
    public void PostgreSqlHistoryRetention_DefaultsToSixtyDays()
    {
        Assert.Equal(60, new PostgreSqlStorageSettings().ChangeHistoryRetentionDays);
    }

    [Fact]
    public void PostgreSqlHistoryRetention_LegacyJsonDefaultsToSixtyDays()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{\"PostgreSqlStorage\":{}}");

        Assert.Equal(60, settings!.PostgreSqlStorage.ChangeHistoryRetentionDays);
    }

    [Fact]
    public void WebfleetConnectionSettings_DefaultsToThirtySecondPositionRefresh()
    {
        var settings = new WebfleetConnectionSettings();

        Assert.Equal(30, settings.PositionRefreshSeconds);
    }

    [Fact]
    public void MapOverlayUserPreference_DefaultsToAvoidingFerries_WhenLegacyJsonOmitsOption()
    {
        var preference = JsonSerializer.Deserialize<MapOverlayUserPreference>("{}");

        Assert.NotNull(preference);
        Assert.True(preference.AvoidFerries);
    }

    [Fact]
    public void ResolveUserPreference_MigratesLegacyUniformTrafficBufferDefaults()
    {
        var settings = new AppSettings();
        var preference = new UserAppPreference
        {
            TrafficBufferPercentPerThirtyMinutes = 20,
            TrafficBufferPercentFrom0500To0730 = 20,
            TrafficBufferPercentFrom0730To0900 = 20,
            TrafficBufferPercentFrom0900To1530 = 20,
            TrafficBufferPercentFrom1530To1830 = 20
        };

        settings.SetUserPreference("tester", preference);

        var resolved = settings.ResolveUserPreference("tester");

        Assert.Equal(10, resolved.TrafficBufferPercentFrom0500To0730);
        Assert.Equal(20, resolved.TrafficBufferPercentFrom0730To0900);
        Assert.Equal(0, resolved.TrafficBufferPercentFrom0900To1530);
        Assert.Equal(20, resolved.TrafficBufferPercentFrom1530To1830);
    }

    [Fact]
    public void ResolveUserPreference_KeepsCustomTrafficBufferProfile()
    {
        var settings = new AppSettings();
        var preference = new UserAppPreference
        {
            TrafficBufferPercentPerThirtyMinutes = 20,
            TrafficBufferPercentFrom0500To0730 = 15,
            TrafficBufferPercentFrom0730To0900 = 25,
            TrafficBufferPercentFrom0900To1530 = 5,
            TrafficBufferPercentFrom1530To1830 = 30
        };

        settings.SetUserPreference("tester", preference);

        var resolved = settings.ResolveUserPreference("tester");

        Assert.Equal(15, resolved.TrafficBufferPercentFrom0500To0730);
        Assert.Equal(25, resolved.TrafficBufferPercentFrom0730To0900);
        Assert.Equal(5, resolved.TrafficBufferPercentFrom0900To1530);
        Assert.Equal(30, resolved.TrafficBufferPercentFrom1530To1830);
    }

    [Fact]
    public void ResolveUserPreference_MigratesLegacyNotSpecifiedStatusColorToWhite()
    {
        var settings = new AppSettings();
        var preference = new UserAppPreference
        {
            StatusColorNotSpecified = "#A3A3A3"
        };

        settings.SetUserPreference("tester", preference);

        var resolved = settings.ResolveUserPreference("tester");

        Assert.Equal(AppSettings.DefaultStatusColorNotSpecified, resolved.StatusColorNotSpecified);
        Assert.Equal("#FFFFFF", resolved.StatusColorNotSpecified);
    }

    [Fact]
    public void UserPreference_LegacyJsonDefaultsPartiallyReadyToDistinctViolet()
    {
        var preference = JsonSerializer.Deserialize<UserAppPreference>("{}");

        Assert.NotNull(preference);
        Assert.Equal(AppSettings.DefaultStatusColorPartiallyReady, preference.StatusColorPartiallyReady);
        Assert.Equal("#8B5CF6", preference.StatusColorPartiallyReady);
        Assert.NotEqual(preference.StatusColorOnTheWay, preference.StatusColorPartiallyReady);
    }

    [Fact]
    public void ResolveUserPreference_MigratesLegacyOrderedStatusColorToPink()
    {
        var settings = new AppSettings();
        settings.SetUserPreference("tester", new UserAppPreference
        {
            StatusColorOrdered = "#0EA5E9"
        });

        var resolved = settings.ResolveUserPreference("tester");

        Assert.Equal(AppSettings.DefaultStatusColorOrdered, resolved.StatusColorOrdered);
        Assert.Equal("#EC4899", resolved.StatusColorOrdered);
    }

    [Fact]
    public void ResolveUserPreference_KeepsCustomOrderedStatusColor()
    {
        var settings = new AppSettings();
        settings.SetUserPreference("tester", new UserAppPreference
        {
            StatusColorOrdered = "#BE185D"
        });

        var resolved = settings.ResolveUserPreference("tester");

        Assert.Equal("#BE185D", resolved.StatusColorOrdered);
    }

    [Theory]
    [InlineData(DeliveryMethodExtensions.FreiBordsteinkante, 10)]
    [InlineData(DeliveryMethodExtensions.MitVerteilung, 20)]
    [InlineData(DeliveryMethodExtensions.MitVerteilungMontage, 30)]
    public void ResolveMapOrderStayMinutes_UsesConfiguredValuesPerDeliveryType(string deliveryType, int expectedMinutes)
    {
        var settings = new AppSettings
        {
            StayMinutesFreiBordsteinkante = 10,
            StayMinutesMitVerteilung = 20,
            StayMinutesMitVerteilungMontage = 30
        };

        var resolved = settings.ResolveMapOrderStayMinutes(deliveryType);

        Assert.Equal(expectedMinutes, resolved);
    }

    [Fact]
    public void ResolveMapOrderStayMinutes_UsesFifteenMinutesAsDefaultForFreiBordsteinkante()
    {
        var settings = new AppSettings();

        var resolved = settings.ResolveMapOrderStayMinutes(DeliveryMethodExtensions.FreiBordsteinkante);

        Assert.Equal(15, resolved);
        Assert.Equal(15, AppSettings.DefaultStayMinutesFreiBordsteinkante);
    }

    [Fact]
    public void ApplyStayMinutesDefaultsMigration_ReplacesLegacyDefaultOnce()
    {
        var settings = new AppSettings
        {
            StayMinutesFreiBordsteinkante = 10,
            StayMinutesDefaultsVersion = 0
        };

        Assert.True(settings.ApplyStayMinutesDefaultsMigration());
        Assert.Equal(15, settings.StayMinutesFreiBordsteinkante);
        Assert.Equal(AppSettings.CurrentStayMinutesDefaultsVersion, settings.StayMinutesDefaultsVersion);

        settings.StayMinutesFreiBordsteinkante = 10;
        Assert.False(settings.ApplyStayMinutesDefaultsMigration());
        Assert.Equal(10, settings.StayMinutesFreiBordsteinkante);
    }

    [Fact]
    public void ResolveMapOrderStayMinutes_FallsBackToDefaultsForInvalidValues()
    {
        var settings = new AppSettings
        {
            StayMinutesFreiBordsteinkante = -5,
            StayMinutesMitVerteilung = -1,
            StayMinutesMitVerteilungMontage = -99
        };

        Assert.Equal(AppSettings.DefaultStayMinutesFreiBordsteinkante, settings.ResolveMapOrderStayMinutes(DeliveryMethodExtensions.FreiBordsteinkante));
        Assert.Equal(AppSettings.DefaultStayMinutesMitVerteilung, settings.ResolveMapOrderStayMinutes(DeliveryMethodExtensions.MitVerteilung));
        Assert.Equal(AppSettings.DefaultStayMinutesMitVerteilungMontage, settings.ResolveMapOrderStayMinutes(DeliveryMethodExtensions.MitVerteilungMontage));
    }

    [Fact]
    public void ResolveDefaultTomTomApiKey_UsesEnvironmentVariableWhenPresent()
    {
        var originalValue = Environment.GetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName);

        try
        {
            Environment.SetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName, " env-key ");

            var resolved = AppSettings.ResolveDefaultTomTomApiKey();

            Assert.Equal("env-key", resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName, originalValue);
        }
    }

    [Fact]
    public void ResolveDefaultTomTomApiKey_ReturnsEmptyStringWhenEnvironmentVariableMissing()
    {
        var originalValue = Environment.GetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName);

        try
        {
            Environment.SetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName, null);

            var resolved = AppSettings.ResolveDefaultTomTomApiKey();

            Assert.Equal(string.Empty, resolved);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppSettings.TomTomApiKeyEnvironmentVariableName, originalValue);
        }
    }
}
