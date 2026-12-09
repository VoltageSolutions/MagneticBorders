using MagneticBorders.Settings.Core;
using Xunit;

namespace MagneticBorders.Settings.Tests;

public class PipeResponseParseTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankLine_IsEmptyResponse(string line) =>
        Assert.Equal("empty response", PipeResponse.Parse(line).Error);

    [Fact]
    public void NonObject_IsRejected()
    {
        Assert.Equal("response is not an object", PipeResponse.Parse("null").Error);
        Assert.Equal("response is not an object", PipeResponse.Parse("[1,2]").Error);
    }

    [Fact]
    public void OkFalseWithoutError_UsesUnknownError() =>
        Assert.Equal("unknown error", PipeResponse.Parse("{\"ok\":false}").Error);

    [Fact]
    public void MissingOk_IsTreatedAsFailure() =>
        Assert.False(PipeResponse.Parse("{\"engine\":\"cpp\"}").Ok);

    [Fact]
    public void OkWithoutEngine_HasNoStatus()
    {
        var r = PipeResponse.Parse("{\"ok\":true}");
        Assert.True(r.Ok);
        Assert.Null(r.Error);
        Assert.Null(r.Status);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"ok\":true,\"engine\":\"cpp\",\"pid\":\"abc\"}")]
    [InlineData("{\"ok\":\"maybe\"}")]
    public void WrongTypes_AreMalformed(string line)
    {
        var r = PipeResponse.Parse(line);
        Assert.False(r.Ok);
        Assert.Equal("malformed response", r.Error);
    }

    [Fact]
    public void MissingStatusFields_UseDefaults()
    {
        var s = PipeResponse.Parse("{\"ok\":true,\"engine\":\"dotnet\"}").Status!;
        Assert.Equal("dotnet", s.Engine);
        Assert.Equal("", s.Version);
        Assert.Equal(0, s.Pid);
        Assert.True(s.Enabled);
        Assert.True(s.CouplingEnabled);
        Assert.Equal(0, s.TolerancePx);
        Assert.Equal(0, s.Drags);
        Assert.Equal(0, s.CoupledDrags);
        Assert.Equal(0, s.UptimeSeconds);
    }

    [Fact]
    public void FullStatus_ParsesCouplingObject()
    {
        var s = PipeResponse.Parse("{\"ok\":true,\"engine\":\"rust\",\"version\":\"9\",\"pid\":7,\"enabled\":false," +
            "\"coupling\":{\"enabled\":false,\"tolerance_px\":21},\"drags\":5,\"coupled_drags\":4,\"uptime_s\":99}").Status!;
        Assert.False(s.Enabled);
        Assert.False(s.CouplingEnabled);
        Assert.Equal(21, s.TolerancePx);
        Assert.Equal(5, s.Drags);
        Assert.Equal("9", s.Version);
    }

    [Fact]
    public void Failure_BuildsFailedResponse()
    {
        var r = PipeResponse.Failure("boom");
        Assert.False(r.Ok);
        Assert.Equal("boom", r.Error);
        Assert.Null(r.Status);
    }
}
