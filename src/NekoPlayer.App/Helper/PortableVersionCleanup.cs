using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace WinUIMusicPlayer.Helper;

internal static class PortableVersionCleanup
{
    private const string RetiredPrefix = ".retired-";

    internal static void Run(string appDirectory, ILogger logger, CancellationToken token)
    {
        var running = new DirectoryInfo(appDirectory);
        if (running.Parent is not { Name: PortableUpdateLayout.Versions, Parent: { } root }) return;

        using var gate = new Mutex(false, PortableUpdateLayout.InstallationMutexName(root.FullName));
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(5))) return;
        }
        catch (AbandonedMutexException)
        {
            // The previous launcher exited mid-operation. Recheck both pointers before pruning.
        }

        try
        {
            string? current = PortableUpdateLayout.ReadSlot(root.FullName, PortableUpdateLayout.Current);
            string? previous = PortableUpdateLayout.ReadSlot(root.FullName, PortableUpdateLayout.Previous);
            if (!string.Equals(current, running.Name, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(root.FullName, PortableUpdateLayout.Entry)) ||
                previous is null || string.Equals(current, previous, StringComparison.OrdinalIgnoreCase)) return;

            var versions = new DirectoryInfo(Path.Combine(root.FullName, PortableUpdateLayout.Versions));
            var rollback = new DirectoryInfo(Path.Combine(versions.FullName, previous));
            if (IsLink(root) || IsLink(versions) || IsLink(running) || IsLink(rollback) ||
                !PortableUpdateLayout.HasPayload(running.FullName) || !PortableUpdateLayout.HasPayload(rollback.FullName)) return;

            // A controller still running on Windows is locked until the next launch.
            var staging = new DirectoryInfo(Path.Combine(root.FullName, PortableUpdateLayout.Staging));
            if (staging.Exists && !IsLink(staging))
            {
                foreach (var file in staging.EnumerateFiles("controller-*.exe"))
                {
                    if (file.Name.Length != 47 || !Guid.TryParseExact(file.Name.AsSpan(11, 32), "N", out _)) continue;
                    try { file.Delete(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { logger.LogDebug(ex, "更新器仍在使用，下次启动清理"); }
                }
            }

            foreach (var slot in versions.EnumerateDirectories())
            {
                token.ThrowIfCancellationRequested();
                if (string.Equals(slot.Name, current, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(slot.Name, previous, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    DeleteRetiredVersion(versions, slot);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogDebug(ex, "暂时无法清理旧程序版本 {Slot}，下次启动重试", slot.Name);
                }
            }
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static void DeleteRetiredVersion(DirectoryInfo versions, DirectoryInfo slot)
    {
        bool retired = slot.Name.StartsWith(RetiredPrefix, StringComparison.Ordinal);
        string versionName = retired ? slot.Name[RetiredPrefix.Length..] : slot.Name;
        if (!IsPublishedSlot(versionName) || ContainsLinkedDirectory(slot)) return;

        string path = slot.FullName;
        if (!retired)
        {
            if (!PortableUpdateLayout.HasPayload(path)) return;
            // An interrupted deletion is retried only under a retirement name owned by the updater.
            string retiredPath = Path.Combine(versions.FullName, RetiredPrefix + versionName);
            Directory.Move(path, retiredPath);
            path = retiredPath;
        }
        Directory.Delete(path, recursive: true);
    }

    private static bool IsPublishedSlot(string slot)
    {
        if (!slot.StartsWith('v')) return false;
        // The v1.0.2 -> v2.0.0 bridge installed the real payload as v2.0.0-<id>-player.
        if (slot.Length == 46 && slot.StartsWith("v2.0.0-", StringComparison.Ordinal) && slot.EndsWith("-player", StringComparison.Ordinal))
            return Guid.TryParseExact(slot.AsSpan(7, 32), "N", out _);
        int separator = slot.IndexOf('-');
        ReadOnlySpan<char> version = separator < 0 ? slot.AsSpan(1) : slot.AsSpan(1, separator - 1);
        return Version.TryParse(version, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
            (separator < 0 || Guid.TryParseExact(slot.AsSpan(separator + 1), "N", out _));
    }

    private static bool IsLink(DirectoryInfo directory) =>
        (directory.Attributes & FileAttributes.ReparsePoint) != 0;

    private static bool ContainsLinkedDirectory(DirectoryInfo directory)
    {
        if (IsLink(directory)) return true;
        foreach (var child in directory.EnumerateDirectories())
            if (ContainsLinkedDirectory(child)) return true;
        return false;
    }
}
