using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.ViewModel;

/// <summary>来源页的单个酷狗账号卡片。</summary>
public partial class KugouAccountItem : ObservableObject
{
    private readonly KugouSourceViewModel _owner;

    public KugouAccountItem(KugouAccount account, KugouSourceViewModel owner)
    {
        Account = account;
        _owner = owner;
    }

    public KugouAccount Account { get; }

    public int AccountId => Account.Id;
    public string Nickname => Account.Nickname.Length > 0 ? Account.Nickname : Account.ProfileUserId;
    public string AvatarUrl => Account.AvatarUrl;
    public Uri? AvatarUri =>
        Uri.TryCreate(Account.AvatarUrl, UriKind.Absolute, out var uri) ? uri : null;
    public bool HasAvatar => AvatarUri is not null;
    public bool IsVip => Account.IsVip;
    public bool IsSignedIn => Account.SessionBlob is { Length: > 0 };

    [ObservableProperty] private bool _isPrimary;

    public bool CanPromote => IsSignedIn && !IsPrimary;

    partial void OnIsPrimaryChanged(bool value) => OnPropertyChanged(nameof(CanPromote));

    public IAsyncRelayCommand PromoteCommand => _owner.PromoteCommand;
    public IAsyncRelayCommand SignOutCommand => _owner.SignOutAccountCommand;

    internal void Refresh(KugouAccount account, bool isPrimary)
    {
        IsPrimary = isPrimary;
        OnPropertyChanged(nameof(Nickname));
        OnPropertyChanged(nameof(AvatarUrl));
        OnPropertyChanged(nameof(AvatarUri));
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(IsVip));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(CanPromote));
    }
}
