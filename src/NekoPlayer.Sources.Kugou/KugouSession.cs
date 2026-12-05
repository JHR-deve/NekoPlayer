using NekoPlayer.Sources.Kugou.Crypto;

namespace NekoPlayer.Sources.Kugou;

/// <summary>
/// 单个酷狗账号的运行时会话状态（不含持久化；加密落盘由宿主负责）。
/// </summary>
public sealed class KugouSession
{
    private readonly object _gate = new();
    private string _guid;
    private string _mid;
    private string _dfid = "-";
    private string _userId = "0";
    private string _token = string.Empty;
    private string? _nickname;
    private string? _avatarUrl;
    private int _vipType;
    private bool _isVip;

    public KugouSession(string? guid = null, string? mid = null, string? dfid = null)
    {
        _guid = string.IsNullOrWhiteSpace(guid) ? KugouCrypto.GenerateGuid() : guid.Trim();
        _mid = string.IsNullOrWhiteSpace(mid) ? KugouCrypto.ComputeMidFromGuid(_guid) : mid.Trim();
        _dfid = string.IsNullOrWhiteSpace(dfid) ? "-" : dfid.Trim();
    }

    public string Guid
    {
        get { lock (_gate) return _guid; }
        set { lock (_gate) _guid = value; }
    }

    public string Mid
    {
        get { lock (_gate) return _mid; }
        set { lock (_gate) _mid = value; }
    }

    public string Dfid
    {
        get { lock (_gate) return _dfid; }
        set { lock (_gate) _dfid = string.IsNullOrWhiteSpace(value) ? "-" : value.Trim(); }
    }

    public string UserId
    {
        get { lock (_gate) return _userId; }
        set { lock (_gate) _userId = string.IsNullOrWhiteSpace(value) ? "0" : value.Trim(); }
    }

    public string Token
    {
        get { lock (_gate) return _token; }
        set { lock (_gate) _token = value ?? string.Empty; }
    }

    public string? Nickname
    {
        get { lock (_gate) return _nickname; }
        set { lock (_gate) _nickname = value; }
    }

    public string? AvatarUrl
    {
        get { lock (_gate) return _avatarUrl; }
        set { lock (_gate) _avatarUrl = value; }
    }

    public int VipType
    {
        get { lock (_gate) return _vipType; }
        set { lock (_gate) _vipType = value; }
    }

    public bool IsVip
    {
        get { lock (_gate) return _isVip; }
        set { lock (_gate) _isVip = value; }
    }

    public bool HasDfid
    {
        get { lock (_gate) return !string.IsNullOrWhiteSpace(_dfid) && _dfid != "-"; }
    }

    public bool IsLoggedIn
    {
        get
        {
            lock (_gate)
                return !string.IsNullOrWhiteSpace(_token)
                    && !string.IsNullOrWhiteSpace(_userId)
                    && _userId != "0";
        }
    }

    public void ApplyLogin(string userId, string token, string? nickname, string? avatarUrl)
    {
        lock (_gate)
        {
            _userId = string.IsNullOrWhiteSpace(userId) ? "0" : userId.Trim();
            _token = token ?? string.Empty;
            _nickname = nickname;
            _avatarUrl = avatarUrl;
        }
    }

    public void ClearLogin()
    {
        lock (_gate)
        {
            _userId = "0";
            _token = string.Empty;
            _nickname = null;
            _avatarUrl = null;
            _vipType = 0;
            _isVip = false;
        }
    }

    public KugouSessionSnapshot Snapshot()
    {
        lock (_gate)
            return new KugouSessionSnapshot(_guid, _mid, _dfid, _userId, _token, _nickname, _avatarUrl, _vipType, _isVip);
    }

    public void Import(KugouSessionSnapshot snapshot)
    {
        lock (_gate)
        {
            _guid = string.IsNullOrWhiteSpace(snapshot.Guid) ? KugouCrypto.GenerateGuid() : snapshot.Guid;
            _mid = string.IsNullOrWhiteSpace(snapshot.Mid) ? KugouCrypto.ComputeMidFromGuid(_guid) : snapshot.Mid;
            _dfid = string.IsNullOrWhiteSpace(snapshot.Dfid) ? "-" : snapshot.Dfid;
            _userId = string.IsNullOrWhiteSpace(snapshot.UserId) ? "0" : snapshot.UserId;
            _token = snapshot.Token ?? string.Empty;
            _nickname = snapshot.Nickname;
            _avatarUrl = snapshot.AvatarUrl;
            _vipType = snapshot.VipType;
            _isVip = snapshot.IsVip;
        }
    }
}

public sealed record KugouSessionSnapshot(
    string Guid,
    string Mid,
    string Dfid,
    string UserId,
    string Token,
    string? Nickname,
    string? AvatarUrl,
    int VipType,
    bool IsVip);
