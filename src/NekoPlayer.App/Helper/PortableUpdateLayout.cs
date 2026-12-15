using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WinUIMusicPlayer.Helper;

/// <summary>Launcher and player agree on a versioned install and a private handoff protocol.</summary>
internal static class PortableUpdateLayout
{
    internal const string Entry = "NekoPlayer.exe";
    internal const string Versions = "versions";
    internal const string Current = "current.txt";
    internal const string Previous = "previous.txt";
    internal const string Staging = "update-staging";
    internal const string Schema = "portable-schema.txt";
    internal const string TrialVariable = "NEKOPLAYER_UPDATE_TRIAL";

    internal static string EventName(string id, string signal) => $@"Local\NekoPlayer.Update.{id}.{signal}";

    internal static string InstallationMutexName(string root)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        return $@"Local\NekoPlayer.Portable.{key}";
    }

    // An explicit source -> target declaration lets a verified future package own
    // its migration without depending on the launcher originally installed on disk.
    internal const string Protocol = "portable-update-v1.txt";
    internal static string ControllerPath(string root, string transaction) =>
        Path.Combine(root, Staging, $"controller-{transaction}.exe");

    internal static bool SupportsHandoff(string candidate, string source, string target)
    {
        var file = new FileInfo(Path.Combine(candidate, Protocol));
        if (!file.Exists || file.Length > 4096) return false;
        string[] lines = File.ReadAllLines(file.FullName);
        return lines.Length >= 2 && lines[0] == target && Array.IndexOf(lines, source, 1) >= 1;
    }

    internal static string? FindCurrentRoot(string baseDirectory)
    {
        var version = new DirectoryInfo(baseDirectory);
        if (version.Parent is not { Name: Versions, Parent: { } root } ||
            !string.Equals(ReadSlot(root.FullName, Current), version.Name, StringComparison.Ordinal) ||
            !File.Exists(Path.Combine(root.FullName, Entry)))
            return null;
        return root.FullName;
    }

    internal static string? ReadSlot(string root, string pointer)
    {
        string path = Path.Combine(root, pointer);
        if (!File.Exists(path)) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > 128) return null;
        using var reader = new StreamReader(input);
        string slot = reader.ReadToEnd().Trim();
        return slot.Length is > 1 and < 96 && slot[0] == 'v' &&
            slot.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') ? slot : null;
    }

    internal static string VersionDirectory(string root, string slot) => Path.Combine(root, Versions, slot);

    internal static bool HasPayload(string path) =>
        File.Exists(Path.Combine(path, Entry)) &&
        File.Exists(Path.Combine(path, "NekoPlayer.dll")) &&
        File.Exists(Path.Combine(path, "NekoPlayer.pri")) &&
        File.Exists(Path.Combine(path, "AudioPlayer.exe")) &&
        File.Exists(Path.Combine(path, "AudioAnalysisWorker.exe")) &&
        File.Exists(Path.Combine(path, Schema));
}
