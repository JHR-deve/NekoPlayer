using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;

namespace WinUIMusicPlayer;

// Used only in the 1.0.2-compatible first stage of the 2.0.0 upgrade.
internal static class Upgrade200
{
    private const string CompleteCommand = "--complete-v200-upgrade";
    private static readonly DirectoryInfo Bridge = new(AppContext.BaseDirectory);
    private static DirectoryInfo Root => Bridge.Parent is { Name: "versions", Parent: { } root }
        ? root : throw new InvalidDataException("Invalid update layout.");
    private static string PlayerSlot => Bridge.Name + "-player";
    private static string Player => PortableUpdateLayout.VersionDirectory(Root.FullName, PlayerSlot);
    private static string Manifest => Path.Combine(Bridge.FullName, "upgrade-v200", "files.tsv");

    internal static Task PrepareAsync() => Task.Run(() =>
    {
        if (File.Exists(Path.Combine(Player, "portable-schema.txt")))
        {
            VerifyFiles(Player, copy: false);
            return;
        }

        string temp = Player + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(temp);
        try
        {
            VerifyFiles(temp, copy: true);
            if (!PortableUpdateLayout.HasPayload(temp) ||
                File.ReadAllText(Path.Combine(temp, PortableUpdateLayout.Schema)).Trim() != "11:4" ||
                FileVersionInfo.GetVersionInfo(Path.Combine(temp, PortableUpdateLayout.Entry)).FileVersion != "2.0.0.0")
                throw new InvalidDataException("Incomplete 2.0.0 installation.");
            Directory.Move(temp, Player);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    });

    private static void VerifyFiles(string destination, bool copy)
    {
        foreach (string line in File.ReadLines(Manifest))
        {
            string[] fields = line.Split('\t');
            if (fields.Length != 3 || fields[0] is not ("shared" or "new") ||
                fields[1].Length != 64 || !Array.TrueForAll(fields[1].ToCharArray(), char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid upgrade manifest.");
            string path = fields[2];
            if (path.Contains('\\') || path.Contains(':') || Path.IsPathRooted(path) ||
                Array.Exists(path.Split('/'), p => p is "" or "." or ".."))
                throw new InvalidDataException("Invalid upgrade file path.");
            string target = Path.Combine(destination, path);
            if (copy)
            {
                string source = fields[0] == "shared" ? Bridge.FullName : Path.Combine(Bridge.FullName, "upgrade-v200", "files");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(source, path), target);
            }
            using var stream = File.OpenRead(target);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), fields[1], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("2.0.0 file verification failed: " + path);
        }
    }

    internal static void HandOff()
    {
        using var me = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(Path.Combine(Bridge.FullName, PortableUpdateLayout.Entry)) { UseShellExecute = false };
        start.Environment.Remove(PortableUpdateLayout.TrialVariable);
        start.ArgumentList.Add(CompleteCommand);
        start.ArgumentList.Add(me.Id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(me.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        using var child = Process.Start(start) ?? throw new IOException("Cannot start upgrade worker.");
    }

    internal static bool IsWorker(string[] args) => args.Length == 3 && args[0] == CompleteCommand;
    internal static bool NeedsRecovery => File.Exists(Upgrade200Library.Journal);

    internal static int Complete(string[] args)
    {
        string root = Root.FullName;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        try
        {
            if (IsWorker(args))
            {
                try
                {
                    using var old = Process.GetProcessById(int.Parse(args[1], CultureInfo.InvariantCulture));
                    if (old.StartTime.ToUniversalTime().Ticks == long.Parse(args[2], CultureInfo.InvariantCulture)
                        && !old.WaitForExit(90000)) throw new IOException("The previous player did not exit.");
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            using var gate = new Mutex(false, @"Local\NekoPlayer.Portable." + key);
            try { if (!gate.WaitOne(TimeSpan.FromMinutes(2))) throw new IOException("The launcher is busy."); }
            catch (AbandonedMutexException) { }
            try
            {
                if (PortableUpdateLayout.ReadSlot(root, PortableUpdateLayout.Current) != Bridge.Name) return 0;
                try
                {
                    VerifyFiles(Player, copy: false);
                    WithPlayerStopped(() =>
                    {
                        Upgrade200Library.Restore();
                        Upgrade200Library.MigrateAsync().GetAwaiter().GetResult();
                    });
                    StartTrialAndCommit(root);
                }
                catch
                {
                    if (PortableUpdateLayout.ReadSlot(root, PortableUpdateLayout.Current) == PlayerSlot) throw;
                    WithPlayerStopped(Upgrade200Library.Restore);
                    string? previous = PortableUpdateLayout.ReadSlot(root, PortableUpdateLayout.Previous);
                    if (previous is not null && PortableUpdateLayout.HasPayload(PortableUpdateLayout.VersionDirectory(root, previous)))
                    {
                        SetCurrent(root, previous);
                        StartSelected(root);
                    }
                    throw;
                }
            }
            finally { gate.ReleaseMutex(); }
            return 0;
        }
        catch (Exception ex)
        {
            File.AppendAllText(Path.Combine(root, "update-errors.log"), $"{DateTimeOffset.UtcNow:O} {ex}\r\n");
            return 1;
        }
    }

    private static void WithPlayerStopped(Action operation)
    {
        using var mutex = new Mutex(false, "WinUIMusicPlayer_SingleInstanceMutex");
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(120))) throw new IOException("Another player is using the library."); }
        catch (AbandonedMutexException) { }
        try { operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static void StartTrialAndCommit(string root)
    {
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, PortableUpdateLayout.EventName(id, "ready"));
        using var accept = new EventWaitHandle(false, EventResetMode.ManualReset, PortableUpdateLayout.EventName(id, "accept"));
        using var abort = new EventWaitHandle(false, EventResetMode.ManualReset, PortableUpdateLayout.EventName(id, "abort"));
        var start = new ProcessStartInfo(Path.Combine(Player, PortableUpdateLayout.Entry)) { UseShellExecute = false, WorkingDirectory = Player };
        start.Environment[PortableUpdateLayout.TrialVariable] = id;
        using var process = Process.Start(start) ?? throw new IOException("Cannot start the new player.");
        bool committed = false;
        try
        {
            var clock = Stopwatch.StartNew();
            while (!process.HasExited && clock.Elapsed < TimeSpan.FromMinutes(3))
            {
                if (!ready.WaitOne(100)) continue;
                if (process.HasExited) break;
                SetCurrent(root, PlayerSlot);
                committed = true;
                accept.Set();
                File.Delete(Upgrade200Library.Journal);
                return;
            }
            throw new IOException("The new player did not confirm startup.");
        }
        finally
        {
            if (!committed && !process.HasExited)
            {
                abort.Set();
                if (!process.WaitForExit(6000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
            }
        }
    }

    private static void SetCurrent(string root, string slot)
    {
        string temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(Encoding.UTF8.GetBytes(slot));
                output.Flush(true);
            }
            File.Replace(temp, Path.Combine(root, PortableUpdateLayout.Current), null);
        }
        finally { File.Delete(temp); }
    }

    private static void StartSelected(string root)
    {
        var start = new ProcessStartInfo(Path.Combine(root, PortableUpdateLayout.Entry))
            { WorkingDirectory = root, UseShellExecute = false };
        start.Environment.Remove(PortableUpdateLayout.TrialVariable);
        using var child = Process.Start(start) ?? throw new IOException("Cannot restart the player.");
    }
}
