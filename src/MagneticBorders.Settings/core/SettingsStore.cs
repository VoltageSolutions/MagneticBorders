using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MagneticBorders.Settings.Core;

/// <summary>What a read of settings.json found (see the settings app spec, Settings file).</summary>
public enum SettingsFileState
{
    /// <summary>There is no file; the settings are the defaults.</summary>
    Missing,
    /// <summary>The file was read.</summary>
    Readable,
    /// <summary>The file cannot be opened, is not valid JSON, or is not a JSON object. It must not be written over (UI-060).</summary>
    Unreadable,
    /// <summary>The file was read, and its "schema" is greater than this build's (UI-064).</summary>
    Newer,
}

/// <summary>The result of reading settings.json: the settings (the defaults unless the file was read), the state, and the reason when it is unreadable.</summary>
public sealed record SettingsRead(AppSettings Settings, SettingsFileState State, string? Error = null);

/// <summary>Thrown by Save when settings.json exists but cannot be read, so it is not written over (UI-060).</summary>
public sealed class SettingsUnreadableException : IOException
{
    /// <summary>Creates the exception with the reason the file cannot be read.</summary>
    public SettingsUnreadableException(string message) : base(message) { }
    /// <summary>Creates the exception with no message.</summary>
    public SettingsUnreadableException() { }
    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    public SettingsUnreadableException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Persistence seam for settings.json; tests replace it with a temp-file store or a scripted fake.</summary>
public interface ISettingsStore
{
    /// <summary>Reads the file and says what it found. Never throws.</summary>
    SettingsRead Read();
    /// <summary>Writes the known keys back to the file, preserving unknown ones. Throws SettingsUnreadableException when the file cannot be read, and IOException or UnauthorizedAccessException when it cannot be written.</summary>
    void Save(AppSettings settings);
    /// <summary>Renames the file to settings.json.bak, replacing an older one, and saves the defaults (UI-062). Throws IOException or UnauthorizedAccessException on failure.</summary>
    void ResetToDefaults();
    /// <summary>Last write time of the file, or DateTime.MinValue when it does not exist; used to detect outside edits.</summary>
    DateTime LastWriteUtc { get; }
    /// <summary>Full path of the settings file.</summary>
    string Path { get; }
}

/// <summary>
/// Loads and atomically saves settings.json (default %LOCALAPPDATA%\MagneticBorders\settings.json), preserving
/// keys this app does not know about and never writing over a file it cannot read. Save and ResetToDefaults are
/// serialized with a lock, so they are safe to call from any thread. Readers (the
/// engines) never see a partial file.
/// </summary>
public sealed class SettingsStore : ISettingsStore
{
    /// <summary>Indented JSON output so the file stays readable and diff-friendly.</summary>
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    /// <summary>Strict JSON, as the engines read it: a comment or a trailing comma makes the file unreadable (CFG-001).</summary>
    private static readonly JsonDocumentOptions Strict = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };
    /// <summary>Serializes concurrent saves.</summary>
    private readonly object _gate = new();

    /// <summary>Uses the given file, or DefaultPath when null.</summary>
    public SettingsStore(string? path = null) => Path = path ?? DefaultPath;

    /// <summary>Full path of the settings file.</summary>
    public string Path { get; }

    /// <summary>Path of the copy that ResetToDefaults keeps: settings.json.bak next to the file.</summary>
    public string BackupPath => Path + ".bak";

    /// <summary>Per-user data folder %LOCALAPPDATA%\MagneticBorders.</summary>
    public static string DataDir => System.IO.Path.Join(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MagneticBorders");

    /// <summary>Default settings file inside DataDir.</summary>
    public static string DefaultPath => System.IO.Path.Join(DataDir, "settings.json");

    /// <summary>Folder of the log files of Magnetic Borders and the settings app (ENG-050).</summary>
    public static string LogDir => System.IO.Path.Join(DataDir, "logs");

    /// <summary>See ISettingsStore.LastWriteUtc.</summary>
    public DateTime LastWriteUtc => File.Exists(Path) ? File.GetLastWriteTimeUtc(Path) : DateTime.MinValue;

    /// <summary>The settings in the file, or the defaults when it is missing or unreadable.</summary>
    public AppSettings Load() => Read().Settings;

    /// <summary>See ISettingsStore.Read.</summary>
    public SettingsRead Read()
    {
        var (root, state, error) = ReadRoot();
        return new SettingsRead(AppSettings.FromJson(root), state, error);
    }

    /// <summary>
    /// Re-reads the file, writes the known keys into it, writes the result to a temp file in the same folder and
    /// swaps it in with File.Replace (or File.Move for a first save). The temp file is always cleaned up. A file
    /// that cannot be read is left alone (SettingsUnreadableException).
    /// </summary>
    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            var (root, state, error) = ReadRoot();
            if (state == SettingsFileState.Unreadable) throw new SettingsUnreadableException(error ?? "settings.json cannot be read.");
            root ??= new JsonObject();
            settings.WriteTo(root);
            WriteAtomic(root);
        }
    }

    /// <summary>See ISettingsStore.ResetToDefaults.</summary>
    public void ResetToDefaults()
    {
        lock (_gate)
        {
            if (File.Exists(Path)) File.Move(Path, BackupPath, overwrite: true);
            var root = new JsonObject();
            new AppSettings().WriteTo(root);
            WriteAtomic(root);
        }
    }

    /// <summary>Writes root to a temp file in the same folder and swaps it in (CFG-022). Call with the gate held.</summary>
    private void WriteAtomic(JsonObject root)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        Directory.CreateDirectory(dir);
        var tmp = System.IO.Path.Join(dir, $".settings.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tmp, root.ToJsonString(Pretty), new UTF8Encoding(false));
            if (File.Exists(Path)) File.Replace(tmp, Path, null);
            else File.Move(tmp, Path);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>Parses the file: its root object and state, or a null root with Missing or Unreadable and the reason.</summary>
    private (JsonObject? Root, SettingsFileState State, string? Error) ReadRoot()
    {
        try
        {
            if (!File.Exists(Path)) return (null, SettingsFileState.Missing, null);
            using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0) return (null, SettingsFileState.Unreadable, "The file is empty.");
            if (JsonNode.Parse(fs, documentOptions: Strict) is not JsonObject root)
                return (null, SettingsFileState.Unreadable, "The file is not a JSON object.");
            var state = AppSettings.SchemaOf(root) is > AppSettings.Schema ? SettingsFileState.Newer : SettingsFileState.Readable;
            return (root, state, null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return (null, SettingsFileState.Unreadable, e.Message);
        }
    }
}
