using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

/// <summary>音乐来源页的网易云卡片。单账号模型：一个账号对应一个来源。</summary>
public partial class NeteaseSourceViewModel : ObservableObject
{
    private readonly NeteaseSourceService _service;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<NeteaseSourceViewModel> _logger;
    private DateTime _nextBackgroundAttempt;
    private static readonly TimeSpan SyncInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(30);

    [ObservableProperty] private string _nickname = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _avatarUrl = "";

    public ObservableCollection<NeteasePlaylist> Playlists { get; } = [];

    /// <summary>未登录态，供按钮可见性绑定使用（避免在 XAML 里做取反）。</summary>
    public bool IsSignedOut => !IsLoggedIn;

    partial void OnIsLoggedInChanged(bool value) => OnPropertyChanged(nameof(IsSignedOut));

    public NeteaseSourceViewModel(NeteaseSourceService service, ApplicationTasks tasks, ILogger<NeteaseSourceViewModel> logger)
    {
        _service = service;
        _tasks = tasks;
        _logger = logger;
    }

    /// <summary>打开来源页时先读取本地账号状态，再按同步间隔刷新。</summary>
    public async Task LoadAsync()
    {
        try
        {
            await _service.RefreshOnLoadAsync();
            if (IsBusy) return;
            ApplyAccountState();
            await TryAutoSyncAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取网易云账号状态失败");
            StatusText = ToolUtils.GetString("NeteaseLoadFailed");
        }
    }

    private void ApplyAccountState()
    {
        var account = _service.Account;
        IsLoggedIn = _service.IsLoggedIn;
        Nickname = account?.Nickname ?? "";
        AvatarUrl = account?.AvatarUrl ?? "";
        StatusText = IsLoggedIn
            ? ToolUtils.GetString("NeteaseSignedIn")
            : ToolUtils.GetString("NeteaseSignedOut");
        RefreshAccounts();
    }

    /// <summary>全部已登录账号卡片。主账号带标记，VIP 账号带角标。</summary>
    public ObservableCollection<NeteaseAccountItem> Accounts { get; } = [];

    private void RefreshAccounts()
    {
        var live = _service.Accounts;
        int primary = _service.PrimaryAccountId;
        for (int i = Accounts.Count - 1; i >= 0; i--)
            if (!live.Any(a => a.Id == Accounts[i].AccountId)) Accounts.RemoveAt(i);
        foreach (var account in live)
        {
            var existing = Accounts.FirstOrDefault(item => item.AccountId == account.Id);
            if (existing is null) Accounts.Add(new NeteaseAccountItem(account, this) { IsPrimary = account.Id == primary });
            else existing.Refresh(account, account.Id == primary);
        }
        HasAccounts = Accounts.Count > 0;
    }

    [ObservableProperty] private bool _hasAccounts;

    /// <summary>无账号态，供空提示可见性绑定。</summary>
    public bool NoAccounts => !HasAccounts;

    partial void OnHasAccountsChanged(bool value) => OnPropertyChanged(nameof(NoAccounts));

