using System.Buffers;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace MagneticBorders.Settings.Core;

/// <summary>Sends one command to the running engine; the seam that lets tests replace the named pipe.</summary>
public interface IEngineClient
{
    /// <summary>Sends a command such as "status" or "quit". Never throws for connection problems; returns a failed PipeResponse instead.</summary>
    Task<PipeResponse> SendAsync(string cmd, CancellationToken ct = default);
}

/// <summary>
/// Named-pipe client for the engine's pipe, \\.\pipe\MagneticBorders-&lt;user SID&gt;-&lt;session id&gt; (PIPE-001): one JSON
/// line per request and per response, one new connection per call. It only talks to a pipe whose owner is the current
/// user's SID (PIPE-002), checked after connecting. PipeOptions.CurrentUserOnly is not used: it compares the pipe's owner
/// with the token's default owner, which is the Administrators group in an elevated process, so an elevated settings
/// app would never reach the engine. Safe to call from any thread; SettingsViewModel awaits it on the UI thread.
/// </summary>
public sealed class PipeEngineClient : IEngineClient
{
    /// <summary>Start of the pipe name shared by the engines and the settings app; DefaultPipeName adds the user and the session.</summary>
    public const string PipeName = "MagneticBorders";

    /// <summary>The pipe name for the current user and session: MagneticBorders-&lt;user SID&gt;-&lt;session id&gt; (PIPE-001).</summary>
    public static string DefaultPipeName()
    {
        var sid = OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? "" : "";
        using var self = Process.GetCurrentProcess();
        return $"{PipeName}-{sid}-{self.SessionId}";
    }

    private readonly string _pipe;
    private readonly int _timeoutMs;

    /// <summary>Creates a client for pipeName (DefaultPipeName when null); timeoutMs covers connect, write, and read together.</summary>
    public PipeEngineClient(string? pipeName = null, int timeoutMs = 1000)
    {
        _pipe = pipeName ?? DefaultPipeName();
        _timeoutMs = timeoutMs;
    }

    /// <summary>
    /// True when the pipe's owner is the current user's SID (PIPE-002): the engine sets that owner explicitly, so it
    /// stays the user when either side runs elevated.
    /// </summary>
    public static bool IsOwnedByCurrentUser(PipeStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        if (!OperatingSystem.IsWindows()) return false;
        using var me = WindowsIdentity.GetCurrent();
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        return owner is not null && owner == me.User;
    }

    /// <summary>The request line for a command: {"cmd":...} and a newline, written by a JSON writer so any text is escaped.</summary>
    public static byte[] Request(string cmd)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("cmd", cmd);
            w.WriteEndObject();
        }
        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Connects, writes {"cmd":...}, reads one line and parses it. A missing engine, timeout, or I/O error yields PipeResponse.Failure("engine not reachable").</summary>
    public async Task<PipeResponse> SendAsync(string cmd, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeoutMs);
            await using var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(cts.Token).ConfigureAwait(false);
            if (!IsOwnedByCurrentUser(client)) return PipeResponse.Failure("engine not reachable");
            var req = Request(cmd);
            await client.WriteAsync(req, cts.Token).ConfigureAwait(false);
            await client.FlushAsync(cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(client, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return PipeResponse.Parse(line);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            return PipeResponse.Failure("engine not reachable");
        }
    }
}
