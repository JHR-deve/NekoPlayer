using System.Diagnostics;
using System.IO;

namespace NekoPlayer.Installer;

internal static class ProcessControlHelper
{
    private static readonly string[] TargetProcessNames = ["NekoPlayer", "AudioPlayer", "AudioAnalysisWorker"];

    public static bool HasRunningAppInstances(string? installDir = null)
    {
        var list = FindRunningInstances(installDir);
        bool any = list.Count > 0;
        foreach (var p in list) p.Dispose();
        return any;
    }

    public static async Task CloseRunningAppAsync(string? installDir, CancellationToken cancellationToken)
    {
        var processes = FindRunningInstances(installDir);
        if (processes.Count == 0) return;

        try
        {
            foreach (var p in processes)
            {
                try
                {
                    if (!p.HasExited && string.Equals(p.ProcessName, "NekoPlayer", StringComparison.OrdinalIgnoreCase))
                        p.CloseMainWindow();
                }
                catch
                {
                }
            }

            long deadline = Environment.TickCount64 + 3500;
            while (Environment.TickCount64 < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (processes.All(static p => IsExitedSafe(p)))
                    break;
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }

            foreach (var p in processes)
            {
                try
                {
                    if (!p.HasExited)
                        p.Kill(entireProcessTree: true);
                }
                catch
                {
                }
            }

            foreach (var p in processes)
            {
                try
                {
                    if (!p.HasExited)
                        p.WaitForExit(3000);
                }
                catch
                {
                }
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private static List<Process> FindRunningInstances(string? installDir)
    {
        int selfPid = Environment.ProcessId;
        string? normalizedDir = NormalizeDir(installDir);
        var result = new List<Process>();

        foreach (string name in TargetProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                if (p.Id == selfPid)
                {
                    p.Dispose();
                    continue;
                }

                if (normalizedDir is not null)
                {
                    string? exePath = TryGetMainModulePath(p);
                    if (exePath is not null && !exePath.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Dispose();
                        continue;
                    }
                }

                result.Add(p);
            }
        }
        return result;
    }

    private static string? TryGetMainModulePath(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch { return null; }
    }

    private static bool IsExitedSafe(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    private static string? NormalizeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar; }
        catch { return null; }
    }
}
