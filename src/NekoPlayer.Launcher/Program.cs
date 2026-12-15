using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using WinUIMusicPlayer.Helper;

internal static class Program
{
    private static int Main(string[] args)
    {
        string root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        bool packaged = args is ["--apply-package", ..];
        try
        {
            if (packaged)
            {
                if (args is not [_, var tx, _, _] || !Guid.TryParseExact(tx, "N", out _) ||
                    new DirectoryInfo(root) is not { Name: PortableUpdateLayout.Staging, Parent: { } installation } ||
                    !string.Equals(Environment.ProcessPath, PortableUpdateLayout.ControllerPath(installation.FullName, tx),
                        StringComparison.OrdinalIgnoreCase)) return 1;
                root = installation.FullName;
            }
            using var gate = new Mutex(false, PortableUpdateLayout.InstallationMutexName(root));
            try
            {
                if (!gate.WaitOne(TimeSpan.FromMinutes(4))) return 1;
            }
            catch (AbandonedMutexException) { }
            try
            {
                if (args is ["--apply" or "--apply-package", var transaction, var pid, var started] &&
                    Guid.TryParseExact(transaction, "N", out _) &&
                    int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out int processId) &&
                    long.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out long startTicks))
                {
                    if (packaged) ConfirmHandoff(root, transaction, processId, startTicks);
                    Apply(root, transaction, processId, startTicks);
                    return 0;
                }

                if (packaged) return 1;
                using var process = StartActive(root, args);
                return 0;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            if (packaged) LogFailure(root, ex);
            else MessageBox(IntPtr.Zero, ex.Message, "NekoPlayer", 0x10);
            return 1;
        }
    }

    private static void ConfirmHandoff(string root, string id, int pid, long startTicks)
    {
        string slot = PortableUpdateLayout.ReadSlot(root, PortableUpdateLayout.Current)
            ?? throw new InvalidDataException("No active version.");
        string active = PortableUpdateLayout.VersionDirectory(root, slot);
        using var parent = FindPrevious(pid, startTicks, active) ?? throw new IOException("Unexpected update parent.");
        string package = Path.Combine(root, PortableUpdateLayout.Staging, id, "package");
        string target = PortableUpdateLayout.ReadSlot(package, PortableUpdateLayout.Current)
            ?? throw new InvalidDataException("Missing update version.");
        string candidate = PortableUpdateLayout.VersionDirectory(package, target);
        string sourceSchema = File.ReadAllText(Path.Combine(active, PortableUpdateLayout.Schema)).Trim();
        string targetSchema = File.ReadAllText(Path.Combine(candidate, PortableUpdateLayout.Schema)).Trim();
        // This controller only ships the same-schema path. A later controller can implement
        // a tested migration for its own target without replacing an older root launcher.
        if (sourceSchema != targetSchema || !PortableUpdateLayout.HasPayload(candidate) ||
            !PortableUpdateLayout.SupportsHandoff(candidate, sourceSchema, targetSchema))
            throw new InvalidDataException("Incompatible update package.");

        using var ready = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(id, "controller"));
        using var proceed = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(id, "proceed"));
        ready.Set();
        if (!proceed.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("Update handoff cancelled.");
    }

    private static void Apply(string root, string id, int pid, long startTicks)
    {
        string? oldSlot = PortableUpdateLayout.ReadSlot(root, PortableUpdateLayout.Current);
        if (oldSlot is null) throw new InvalidDataException("The current installation is missing.");
        string oldPath = PortableUpdateLayout.VersionDirectory(root, oldSlot);
        // The old instance may already have quit. A reused PID belongs to another process.
        using (Process? previous = FindPrevious(pid, startTicks, oldPath))
        {
            if (previous is not null && !previous.WaitForExit(60_000)) return;
        }

        string staging = Path.Combine(root, PortableUpdateLayout.Staging, id);
        string? newPath = null;
        bool committed = false;
        try
        {
            string package = Path.Combine(staging, "package");
            string packageSlot = PortableUpdateLayout.ReadSlot(package, PortableUpdateLayout.Current)
                ?? throw new InvalidDataException("The downloaded package has no version.");
            string candidate = PortableUpdateLayout.VersionDirectory(package, packageSlot);
            if (packageSlot.Length > 60 || !PortableUpdateLayout.HasPayload(candidate) ||
                File.ReadAllText(Path.Combine(oldPath, PortableUpdateLayout.Schema)).Trim() !=
                File.ReadAllText(Path.Combine(candidate, PortableUpdateLayout.Schema)).Trim())
                throw new InvalidDataException("The update requires a manual installation.");

            string newSlot = packageSlot + "-" + id;
            string destination = PortableUpdateLayout.VersionDirectory(root, newSlot);
            Directory.Move(candidate, destination);
            newPath = destination;

            using var ready = CreateSignal(id, "ready");
            using var accept = CreateSignal(id, "accept");
            using var abort = CreateSignal(id, "abort");
            using var process = StartVersion(newPath, [], id);
            try
            {
                var clock = Stopwatch.StartNew();
                while (!process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(100))
                {
                    if (!ready.WaitOne(100)) continue;
                    if (process.HasExited) break;
                    SetCurrent(root, newSlot, id);
                    committed = true;
                    accept.Set();
                    return;
                }
                throw new IOException("The new version did not finish starting.");
            }
            finally
            {
                if (!committed && !process.HasExited)
                {
                    abort.Set();
                    if (!process.WaitForExit(6_000))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(6_000);
                    }
                }
            }
        }
        catch (Exception ex) when (!committed)
        {
            LogFailure(root, ex);
            using var old = StartVersion(oldPath, []);
        }
        finally
        {
            TryDeleteDirectory(staging);
            if (!committed && newPath is not null)
                TryDeleteDirectory(newPath);
        }
    }

    private static void LogFailure(string root, Exception ex)
    {
        try { File.AppendAllText(Path.Combine(root, "update-errors.log"), $"{DateTimeOffset.UtcNow:O} {ex}\r\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Process? FindPrevious(int pid, long startTicks, string oldPath)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
        try
        {
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == startTicks &&
                string.Equals(process.MainModule?.FileName, Path.Combine(oldPath, PortableUpdateLayout.Entry),
                    StringComparison.OrdinalIgnoreCase))
                return process;
        }
        catch (InvalidOperationException) when (process.HasExited) { }
        process.Dispose();
        return null;
    }

    private static EventWaitHandle CreateSignal(string id, string signal) =>
        new(false, EventResetMode.ManualReset, PortableUpdateLayout.EventName(id, signal));

    private static void SetCurrent(string root, string slot, string id)
    {
        string staged = Path.Combine(root, "current-" + id + ".tmp");
        try
        {
            using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(slot + "\r\n"));
                file.Flush(flushToDisk: true);
            }
            File.Replace(staged, Path.Combine(root, PortableUpdateLayout.Current),
                Path.Combine(root, PortableUpdateLayout.Previous), ignoreMetadataErrors: false);
        }
        finally
        {
            try { File.Delete(staged); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static Process StartActive(string root, string[] args)
    {
        foreach (string pointer in new[] { PortableUpdateLayout.Current, PortableUpdateLayout.Previous })
        {
            string? slot = PortableUpdateLayout.ReadSlot(root, pointer);
            if (slot is null) continue;
            string directory = PortableUpdateLayout.VersionDirectory(root, slot);
            if (PortableUpdateLayout.HasPayload(directory)) return StartVersion(directory, args);
        }
        throw new FileNotFoundException("No complete NekoPlayer installation was found.");
    }

    private static Process StartVersion(string directory, string[] args, string? trial = null)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, PortableUpdateLayout.Entry))
        {
            UseShellExecute = false,
            WorkingDirectory = directory,
        };
        start.Environment.Remove(PortableUpdateLayout.TrialVariable);
        if (trial is not null) start.Environment[PortableUpdateLayout.TrialVariable] = trial;
        foreach (string arg in args)
        {
            string argument = !Path.IsPathFullyQualified(arg) && File.Exists(arg) ? Path.GetFullPath(arg) : arg;
            start.ArgumentList.Add(argument);
        }
        return Process.Start(start) ?? throw new IOException("NekoPlayer could not be started.");
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
