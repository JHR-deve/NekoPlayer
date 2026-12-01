using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;

namespace WinUIMusicPlayer.Helper;

internal static class PortableUpdateTrial
{
    private static readonly string? Id = Environment.GetEnvironmentVariable(PortableUpdateLayout.TrialVariable);

    private static volatile bool _committed;

    internal static bool IsActive => !_committed && Guid.TryParseExact(Id, "N", out _);
    internal static string Schema => $"{LibraryDatabaseMigration.CurrentVersion}:{SongVersionSchemaRecord.CurrentVersion}";

    internal static void Validate()
    {
        if (!IsActive) return;
        using var controller = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(Id!, "accept"));
        if (File.ReadAllText(Path.Combine(AppContext.BaseDirectory, PortableUpdateLayout.Schema)).Trim() != Schema)
            throw new InvalidDataException("The update's declared library schema does not match its compiled schema.");
    }

    internal static Task WaitForCommitAsync(CancellationToken token) => Task.Run(() =>
    {
        using var ready = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(Id!, "ready"));
        using var accept = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(Id!, "accept"));
        using var abort = EventWaitHandle.OpenExisting(PortableUpdateLayout.EventName(Id!, "abort"));
        ready.Set();
        int decision = WaitHandle.WaitAny([accept, abort, token.WaitHandle], TimeSpan.FromSeconds(30));
        // The launcher may exit after replacing the pointer and before signaling the child.
        if (decision != 0 && (decision != WaitHandle.WaitTimeout ||
            PortableUpdateLayout.FindCurrentRoot(AppContext.BaseDirectory) is null))
            throw new IOException("The update was cancelled before switching versions.");
        _committed = true;
    }, token);
}
