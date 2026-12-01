using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.ViewModel;

/// <summary>来源页的单个网易云账号卡片。</summary>
public partial class NeteaseAccountItem : ObservableObject
{
    private readonly NeteaseSourceViewModel _owner;

    public NeteaseAccountItem(NeteaseAccount account, NeteaseSourceViewModel owner)
    {
        Account = account;
        _owner = owner;
    }

    public NeteaseAccount Account { get; }

    public int AccountId => Account.Id;
    public string Nickname => Account.Nickname.Length > 0 ? Account.Nickname : Account.ProfileUserId;
    public string AvatarUrl => Account.AvatarUrl;
    /// <summary>x:Bind 不做 string→Uri 转换，这里直接给出 Uri。</summary>
    public System.Uri? AvatarUri =>
        System.Uri.TryCreate(Account.AvatarUrl, System.UriKind.Absolute, out var uri) ? uri : null;
    public bool HasAvatar => AvatarUri is not null;
    public bool IsVip => Account.IsVip;
    public bool IsSignedIn => Account.CookieBlob is { Length: > 0 };

    [ObservableProperty] private bool _isPrimary;

    /// <summary>非主账号才显示「设为主账号」。</summary>
    public bool CanPromote => IsSignedIn && !IsPrimary;

    partial void OnIsPrimaryChanged(bool value) => OnPropertyChanged(nameof(CanPromote));

    public IAsyncRelayCommand PromoteCommand => _owner.PromoteCommand;
    public IAsyncRelayCommand SignOutCommand => _owner.SignOutAccountCommand;

    internal void Refresh(NeteaseAccount account, bool isPrimary)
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
