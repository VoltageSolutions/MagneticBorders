using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using MagneticBorders.Settings.Core;
using Xunit;

namespace MagneticBorders.Settings.Tests;

public class AppSettingsTests
{
    private static AppSettings Parse(string json) => AppSettings.FromJson(JsonNode.Parse(json)!.AsObject());

    [Fact]
    public void FromJson_Null_GivesDefaults()
    {
        var s = AppSettings.FromJson(null);
        Assert.True(s.Enabled);
        Assert.Equal(12, s.CouplingTolerancePx);
        Assert.Empty(s.ExcludedApps);
        Assert.Equal(16, s.AttractionDistancePx);
        Assert.Equal(24, s.AttractionBreakawayPx);
        Assert.Equal(600, s.AttractionMaxSpeed);
        Assert.True(s.AttractionScreenEdges);
        Assert.True(s.AttractionWindows);
        Assert.False(s.AttractionGrabAndMove);
    }

    /// <summary>CFG-027, CFG-010: warnings.elevated_apps is a boolean, on by default.</summary>
    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"warnings\":{\"elevated_apps\":false}}", false)]
    [InlineData("{\"warnings\":{\"elevated_apps\":\"no\"}}", true)]
    [InlineData("{\"warnings\":false}", true)]
    public void FromJson_ElevatedAppsWarning_IsABooleanThatIsOnByDefault(string json, bool expected) =>
        Assert.Equal(expected, Parse(json).WarnElevatedApps);

    /// <summary>CFG-027, CFG-021: the warning is written, and other keys under "warnings" stay.</summary>
    [Fact]
    public void WriteTo_WritesTheElevatedAppsWarningAndKeepsOtherWarnings()
    {
        var root = new JsonObject { ["warnings"] = new JsonObject { ["future"] = 1 } };
        new AppSettings { WarnElevatedApps = false }.WriteTo(root);
        Assert.False(root["warnings"]!["elevated_apps"]!.GetValue<bool>());
        Assert.Equal(1, root["warnings"]!["future"]!.GetValue<int>());
    }

    /// <summary>CFG-026, CFG-010: attraction.grab_and_move is a boolean, off by default.</summary>
    [Theory]
    [InlineData("{\"attraction\":{\"grab_and_move\":true}}", true)]
    [InlineData("{\"attraction\":{\"grab_and_move\":false}}", false)]
    [InlineData("{\"attraction\":{\"grab_and_move\":1}}", false)]
    [InlineData("{\"attraction\":{}}", false)]
    public void FromJson_GrabAndMove_IsABooleanThatIsOffByDefault(string json, bool expected) =>
        Assert.Equal(expected, Parse(json).AttractionGrabAndMove);

    [Fact]
    public void WriteTo_WritesGrabAndMove()
    {
        var root = new JsonObject();
        new AppSettings { AttractionGrabAndMove = true }.WriteTo(root);
        Assert.True(root["attraction"]!["grab_and_move"]!.GetValue<bool>());
        new AppSettings().WriteTo(root);
        Assert.False(root["attraction"]!["grab_and_move"]!.GetValue<bool>());
    }

    [Fact]
    public void FromJson_ReadsNewAttractionKeys()
    {
        var s = Parse("{\"attraction\":{\"breakaway_px\":40,\"max_speed\":1500,\"screen_edges\":false,\"windows\":false}}");
        Assert.Equal(40, s.AttractionBreakawayPx);
        Assert.Equal(1500, s.AttractionMaxSpeed);
        Assert.False(s.AttractionScreenEdges);
        Assert.False(s.AttractionWindows);
    }

    [Fact]
    public void FromJson_NewAttractionKeysWithWrongTypes_FallBackToDefaults()
    {
        var s = Parse("{\"attraction\":{\"breakaway_px\":\"far\",\"max_speed\":false,\"screen_edges\":1,\"windows\":\"yes\"}}");
        Assert.Equal(24, s.AttractionBreakawayPx);
        Assert.Equal(600, s.AttractionMaxSpeed);
        Assert.True(s.AttractionScreenEdges);
        Assert.True(s.AttractionWindows);
    }

    [Theory]
    [InlineData("{\"attraction\":{\"breakaway_px\":-1}}", 0)]
    [InlineData("{\"attraction\":{\"breakaway_px\":128}}", 128)]
    [InlineData("{\"attraction\":{\"breakaway_px\":129}}", 128)]
    [InlineData("{\"attraction\":{\"breakaway_px\":30.6}}", 31)]
    public void FromJson_Breakaway_IsRoundedAndClamped(string json, int expected) =>
        Assert.Equal(expected, Parse(json).AttractionBreakawayPx);

    [Theory]
    [InlineData("{\"attraction\":{\"max_speed\":0}}", 100)]
    [InlineData("{\"attraction\":{\"max_speed\":99}}", 100)]
    [InlineData("{\"attraction\":{\"max_speed\":5000}}", 5000)]
    [InlineData("{\"attraction\":{\"max_speed\":5001}}", 5000)]
    [InlineData("{\"attraction\":{\"max_speed\":750.4}}", 750)]
    public void FromJson_MaxSpeed_IsRoundedAndClamped(string json, int expected) =>
        Assert.Equal(expected, Parse(json).AttractionMaxSpeed);

    [Fact]
    public void WriteTo_NewAttractionKeys_AreClampedAndUnknownAttractionKeysSurvive()
    {
        var root = JsonNode.Parse("{\"attraction\":{\"future\":\"x\"}}")!.AsObject();
        new AppSettings { AttractionBreakawayPx = 500, AttractionMaxSpeed = 5, AttractionScreenEdges = false, AttractionWindows = false }.WriteTo(root);
        var attraction = root["attraction"]!;
        Assert.Equal("x", attraction["future"]!.GetValue<string>());
        Assert.Equal(128, attraction["breakaway_px"]!.GetValue<int>());
        Assert.Equal(100, attraction["max_speed"]!.GetValue<int>());
        Assert.False(attraction["screen_edges"]!.GetValue<bool>());
        Assert.False(attraction["windows"]!.GetValue<bool>());
    }

    [Fact]
    public void FromJson_ReadsEveryKnownKey()
    {
        var s = Parse("{\"enabled\":false,\"coupling\":{\"enabled\":false,\"tolerance_px\":5}," +
            "\"attraction\":{\"enabled\":false,\"distance_px\":7},\"ui\":{\"flyout_backdrop\":\"solid\"},\"excluded_apps\":[\"a.exe\"]}");
        Assert.False(s.Enabled);
        Assert.False(s.CouplingEnabled);
        Assert.Equal(5, s.CouplingTolerancePx);
        Assert.False(s.AttractionEnabled);
        Assert.Equal(7, s.AttractionDistancePx);
        Assert.Equal(FlyoutBackdrop.Solid, s.FlyoutBackdrop);
        Assert.Equal(new[] { "a.exe" }, s.ExcludedApps);
    }

    [Fact]
    public void FromJson_WrongTypes_FallBackToDefaults()
    {
        var s = Parse("{\"enabled\":\"yes\",\"coupling\":{\"enabled\":1,\"tolerance_px\":\"x\"}," +
            "\"attraction\":{\"enabled\":\"no\",\"distance_px\":true},\"excluded_apps\":\"notalist\"}");
        Assert.True(s.Enabled);
        Assert.True(s.CouplingEnabled);
        Assert.Equal(12, s.CouplingTolerancePx);
        Assert.True(s.AttractionEnabled);
        Assert.Equal(16, s.AttractionDistancePx);
        Assert.Empty(s.ExcludedApps);
    }

    [Theory]
    [InlineData("{\"coupling\":{\"tolerance_px\":12.6}}", 13)]
    [InlineData("{\"coupling\":{\"tolerance_px\":12.5}}", 13)]   // CFG-024: halves away from zero
    [InlineData("{\"coupling\":{\"tolerance_px\":10.5}}", 11)]
    [InlineData("{\"coupling\":{\"tolerance_px\":-4}}", 0)]
    [InlineData("{\"coupling\":{\"tolerance_px\":64}}", 64)]
    [InlineData("{\"coupling\":{\"tolerance_px\":65}}", 64)]
    public void FromJson_Tolerance_IsRoundedAndClamped(string json, int expected) =>
        Assert.Equal(expected, Parse(json).CouplingTolerancePx);

    [Fact]
    public void FromJson_ExcludedApps_TrimsAndSkipsJunk()
    {
        var s = Parse("{\"excluded_apps\":[\"  game.exe \",\"\",\"   \",null,5,\"b.exe\"]}");
        Assert.Equal(new[] { "game.exe", "b.exe" }, s.ExcludedApps);
    }

    [Theory]
    [InlineData("solid", FlyoutBackdrop.Solid)]
    [InlineData("SOLID", FlyoutBackdrop.Solid)]
    [InlineData("translucent", FlyoutBackdrop.Translucent)]
    [InlineData("other", FlyoutBackdrop.Translucent)]
    [InlineData(null, FlyoutBackdrop.Translucent)]
    public void BackdropFromJson_MapsValues(string? json, FlyoutBackdrop expected) =>
        Assert.Equal(expected, AppSettings.BackdropFromJson(json));

    [Fact]
    public void BackdropToJson_MapsValues()
    {
        Assert.Equal("solid", AppSettings.BackdropToJson(FlyoutBackdrop.Solid));
        Assert.Equal("translucent", AppSettings.BackdropToJson(FlyoutBackdrop.Translucent));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(30, 30)]
    [InlineData(64, 64)]
    [InlineData(500, 64)]
    public void ClampZone_LimitsToRange(int input, int expected) =>
        Assert.Equal(expected, AppSettings.ClampZone(input));

    [Fact]
    public void Clone_DoesNotShareTheExcludedList()
    {
        var a = new AppSettings { CouplingTolerancePx = 3 };
        var b = a.Clone();
        b.ExcludedApps.Add("x.exe");
        b.CouplingTolerancePx = 9;
        Assert.Empty(a.ExcludedApps);
        Assert.Equal(3, a.CouplingTolerancePx);
        Assert.Equal(9, b.CouplingTolerancePx);
    }

    [Fact]
    public void WriteTo_WritesSchemaAndClampsAndKeepsUnknownKeys()
    {
        var root = JsonNode.Parse("{\"keep\":1,\"coupling\":{\"extra\":true},\"ui\":{\"theme\":\"t\"}}")!.AsObject();
        new AppSettings { CouplingTolerancePx = 900, AttractionDistancePx = -2, FlyoutBackdrop = FlyoutBackdrop.Solid }.WriteTo(root);
        Assert.Equal(1, root["schema"]!.GetValue<int>());
        Assert.Equal(1, root["keep"]!.GetValue<int>());
        Assert.True(root["coupling"]!["extra"]!.GetValue<bool>());
        Assert.Equal(64, root["coupling"]!["tolerance_px"]!.GetValue<int>());
        Assert.Equal(0, root["attraction"]!["distance_px"]!.GetValue<int>());
        Assert.Equal("t", root["ui"]!["theme"]!.GetValue<string>());
        Assert.Equal("solid", root["ui"]!["flyout_backdrop"]!.GetValue<string>());
        Assert.Empty(root["excluded_apps"]!.AsArray());
    }

    [Fact]
    public void WriteTo_ThenFromJson_RoundTrips()
    {
        var original = new AppSettings
        {
            Enabled = false,
            CouplingEnabled = false,
            CouplingTolerancePx = 20,
            AttractionEnabled = false,
            AttractionDistancePx = 33,
            AttractionBreakawayPx = 70,
            AttractionMaxSpeed = 2000,
            AttractionScreenEdges = false,
            AttractionWindows = false,
            AttractionGrabAndMove = true,
            WarnElevatedApps = false,
            FlyoutBackdrop = FlyoutBackdrop.Solid,
            ExcludedApps = new List<string> { "one.exe", "two.exe" },
        };
        var root = new JsonObject();
        original.WriteTo(root);
        var copy = AppSettings.FromJson(root);
        Assert.False(copy.Enabled);
        Assert.False(copy.CouplingEnabled);
        Assert.Equal(20, copy.CouplingTolerancePx);
        Assert.False(copy.AttractionEnabled);
        Assert.Equal(33, copy.AttractionDistancePx);
        Assert.Equal(70, copy.AttractionBreakawayPx);
        Assert.Equal(2000, copy.AttractionMaxSpeed);
        Assert.False(copy.AttractionScreenEdges);
        Assert.False(copy.AttractionWindows);
        Assert.True(copy.AttractionGrabAndMove);
        Assert.False(copy.WarnElevatedApps);
        Assert.Equal(FlyoutBackdrop.Solid, copy.FlyoutBackdrop);
        Assert.Equal(original.ExcludedApps, copy.ExcludedApps);
    }
}

