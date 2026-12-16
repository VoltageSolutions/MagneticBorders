using System.Text.Json.Nodes;
using MagneticBorders.Settings.Core;
using Xunit;

namespace MagneticBorders.Settings.Tests;

public class AttractionStyleTests
{
    private const int Snap = (int)AttractionStyle.Snap;
    private const int Stop = (int)AttractionStyle.Stop;
    private const int Custom = (int)AttractionStyle.Custom;

    private sealed class DownClient : IEngineClient
    {
        public Task<PipeResponse> SendAsync(string cmd, CancellationToken ct = default) =>
            Task.FromResult(PipeResponse.Failure("engine not reachable"));
    }

    private static SettingsViewModel Make(TempDir t) => new(new SettingsStore(t.File), new DownClient(), 60_000, "1.0.0");

    private static JsonObject Snapped(TempDir t) => (JsonObject)JsonNode.Parse(File.ReadAllText(t.File))!["attraction"]!;

    [Fact]
    public void Presets_MatchTheirValues_AndSnapIsTheDefault()
    {
        Assert.Equal(AttractionStyle.Snap, AttractionPresets.Match(new(16, 24, 600)));
        Assert.Equal(AttractionStyle.Stop, AttractionPresets.Match(new(0, 40, 600)));
        Assert.Equal(AttractionStyle.Custom, AttractionPresets.Match(new(0, 24, 600)));
        Assert.Equal(AttractionStyle.Custom, AttractionPresets.Match(new(16, 24, 900)));
        var d = new AppSettings();
        Assert.Equal(new AttractionTuning(d.AttractionDistancePx, d.AttractionBreakawayPx, d.AttractionMaxSpeed), AttractionPresets.Values(AttractionStyle.Snap));
        Assert.Throws<ArgumentOutOfRangeException>(() => AttractionPresets.Values(AttractionStyle.Custom));
    }

