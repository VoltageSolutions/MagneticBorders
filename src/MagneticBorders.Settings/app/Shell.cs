using System.ComponentModel;
using System.Diagnostics;
using MagneticBorders.Settings.Core;

namespace MagneticBorders.Settings;

/// <summary>Opens files and folders the way File Explorer does. Failures are written to the crash log and never thrown. UI thread.</summary>
internal static class Shell
{
    /// <summary>Opens a file in the app Windows uses for its type, or in Notepad when that fails (UI-061).</summary>
    public static void OpenFile(string path)
    {
        if (Start(new ProcessStartInfo(path) { UseShellExecute = true })) return;
        var notepad = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
        notepad.ArgumentList.Add(path);
        Start(notepad);
    }

    /// <summary>Creates a folder when it does not exist and opens it in File Explorer (UI-031).</summary>
    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("Shell", e, App.CrashLogPath);
            return;
        }
        var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        explorer.ArgumentList.Add(path);
        Start(explorer);
    }

    /// <summary>Starts a process and lets it run. Returns false, after logging, when it cannot start.</summary>
    private static bool Start(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info)?.Dispose();
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            CrashLog.Write("Shell", e, App.CrashLogPath);
            return false;
        }
    }
}