public class AppInfoTests
{
    private static AssemblyBuilder Dynamic(string? informationalVersion)
    {
        var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("MbDynamic" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        if (informationalVersion is not null)
        {
            var ctor = typeof(AssemblyInformationalVersionAttribute).GetConstructor(new[] { typeof(string) })!;
            ab.SetCustomAttribute(new CustomAttributeBuilder(ctor, new object[] { informationalVersion }));
        }
        return ab;
    }

    [Fact]
    public void FromAssembly_StripsBuildMetadata() =>
        Assert.Equal("1.2.3", AppInfo.FromAssembly(Dynamic("1.2.3+abcdef")).Version);

    [Fact]
    public void FromAssembly_KeepsPlainVersion() =>
        Assert.Equal("4.5.6", AppInfo.FromAssembly(Dynamic("4.5.6")).Version);

    [Fact]
    public void FromAssembly_MissingAttribute_Gives000() =>
        Assert.Equal("0.0.0", AppInfo.FromAssembly(Dynamic(null)).Version);

    [Fact]
    public void FromEntryAssembly_ReturnsAVersion() =>
        Assert.False(string.IsNullOrEmpty(AppInfo.FromEntryAssembly().Version));

    [Fact]
    public void CoreAssembly_HasNoPlusInVersion() =>
        Assert.DoesNotContain('+', AppInfo.FromAssembly(typeof(AppInfo).Assembly).Version);
}
