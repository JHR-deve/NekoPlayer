using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.System;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.State;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Services;

/// <summary>GitHub Releases 自动检查、更新日志推送与便携包应用内升级服务。</summary>
public sealed class AppUpdateService : IDisposable
{
    public const string GitHubOwner = "JHR-deve";
    public const string GitHubRepo = "NekoPlayer";
    public const string GitHubRepoUrl = "https://github.com/JHR-deve/NekoPlayer";
    public const string GitHubReleasesUrl = "https://github.com/JHR-deve/NekoPlayer/releases";
    private const string LatestReleaseWebUrl = "https://github.com/JHR-deve/NekoPlayer/releases/latest";
    private const string ReleasesListApiUrl = "https://api.github.com/repos/JHR-deve/NekoPlayer/releases?per_page=20";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(6);

    private readonly AppState _state;
    private readonly NotificationService _notifications;
    private readonly ILogger<AppUpdateService> _logger;
    private readonly HttpClient _apiClient;
    private readonly HttpClient _webRedirectClient;
    private readonly HttpClient _downloadClient;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _snapshotLock = new();
    private readonly object _operationsLock = new();
    private readonly CancellationTokenSource _lifetime = new();

    private Task? _backgroundLoop;
    private CancellationTokenSource? _downloadCts;
    private EntityTagHeaderValue? _lastLatestEtag;
    private AppReleaseInfo? _lastLatestRelease;
    private bool _stopping;
    private bool _disposed;
    private AppUpdateSnapshot _snapshot;

    public string CurrentVersion { get; }
    public string CurrentVersionTag => $"v{CurrentVersion}";

    public event Action<AppUpdateSnapshot>? SnapshotChanged;

    public AppUpdateSnapshot CurrentSnapshot
    {
        get { lock (_snapshotLock) return _snapshot; }
    }

    public AppUpdateService(AppState state, NotificationService notifications, ILogger<AppUpdateService> logger)
    {
        _state = state;
        _notifications = notifications;
        _logger = logger;
        CurrentVersion = AppVersionComparer.FormatDisplayVersion(Assembly.GetExecutingAssembly().GetName().Version);

        _apiClient = CreateClient(TimeSpan.FromSeconds(15), CurrentVersion, allowAutoRedirect: true);
        _webRedirectClient = CreateClient(TimeSpan.FromSeconds(15), CurrentVersion, allowAutoRedirect: false);
        _downloadClient = CreateClient(Timeout.InfiniteTimeSpan, CurrentVersion, allowAutoRedirect: true);
        _snapshot = new AppUpdateSnapshot(
            AppUpdateStatus.Idle,
            CurrentVersion,
            null,
            null,
            string.Empty,
            false,
            0,
            0,
            0,
            false);
    }

    private static HttpClient CreateClient(TimeSpan timeout, string version, bool allowAutoRedirect)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = allowAutoRedirect,
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NekoPlayer", version));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public void StartBackgroundChecks()
    {
        lock (_operationsLock)
        {
            if (_stopping || _disposed || _backgroundLoop is not null) return;
            var token = _lifetime.Token;
            _backgroundLoop = Task.Run(() => RunBackgroundLoopAsync(token));
        }
    }

    public async Task StopAsync()
    {
        Task? loop;
        lock (_operationsLock)
        {
            if (_disposed) return;
            _stopping = true;
            loop = _backgroundLoop;
        }
        try
        {
            await _lifetime.CancelAsync();
            if (loop is not null)
                await loop;
        }
        finally
        {
            await _operationGate.WaitAsync();
            _operationGate.Release();
        }
    }

    private CancellationTokenSource? BeginOperation(CancellationToken token, bool downloading = false)
    {
        lock (_operationsLock)
        {
            if (_stopping || _disposed || token.IsCancellationRequested || !_operationGate.Wait(0)) return null;
            var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
            if (downloading) _downloadCts = operation;
            return operation;
        }
    }