    /// <summary>把指定账号设为主账号：取址与云端写操作随之切换。</summary>
    [RelayCommand]
    private async Task PromoteAsync(NeteaseAccountItem? item)
    {
        if (item is null || IsBusy) return;
        IsBusy = true;
        try
        {
            await _service.SetPrimaryAsync(item.AccountId);
            ApplyAccountState();
            StatusText = string.Format(ToolUtils.GetString("NeteasePrimarySwitched"), item.Nickname);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "切换网易云主账号失败");
            StatusText = ToolUtils.GetString("NeteaseLoadFailed");
        }
        finally { IsBusy = false; }
    }

    /// <summary>退出指定账号。只清凭证并停用其来源，曲目保留。</summary>
    [RelayCommand]
    private async Task SignOutAccountAsync(NeteaseAccountItem? item)
    {
        if (item is null || IsBusy) return;
        IsBusy = true;
        try
        {
            await _service.SignOutAsync(item.AccountId);
            ApplyAccountState();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "退出网易云账号失败");
            StatusText = ToolUtils.GetString("NeteaseLoadFailed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            bool valid = await _service.RefreshProfileAsync();
            if (!valid)
            {
                StatusText = ToolUtils.GetString("NeteaseSessionExpired");
                IsLoggedIn = false;
                return;
            }
            var playlists = await _service.GetMyPlaylistsAsync();
            Playlists.Clear();
            foreach (var item in playlists) Playlists.Add(item);
            ApplyAccountState();
            StatusText = string.Format(ToolUtils.GetString("NeteasePlaylistCount"), Playlists.Count);
        }
        catch (NeteaseApiException ex)
        {
            StatusText = ex.Kind switch
            {
                NeteaseErrorKind.NotLoggedIn => ToolUtils.GetString("NeteaseSessionExpired"),
                NeteaseErrorKind.RiskControl => ToolUtils.GetString("NeteaseRiskControl"),
                NeteaseErrorKind.RateLimited => ToolUtils.GetString("NeteaseRateLimited"),
                _ => ToolUtils.GetString("NeteaseLoadFailed"),
            };
            _logger.LogWarning("网易云刷新失败: {Kind} {Code}", ex.Kind, ex.Code);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "网易云刷新失败");
            StatusText = ToolUtils.GetString("NeteaseLoadFailed");
        }
        finally { IsBusy = false; }
    }

    public Task TryAutoSyncAsync() => SyncAsync(automatic: true);

    [RelayCommand]
    private Task ImportAsync() => SyncAsync(automatic: false);

    private async Task SyncAsync(bool automatic)
    {
        if (IsBusy || (automatic && DateTime.UtcNow < _nextBackgroundAttempt)) return;
        IsBusy = true;
        try
        {
            await _tasks.RunAsync(async token =>
            {
                if (automatic && !await _service.IsSyncDueAsync(SyncInterval, token)) return;
                _nextBackgroundAttempt = DateTime.UtcNow + RetryInterval;
                // 每次同步都重新获取歌单，改名、增删和排序才能反映到本地。
                var playlists = await _service.GetMyPlaylistsAsync(token);
                Playlists.Clear();
                foreach (var item in playlists) Playlists.Add(item);
                var dispatcher = App.MainWindow.DispatcherQueue;
                StatusText = string.Format(ToolUtils.GetString("NeteaseImporting"), 0, playlists.Count);
                int added = await _service.SyncPlaylistsAsync(playlists, (done, total) =>
                {
                    // 合并进度更新，跳过已有歌单时不会给 UI 排队几百次。
                    if (done != total && done % 10 != 0) return;
                    dispatcher.TryEnqueue(() =>
                    {
                        if (IsBusy && !token.IsCancellationRequested)
                            StatusText = string.Format(ToolUtils.GetString("NeteaseImporting"), done, total);
                    });
                }, token);
                StatusText = string.Format(ToolUtils.GetString("NeteaseImportDone"), added);
            });
        }
        catch (OperationCanceledException) { }
        catch (NeteaseApiException ex)
        {
            StatusText = ex.Kind == NeteaseErrorKind.RiskControl
                ? ToolUtils.GetString("NeteaseRiskControl")
                : ToolUtils.GetString("NeteaseLoadFailed");
            _logger.LogWarning("网易云歌单导入失败: {Kind} {Code}", ex.Kind, ex.Code);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "网易云歌单导入失败");
            StatusText = ToolUtils.GetString("NeteaseLoadFailed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await _service.SignOutAsync();
            Playlists.Clear();
            ApplyAccountState();
        }
        finally { IsBusy = false; }
    }

    /// <summary>登录对话框成功后回调，刷新展示。</summary>
    public void OnSignedIn()
    {
        ApplyAccountState();
        _nextBackgroundAttempt = default;
        _ = TryAutoSyncAsync();
    }
}
