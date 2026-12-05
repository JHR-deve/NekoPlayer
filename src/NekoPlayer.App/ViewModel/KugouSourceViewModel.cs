using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

/// <summary>音乐来源页的酷狗音乐多账号卡片与歌单同步控制。</summary>
public partial class KugouSourceViewModel : ObservableObject
{
    private readonly KugouSourceService _service;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<KugouSourceViewModel> _logger;
    private DateTime _nextBackgroundAttempt;
    private static readonly TimeSpan SyncInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(30);

    [ObservableProperty] private string _nickname = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasAccounts;

    public ObservableCollection<KugouAccountItem> Accounts { get; } = [];
    public bool NoAccounts => !HasAccounts;

    partial void OnHasAccountsChanged(bool value) => OnPropertyChanged(nameof(NoAccounts));

    public KugouSourceViewModel(
        KugouSourceService service,
        ApplicationTasks tasks,
        ILogger<KugouSourceViewModel> logger)
    {
        _service = service;
        _tasks = tasks;
        _logger = logger;
    }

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
            _logger.LogWarning(ex, "读取酷狗账号状态失败");
            StatusText = ToolUtils.GetString("KugouLoadFailed");
        }
    }

    private void ApplyAccountState()
    {
        var account = _service.Account;
        IsLoggedIn = _service.IsLoggedIn;
        Nickname = account?.Nickname ?? "";
        StatusText = IsLoggedIn
            ? ToolUtils.GetString("KugouSignedIn")
            : ToolUtils.GetString("KugouSignedOut");
        RefreshAccounts();
    }

    private void RefreshAccounts()
    {
        var live = _service.Accounts;
        int primary = _service.PrimaryAccountId;
        for (int i = Accounts.Count - 1; i >= 0; i--)
            if (!live.Any(a => a.Id == Accounts[i].AccountId)) Accounts.RemoveAt(i);
        foreach (var account in live)
        {
            var existing = Accounts.FirstOrDefault(item => item.AccountId == account.Id);
            if (existing is null)
                Accounts.Add(new KugouAccountItem(account, this) { IsPrimary = account.Id == primary });
            else
                existing.Refresh(account, account.Id == primary);
        }
        HasAccounts = Accounts.Count > 0;
    }

    [RelayCommand]
    private async Task PromoteAsync(KugouAccountItem? item)
    {
        if (item is null || IsBusy) return;
        IsBusy = true;
        try
        {
            await _service.SetPrimaryAsync(item.AccountId);
            ApplyAccountState();
            StatusText = string.Format(ToolUtils.GetString("KugouPrimarySwitched"), item.Nickname);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "切换酷狗主账号失败");
            StatusText = ToolUtils.GetString("KugouLoadFailed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SignOutAccountAsync(KugouAccountItem? item)
    {
        if (item is null || IsBusy) return;
        IsBusy = true;
        try
        {
            await _service.LogoutAsync(item.AccountId);
            ApplyAccountState();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "退出酷狗账号失败");
            StatusText = ToolUtils.GetString("KugouLoadFailed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        await _service.RefreshOnLoadAsync();
        var signedIn = _service.Accounts.Where(a => a.IsLoggedIn).ToList();
        if (signedIn.Count == 0) return;
        IsBusy = true;
        try
        {
            bool anyValid = false;
            foreach (var acc in signedIn)
            {
                if (await _service.RefreshProfileAsync(acc.Id))
                    anyValid = true;
            }
            ApplyAccountState();
            StatusText = anyValid
                ? ToolUtils.GetString("KugouProfileRefreshed")
                : ToolUtils.GetString("KugouSessionExpired");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "刷新酷狗账号信息失败");
            StatusText = ToolUtils.GetString("KugouLoadFailed");
        }
        finally { IsBusy = false; }
    }

    public Task TryAutoSyncAsync() => SyncAsync(automatic: true);

    [RelayCommand]
    private Task ImportAsync() => SyncAsync(automatic: false);

    private async Task SyncAsync(bool automatic)
    {
        if (IsBusy || (automatic && DateTime.UtcNow < _nextBackgroundAttempt)) return;
        await _service.RefreshOnLoadAsync();
        var signedIn = _service.Accounts.Where(a => a.IsLoggedIn).ToList();
        if (signedIn.Count == 0) return;

        IsBusy = true;
        try
        {
            await _tasks.RunAsync(async token =>
            {
                if (automatic)
                {
                    long lastTicks = await _service.GetLastSyncTicksAsync(_service.PrimaryAccountId);
                    if (lastTicks > 0 && DateTime.UtcNow - new DateTime(lastTicks, DateTimeKind.Utc) < SyncInterval)
                        return;
                }
                _nextBackgroundAttempt = DateTime.UtcNow + RetryInterval;
                int totalAdded = 0;
                int failedAccounts = 0;
                Exception? lastError = null;
                foreach (var acc in signedIn)
                {
                    token.ThrowIfCancellationRequested();
                    StatusText = string.Format(ToolUtils.GetString("KugouSyncing"), acc.Nickname);
                    try
                    {
                        totalAdded += await _service.SyncPlaylistsAsync(acc.Id, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        failedAccounts++;
                        lastError = ex;
                        _logger.LogWarning(ex, "酷狗账号歌单同步失败：{Nickname}", acc.Nickname);
                    }
                }
                if (failedAccounts > 0 && lastError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(lastError).Throw();
                StatusText = string.Format(ToolUtils.GetString("KugouImportDone"), totalAdded);
            });
        }
        catch (OperationCanceledException) { }
        catch (KugouApiException ex)
        {
            StatusText = ex.Kind == KugouErrorKind.NotLoggedIn
                ? ToolUtils.GetString("KugouSessionExpired")
                : ToolUtils.GetString("KugouLoadFailed");
            _logger.LogWarning("酷狗歌单同步失败: {Kind} {Code}", ex.Kind, ex.Code);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "酷狗歌单同步失败");
            StatusText = ToolUtils.GetString("KugouLoadFailed");
        }
        finally { IsBusy = false; }
    }

    public void OnSignedIn()
    {
        ApplyAccountState();
        _nextBackgroundAttempt = default;
        _ = SyncAsync(automatic: false);
    }
}