    private void EndOperation(CancellationTokenSource operation, bool downloading = false)
    {
        lock (_operationsLock)
        {
            if (downloading) _downloadCts = null;
            operation.Dispose();
            _operationGate.Release();
        }
    }

    private async Task RunBackgroundLoopAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(InitialDelay, token);
            if (_state.Preferences.General.AutoCheckUpdates)
                await CheckForUpdatesAsync(manual: false, token);

            using var timer = new PeriodicTimer(CheckInterval);
            while (await timer.WaitForNextTickAsync(token))
            {
                if (_state.Preferences.General.AutoCheckUpdates)
                    await CheckForUpdatesAsync(manual: false, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "后台更新检测循环异常终止");
        }
    }

    public async Task CheckForUpdatesAsync(bool manual, CancellationToken cancellationToken = default)
    {
        var operation = BeginOperation(cancellationToken);
        if (operation is null) return;
        cancellationToken = operation.Token;
        try
        {
            var prev = CurrentSnapshot;
            if (prev.Status is AppUpdateStatus.Downloading or AppUpdateStatus.PreparingInstall) return;

            PublishSnapshot(prev with
            {
                Status = AppUpdateStatus.Checking,
                ErrorMessage = string.Empty,
            });

            var (release, noPublishedReleasesYet, errorMessage) = await FetchLatestReleaseAsync(cancellationToken);
            DateTimeOffset checkedAt = DateTimeOffset.UtcNow;

            if (noPublishedReleasesYet)
            {
                PublishSnapshot(CurrentSnapshot with
                {
                    Status = AppUpdateStatus.UpToDate,
                    LatestRelease = null,
                    LastCheckedAt = checkedAt,
                    ErrorMessage = string.Empty,
                    IsPushBannerVisible = false,
                    CanSelfUpdate = false,
                });
                return;
            }

            if (!string.IsNullOrEmpty(errorMessage))
            {
                if (manual)
                {
                    PublishSnapshot(CurrentSnapshot with
                    {
                        Status = AppUpdateStatus.Error,
                        LastCheckedAt = checkedAt,
                        ErrorMessage = errorMessage,
                    });
                }
                else
                {
                    // 后台自动检测失败时保持静默，保留先前已探测到的状态或恢复 Idle。
                    PublishSnapshot(prev with { LastCheckedAt = prev.LastCheckedAt });
                }
                return;
            }

            if (release is not null && AppVersionComparer.IsNewer(release.NormalizedVersion, CurrentVersion))
            {
                bool canSelf = CanSelfUpdate(release);
                bool skipped = string.Equals(release.NormalizedVersion, _state.Preferences.General.SkippedUpdateVersion, StringComparison.OrdinalIgnoreCase);
                bool showBanner = !manual && !skipped;
                PublishSnapshot(CurrentSnapshot with
                {
                    Status = AppUpdateStatus.UpdateAvailable,
                    LatestRelease = release,
                    LastCheckedAt = checkedAt,
                    ErrorMessage = string.Empty,
                    IsPushBannerVisible = showBanner || prev.IsPushBannerVisible && !skipped,
                    CanSelfUpdate = canSelf,
                });

                if (!manual && !skipped)
                {
                    TrySendSystemUpdateNotification(release);
                }
                return;
            }

            PublishSnapshot(CurrentSnapshot with
            {
                Status = AppUpdateStatus.UpToDate,
                LatestRelease = release,
                LastCheckedAt = checkedAt,
                ErrorMessage = string.Empty,
                IsPushBannerVisible = false,
                CanSelfUpdate = false,
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var prev = CurrentSnapshot;
            if (prev.Status == AppUpdateStatus.Checking)
                PublishSnapshot(prev with { Status = prev.LatestRelease is not null && AppVersionComparer.IsNewer(prev.LatestRelease.NormalizedVersion, CurrentVersion) ? AppUpdateStatus.UpdateAvailable : AppUpdateStatus.Idle });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "检查应用更新失败");
            if (manual)
            {
                PublishSnapshot(CurrentSnapshot with
                {
                    Status = AppUpdateStatus.Error,
                    LastCheckedAt = DateTimeOffset.UtcNow,
                    ErrorMessage = ToolUtils.GetString("UpdateErrorNetwork"),
                });
            }
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public async Task DownloadAndInstallAsync(CancellationToken externalCt = default)
    {
        var release = CurrentSnapshot.LatestRelease;
        if (release is null || !AppVersionComparer.IsNewer(release.NormalizedVersion, CurrentVersion)) return;
        var operation = BeginOperation(externalCt, downloading: true);
        if (operation is null) return;

        string? staging = null, stagedController = null;
        bool handedOff = false;
        var ct = operation.Token;
        try
        {
            string? root = PortableUpdateLayout.FindCurrentRoot(AppContext.BaseDirectory);
            if (root is null || !CanSelfUpdate(release))
            {
                await OpenReleasePageAsync(release.HtmlUrl);
                return;
            }

            string transaction = Guid.NewGuid().ToString("N");
            staging = Path.Combine(root, PortableUpdateLayout.Staging, transaction);
            Directory.CreateDirectory(staging);
            string tmpZipPath = Path.Combine(staging, "archive.zip");

            PublishSnapshot(CurrentSnapshot with
            {
                Status = AppUpdateStatus.Downloading,
                ErrorMessage = string.Empty,
                DownloadProgress = 0,
                DownloadedBytes = 0,
                TotalBytes = Math.Max(0, release.AssetSizeBytes),
            });

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var response = await _downloadClient.GetAsync(release.AssetDownloadUrl!, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? Math.Max(0, release.AssetSizeBytes);
                await using Stream net = await response.Content.ReadAsStreamAsync(ct);
                await using (var fs = new FileStream(tmpZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    byte[] buffer = new byte[65536];
                    long downloaded = 0;
                    long lastReportTick = 0;
                    int read;
                    while ((read = await net.ReadAsync(buffer, ct)) > 0)
                    {
                        downloaded += read;
                        if (downloaded > release.AssetSizeBytes)
                            throw new InvalidDataException();
                        hash.AppendData(buffer.AsSpan(0, read));
                        await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                        long now = Environment.TickCount64;
                        if (now - lastReportTick >= 100 || (total > 0 && downloaded >= total))
                        {
                            lastReportTick = now;
                            double pct = total > 0 ? Math.Clamp(downloaded * 100.0 / total, 0, 100) : 0;
                            PublishSnapshot(CurrentSnapshot with
                            {
                                Status = AppUpdateStatus.Downloading,
                                DownloadProgress = pct,
                                DownloadedBytes = downloaded,
                                TotalBytes = total,
                            });
                        }
                    }
                    if (downloaded != release.AssetSizeBytes ||
                        !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.AssetDigest![7..],
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    await fs.FlushAsync(ct);
                }
            }

            PublishSnapshot(CurrentSnapshot with
            {
                Status = AppUpdateStatus.PreparingInstall,
                DownloadProgress = 100,
                ErrorMessage = string.Empty,
            });

            string package = Path.Combine(staging, "package");
            Directory.CreateDirectory(package);
            await ExtractPackageAsync(tmpZipPath, package, ct);
            File.Delete(tmpZipPath);

            var slot = PortableUpdateLayout.ReadSlot(package, PortableUpdateLayout.Current);
            if (slot is null || !string.Equals(slot, release.VersionTag, StringComparison.Ordinal))
                throw new InvalidDataException(ToolUtils.GetString("UpdateErrorExtractFailed"));
            string candidate = PortableUpdateLayout.VersionDirectory(package, slot);
            if (!PortableUpdateLayout.HasPayload(candidate))
                throw new InvalidDataException(ToolUtils.GetString("UpdateErrorExtractFailed"));

            string schema = (await File.ReadAllTextAsync(Path.Combine(candidate, PortableUpdateLayout.Schema), ct)).Trim();
            bool usePackage = PortableUpdateLayout.SupportsHandoff(candidate, PortableUpdateTrial.Schema, schema);
            if (!usePackage && (schema != PortableUpdateTrial.Schema || File.Exists(Path.Combine(candidate, PortableUpdateLayout.Protocol))))
                throw new InvalidDataException(ToolUtils.GetString("UpdateErrorExtractFailed"));

            ct.ThrowIfCancellationRequested();
            using var current = Process.GetCurrentProcess();
            string executable = Path.Combine(root, PortableUpdateLayout.Entry);
            if (usePackage)
            {
                executable = PortableUpdateLayout.ControllerPath(root, transaction);
                File.Move(Path.Combine(package, PortableUpdateLayout.Entry), executable);
                stagedController = executable;
            }
            var launch = new ProcessStartInfo(executable)
            {
                WorkingDirectory = root,
                UseShellExecute = false,
            };
            launch.ArgumentList.Add(usePackage ? "--apply-package" : "--apply");
            launch.ArgumentList.Add(transaction);
            launch.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            launch.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Keep the player alive if the new controller cannot load or rejects this installation.
            using var ready = usePackage ? new EventWaitHandle(false, EventResetMode.ManualReset,
                PortableUpdateLayout.EventName(transaction, "controller")) : null;
            using var proceed = usePackage ? new EventWaitHandle(false, EventResetMode.ManualReset,
                PortableUpdateLayout.EventName(transaction, "proceed")) : null;
            Process started;
            lock (_operationsLock)
            {
                if (_stopping) return;
                ct.ThrowIfCancellationRequested();
                started = Process.Start(launch) ?? throw new IOException("Could not start the update launcher.");
                if (!usePackage) handedOff = _stopping = true;
            }
            using var controller = started;
            if (ready is not null)
            {
                await Task.Run(() =>
                {
                    var elapsed = Stopwatch.StartNew();
                    while (!ready.WaitOne(100))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (controller.HasExited || elapsed.Elapsed > TimeSpan.FromSeconds(30))
                            throw new IOException("The update controller did not accept this installation.");
                    }
                }, ct);
                lock (_operationsLock)
                {
                    if (_stopping) return;
                    ct.ThrowIfCancellationRequested();
                    if (controller.HasExited) throw new IOException("Update controller exited early.");
                    proceed!.Set();
                    handedOff = _stopping = true;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            PublishSnapshot(CurrentSnapshot with { Status = AppUpdateStatus.UpdateAvailable, DownloadProgress = 0, ErrorMessage = string.Empty });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "下载或应用更新包失败");
            PublishSnapshot(CurrentSnapshot with
            {
                Status = AppUpdateStatus.UpdateAvailable,
                DownloadProgress = 0,
                ErrorMessage = $"{ToolUtils.GetString("UpdateErrorDownloadFailed")} ({ex.Message})",
            });
        }
        finally
        {
            if (staging is not null && !handedOff)
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                    if (stagedController is not null) File.Delete(stagedController);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { _logger.LogDebug(ex, "清理未安装的更新包失败"); }
            }
            EndOperation(operation, downloading: true);
        }

        // Release the operation before shutdown, which drains all accepted operations.
        if (handedOff && App.MainWindow is { } window)
            await window.DispatcherQueue.EnqueueAsync(() => App.Current_Exit());
    }

    private static async Task ExtractPackageAsync(string archivePath, string target, CancellationToken token)
    {
        string prefix = Path.TrimEndingDirectorySeparator(target) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(Path.Combine(target, entry.FullName));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || path.AsSpan(prefix.Length).Contains(':'))
                throw new InvalidDataException("Update entry escapes its staging directory.");
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var source = entry.Open();
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            await source.CopyToAsync(output, 65536, token);
        }
    }

    public void CancelDownload()
    {
        CancellationTokenSource? download;
        lock (_operationsLock)
            download = _downloadCts;
        try { download?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void DismissBanner()
    {
        var snap = CurrentSnapshot;
        if (!snap.IsPushBannerVisible) return;
        PublishSnapshot(snap with { IsPushBannerVisible = false });
    }

    public void SkipLatestVersion()
    {
        var snap = CurrentSnapshot;
        if (snap.LatestRelease is { } release)
            _state.Preferences.General.SkippedUpdateVersion = release.NormalizedVersion;
        PublishSnapshot(snap with { IsPushBannerVisible = false });
    }

    public async Task OpenReleasePageAsync(string? url = null)
    {
        string target = string.IsNullOrWhiteSpace(url) ? GitHubReleasesUrl : url;
        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
            await Launcher.LaunchUriAsync(uri);
    }

    public bool CanSelfUpdate(AppReleaseInfo? release)
    {
        if (release is null || release.AssetSizeBytes <= 0 || release.AssetName is null ||
            !HasSha256Digest(release.AssetDigest) ||
            !Uri.TryCreate(release.AssetDownloadUrl, UriKind.Absolute, out Uri? uri))
            return false;

        string expectedPath = $"/{GitHubOwner}/{GitHubRepo}/releases/download/{Uri.EscapeDataString(release.VersionTag)}/{Uri.EscapeDataString(release.AssetName)}";
        return uri.Scheme == Uri.UriSchemeHttps &&
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            string.Equals(uri.AbsolutePath, expectedPath, StringComparison.Ordinal) &&
            PortableUpdateLayout.FindCurrentRoot(AppContext.BaseDirectory) is { } root &&
            IsDirectoryWritable(root);
    }

    private static bool HasSha256Digest(string? digest)
    {
        if (digest is null || digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (char character in digest.AsSpan(7))
            if (!char.IsAsciiHexDigit(character)) return false;
        return true;
    }

    private async Task<(AppReleaseInfo? Release, bool NoPublishedReleasesYet, string ErrorMessage)> FetchLatestReleaseAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ReleasesListApiUrl);
            if (_lastLatestEtag is not null && _lastLatestRelease is not null)
                req.Headers.IfNoneMatch.Add(_lastLatestEtag);

            using var resp = await _apiClient.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotModified && _lastLatestRelease is not null)
                return (_lastLatestRelease, false, string.Empty);

            if (resp.StatusCode == HttpStatusCode.OK)
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                // Older clients can stay on a bridge marked Latest. New clients discover
                // newer stable releases independently, never drafts or previews.
                var releases = JsonSerializer.Deserialize(json, AppUpdateJsonContext.Default.ListGitHubReleaseDto);
                GitHubReleaseDto? best = null;
                foreach (var item in releases ?? [])
                {
                    if (item.Draft || item.Prerelease ||
                        !AppVersionComparer.TryParse(item.TagName, out _, out var pre) || pre is not null ||
                        !item.TagName.Equals("v" + AppVersionComparer.NormalizeTag(item.TagName), StringComparison.Ordinal))
                        continue;
                    if (best is null || AppVersionComparer.IsNewer(item.TagName, best.TagName)) best = item;
                }
                if (best is not null)
                {
                    var mapped = MapRelease(best);
                    _lastLatestRelease = mapped;
                    _lastLatestEtag = resp.Headers.ETag;
                    return (mapped, false, string.Empty);
                }
                return (null, true, string.Empty);
            }

            if (resp.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                var fallback = await TryFetchLatestReleaseViaWebRedirectAsync(ct);
                if (fallback is not null) return fallback.Value;
                return (null, false, ToolUtils.GetString("UpdateErrorRateLimited"));
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
                return (null, false, ToolUtils.GetString("UpdateErrorNotFound"));

            return (null, false, string.Format(ToolUtils.GetString("UpdateErrorHttpStatus"), (int)resp.StatusCode));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "请求 GitHub Releases API 异常");
            return (null, false, ToolUtils.GetString("UpdateErrorNetwork"));
        }
    }

    /// <summary>
    /// GitHub REST API 触发 403/429 匿名限流时，改用网页版 /releases/latest 的 302 重定向探测最新版本标签（不受 60 次/小时 API 限流约束）。
    /// </summary>
    private async Task<(AppReleaseInfo? Release, bool NoPublishedReleasesYet, string ErrorMessage)?> TryFetchLatestReleaseViaWebRedirectAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await _webRedirectClient.GetAsync(LatestReleaseWebUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            int code = (int)resp.StatusCode;
            if (code is < 300 or >= 400 || resp.Headers.Location is null)
                return null;

            Uri baseUri = new(LatestReleaseWebUrl);
            Uri location = resp.Headers.Location.IsAbsoluteUri
                ? resp.Headers.Location
                : new Uri(baseUri, resp.Headers.Location);
            if (!string.Equals(location.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                return null;

            string path = location.AbsolutePath.TrimEnd('/');
            string tagPrefix = $"/{GitHubOwner}/{GitHubRepo}/releases/tag/";
            if (path.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string rawTag = Uri.UnescapeDataString(path[tagPrefix.Length..]).Trim();
                if (string.IsNullOrEmpty(rawTag)) return null;
                string normalized = AppVersionComparer.NormalizeTag(rawTag);
                var info = new AppReleaseInfo(
                    rawTag,
                    normalized,
                    $"NekoPlayer {rawTag}",
                    string.Empty,
                    location.ToString(),
                    null,
                    null,
                    null,
                    0,
                    null,
                    false);
                return (info, false, string.Empty);
            }

            string releasesPath = $"/{GitHubOwner}/{GitHubRepo}/releases";
            if (string.Equals(path, releasesPath, StringComparison.OrdinalIgnoreCase))
                return (null, true, string.Empty);

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "GitHub 网页重定向回退探测失败");
            return null;
        }
    }

    private static AppReleaseInfo MapRelease(GitHubReleaseDto dto)
    {
        string normalized = AppVersionComparer.NormalizeTag(dto.TagName);
        string tag = string.IsNullOrWhiteSpace(dto.TagName) ? $"v{normalized}" : dto.TagName.Trim();
        string expectedName = $"NekoPlayer-{tag}-win-x64.zip";
        var chosenAsset = dto.Assets.Find(asset =>
            string.Equals(asset.Name, expectedName, StringComparison.OrdinalIgnoreCase));
        string title = string.IsNullOrWhiteSpace(dto.Name) ? tag : dto.Name.Trim();
        string htmlUrl = string.IsNullOrWhiteSpace(dto.HtmlUrl) ? GitHubReleasesUrl : dto.HtmlUrl.Trim();

        return new AppReleaseInfo(
            tag,
            normalized,
            title,
            dto.Body ?? string.Empty,
            htmlUrl,
            dto.PublishedAt,
            chosenAsset?.Name,
            chosenAsset?.BrowserDownloadUrl,
            chosenAsset?.Size ?? 0,
            chosenAsset?.Digest,
            dto.Prerelease);
    }

    private void TrySendSystemUpdateNotification(AppReleaseInfo release)
    {
        try
        {
            bool windowForeground = App.MainWindow is { Visible: true };
            if (windowForeground) return;
            string title = string.Format(ToolUtils.GetString("UpdateNotificationTitle"), release.VersionTag);
            string body = string.Format(ToolUtils.GetString("UpdateNotificationBody"), release.Title);
            _notifications.SendNotification(title, body, key: $"update:{release.NormalizedVersion}");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "发送更新系统通知失败");
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".update-probe-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void PublishSnapshot(AppUpdateSnapshot snapshot)
    {
        lock (_snapshotLock) _snapshot = snapshot;
        SnapshotChanged?.Invoke(snapshot);
    }

    public void Dispose()
    {
        lock (_operationsLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        // ShutdownCoordinator calls StopAsync before disposing this service.
        _apiClient.Dispose();
        _webRedirectClient.Dispose();
        _downloadClient.Dispose();
        _lifetime.Dispose();
        _operationGate.Dispose();
    }
}
