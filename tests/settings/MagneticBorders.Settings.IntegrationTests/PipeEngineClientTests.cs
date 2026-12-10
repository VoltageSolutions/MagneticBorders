using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using MagneticBorders.Settings.Core;
using Xunit;

namespace MagneticBorders.Settings.Tests;

[SupportedOSPlatform("windows")]
public class PipeEngineClientTests
{
    private static string UniquePipe() => "MagneticBordersTest-" + Guid.NewGuid().ToString("N");

    // Like the engines (PIPE-002): the current user's SID is the explicit owner, and the only SID allowed in. The owner
    // stays the user on an elevated runner, where the token's default owner is the Administrators group.
    private static NamedPipeServerStream NewServer(string name) => NewServer(name, owner: null);

    private static NamedPipeServerStream NewServer(string name, SecurityIdentifier? owner)
    {
        using var me = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.SetOwner(owner ?? me.User!);
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    /// <summary>Accepts one client, reads its request line, optionally answers with <paramref name="reply"/>, and returns the request.</summary>
    private static Task<string> ServeOnceAsync(NamedPipeServerStream server, string? reply, int holdMs = 0) =>
        Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            var line = await reader.ReadLineAsync() ?? "";
            if (reply is not null)
            {
                await server.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"));
                await server.FlushAsync();
            }
            if (holdMs > 0) await Task.Delay(holdMs);
            return line;
        });

    [Fact]
    public void DefaultPipeName_IsTheSharedContract() =>
        Assert.Equal("MagneticBorders", PipeEngineClient.PipeName);

    [Theory]
    [InlineData("status", "{\"cmd\":\"status\"}\n")]
    [InlineData("a\"b\\c", "{\"cmd\":\"a\\u0022b\\\\c\"}\n")]
    public void Request_IsOneJsonLineWithTheCommandEscaped(string cmd, string expected) =>
        Assert.Equal(expected, Encoding.UTF8.GetString(PipeEngineClient.Request(cmd)));

    [Fact]
    public void DefaultPipeName_AddsTheUserAndTheSession()
    {
        // PIPE-001: MagneticBorders-<user SID>-<session id>
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var name = PipeEngineClient.DefaultPipeName();
        Assert.StartsWith("MagneticBorders-S-1-", name, StringComparison.Ordinal);
        Assert.EndsWith("-" + self.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture), name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendAsync_WritesCommandLine_AndParsesReply()
    {
        var name = UniquePipe();
        using var server = NewServer(name);
        var served = ServeOnceAsync(server, "{\"ok\":true,\"engine\":\"cpp\",\"version\":\"1\",\"pid\":3,\"uptime_s\":8}");
        var r = await new PipeEngineClient(name, 5000).SendAsync("status");
        Assert.Equal("{\"cmd\":\"status\"}", await served);
        Assert.True(r.Ok);
        Assert.Equal("cpp", r.Status!.Engine);
        Assert.Equal(8, r.Status.UptimeSeconds);
    }

    [Fact]
    public async Task SendAsync_RefusesAPipeOwnedBySomeoneElse()
    {
        // PIPE-002: the client talks only to a pipe its own user owns, so another account's pipe under the engine's
        // name is never trusted, even when it answers. Only an elevated process can make the Administrators group the
        // owner, so this runs on the elevated CI runner and returns early in a normal session.
        if (!OperatingSystem.IsWindows()) return;
        using var me = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return;
        var name = UniquePipe();
        using var server = NewServer(name, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        _ = ServeOnceAsync(server, "{\"ok\":true,\"engine\":\"cpp\"}");
        var r = await new PipeEngineClient(name, 2000).SendAsync("status");
        Assert.False(r.Ok);
        Assert.Equal("engine not reachable", r.Error);
    }

    [Fact]
    public async Task SendAsync_ErrorReply_IsReturnedAsFailure()
    {
        var name = UniquePipe();
        using var server = NewServer(name);
        var served = ServeOnceAsync(server, "{\"ok\":false,\"error\":\"unknown command\"}");
        var r = await new PipeEngineClient(name, 5000).SendAsync("bogus");
        await served;
        Assert.False(r.Ok);
        Assert.Equal("unknown command", r.Error);
    }

    [Fact]
    public async Task SendAsync_ServerClosesWithoutReply_IsEmptyResponse()
    {
        var name = UniquePipe();
        using var server = NewServer(name);
        var served = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            await reader.ReadLineAsync();
            server.Disconnect();
        });
        var r = await new PipeEngineClient(name, 5000).SendAsync("status");
        await served;
        Assert.False(r.Ok);
        Assert.Equal("empty response", r.Error);
    }

    [Fact]
    public async Task SendAsync_NoServer_ReportsEngineNotReachable()
    {
        var r = await new PipeEngineClient(UniquePipe(), 150).SendAsync("status");
        Assert.False(r.Ok);
        Assert.Equal("engine not reachable", r.Error);
    }

    [Fact]
    public async Task SendAsync_SlowServer_TimesOut()
    {
        var name = UniquePipe();
        using var server = NewServer(name);
        var served = ServeOnceAsync(server, null, holdMs: 1500);
        var r = await new PipeEngineClient(name, 300).SendAsync("status");
        Assert.False(r.Ok);
        Assert.Equal("engine not reachable", r.Error);
        await served;
    }

    [Fact]
    public async Task SendAsync_CancelledToken_ReportsEngineNotReachable()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var r = await new PipeEngineClient(UniquePipe(), 5000).SendAsync("status", cts.Token);
        Assert.False(r.Ok);
        Assert.Equal("engine not reachable", r.Error);
    }
}