    [Fact]
    public void Defaults_ShowSnap()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        Assert.Equal(Snap, vm.AttractionStyleIndex);
        Assert.False(vm.FineTuneExpanded);
    }

    [Fact]
    public void ChoosingAPreset_SetsBothDistances_AndSaves()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionStyleIndex = Stop;
        Assert.Equal(0, vm.AttractionDistance);
        Assert.Equal(40, vm.AttractionBreakaway);
        Assert.Equal(Stop, vm.AttractionStyleIndex);
        vm.FlushSave();
        Assert.Equal(0, (int)Snapped(t)["distance_px"]!);
        Assert.Equal(40, (int)Snapped(t)["breakaway_px"]!);
        Assert.Null(Snapped(t)["custom"]);  // a preset is not remembered as custom

        vm.AttractionStyleIndex = Snap;
        Assert.Equal((16.0, 24.0), (vm.AttractionDistance, vm.AttractionBreakaway));
    }

    [Fact]
    public void ChangingADistance_SwitchesToCustom_AndChoosingCustomBringsItBack()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionDistance = 4;
        vm.AttractionBreakaway = 30;
        Assert.Equal(Custom, vm.AttractionStyleIndex);

        vm.AttractionStyleIndex = Stop;
        Assert.Equal((0.0, 40.0), (vm.AttractionDistance, vm.AttractionBreakaway));

        vm.AttractionStyleIndex = Custom;
        Assert.Equal((4.0, 30.0), (vm.AttractionDistance, vm.AttractionBreakaway));
        Assert.Equal(Custom, vm.AttractionStyleIndex);
        Assert.True(vm.FineTuneExpanded);
    }

    [Fact]
    public void ChangingTheSpeed_SwitchesToCustom_AndTheSpeedComesBackWithCustom()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionMaxSpeed = 1200;
        Assert.Equal(Custom, vm.AttractionStyleIndex);

        vm.AttractionStyleIndex = Stop;
        Assert.Equal(600, vm.AttractionMaxSpeed);  // a preset sets the speed too

        vm.AttractionStyleIndex = Custom;
        Assert.Equal((16.0, 24.0, 1200.0), (vm.AttractionDistance, vm.AttractionBreakaway, vm.AttractionMaxSpeed));
    }

    [Fact]
    public void CustomDistances_AreSaved_AndRememberedAfterARestart()
    {
        using var t = new TempDir();
        using (var vm = Make(t))
        {
            vm.AttractionBreakaway = 36;  // 16, 36: custom
            vm.AttractionStyleIndex = Snap;
            vm.FlushSave();
        }
        Assert.Equal(16, (int)Snapped(t)["custom"]!["distance_px"]!);
        Assert.Equal(36, (int)Snapped(t)["custom"]!["breakaway_px"]!);
        Assert.Equal(600, (int)Snapped(t)["custom"]!["max_speed"]!);

        using var again = Make(t);
        Assert.Equal(Snap, again.AttractionStyleIndex);
        again.AttractionStyleIndex = Custom;
        Assert.Equal((16.0, 36.0), (again.AttractionDistance, again.AttractionBreakaway));
    }

    [Fact]
    public void ChoosingCustom_WithNothingRemembered_KeepsTheValues_AndShowsCustom()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionStyleIndex = Custom;
        Assert.Equal((16.0, 24.0), (vm.AttractionDistance, vm.AttractionBreakaway));
        Assert.Equal(Custom, vm.AttractionStyleIndex);
        Assert.True(vm.FineTuneExpanded);
        // Moving a slider then shows whatever the values match.
        vm.AttractionDistance = 0;
        vm.AttractionBreakaway = 40;
        Assert.Equal(Stop, vm.AttractionStyleIndex);
    }

    [Fact]
    public void DistancesSetByHand_CountAsTheRememberedCustomOnes()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File, "{\"attraction\":{\"distance_px\":8,\"breakaway_px\":30}}");
        using var vm = Make(t);
        Assert.Equal(Custom, vm.AttractionStyleIndex);
        vm.AttractionStyleIndex = Snap;
        vm.AttractionStyleIndex = Custom;
        Assert.Equal((8.0, 30.0), (vm.AttractionDistance, vm.AttractionBreakaway));
    }

    [Fact]
    public void RestoreDefaults_ResetsTheSection_ButKeepsTheSwitchAndTheCustomValues()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionEnabled = true;
        vm.AttractionDistance = 5;
        vm.AttractionMaxSpeed = 2000;
        vm.AttractionScreenEdges = false;
        vm.AttractionWindows = false;
        vm.AttractionGrabAndMove = true;
        vm.RestoreAttractionDefaultsCommand.Execute(null);
        Assert.Equal(Snap, vm.AttractionStyleIndex);
        Assert.Equal(600, vm.AttractionMaxSpeed);
        Assert.True(vm.AttractionScreenEdges);
        Assert.True(vm.AttractionWindows);
        Assert.True(vm.AttractionEnabled);
        Assert.True(vm.AttractionGrabAndMove);  // UI-069: the Grab And Move toggle stays
        vm.AttractionStyleIndex = Custom;
        Assert.Equal((5.0, 24.0, 2000.0), (vm.AttractionDistance, vm.AttractionBreakaway, vm.AttractionMaxSpeed));
    }

    [Fact]
    public void OutOfRangeStyle_IsIgnored()
    {
        using var t = new TempDir();
        using var vm = Make(t);
        vm.AttractionStyleIndex = 7;
        vm.AttractionStyleIndex = -1;
        Assert.Equal(Snap, vm.AttractionStyleIndex);
    }

    [Fact]
    public void Custom_RoundTripsThroughJson_AndAPartialOneIsIgnored()
    {
        var s = new AppSettings { AttractionCustom = new(99, 200, 9000) };
        var root = new JsonObject { ["attraction"] = new JsonObject { ["other"] = 1 } };
        s.WriteTo(root);
        Assert.Equal(1, (int)root["attraction"]!["other"]!);
        var back = AppSettings.FromJson(root);
        Assert.Equal(new AttractionTuning(AppSettings.MaxZone, AppSettings.MaxBreakaway, AppSettings.MaxSpeed), back.AttractionCustom);

        var partial = AppSettings.FromJson((JsonObject)JsonNode.Parse("{\"attraction\":{\"custom\":{\"distance_px\":3,\"breakaway_px\":30}}}")!);
        Assert.Null(partial.AttractionCustom);
    }
}
