using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using NekoPlayer.Sources.Netease.Auth;
using QRCoder;

Console.OutputEncoding = Encoding.UTF8;

// 联调专用：会话明文存本机，仅用于避免反复扫码。主程序必须走 DPAPI 加密落盘。
string sessionPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoPlayer-dev", "netease-session.json");

if (args.Length == 0)
{
    Console.WriteLine("用法: NeteaseSmoke <search|url|login|me|playlists|roaming> [参数]");
    Console.WriteLine("  login  扫码登录并保存会话（之后其余命令自动复用）");
    return 1;
}

var session = new NeteaseSession();
LoadSession(session, sessionPath);
using var client = new NeteaseClient(session);

try
{
    switch (args[0])
    {
        case "search":
            await SearchAsync(client, args.Length > 1 ? args[1] : "Taylor Swift");
            break;
        case "url":
            await UrlAsync(client, args.Length > 1 ? args[1] : "19292984");
            break;
        case "login":
            await LoginAsync(client, session, sessionPath);
            break;
        case "qr":
            await CreateQrAsync(client, sessionPath);
            break;
        case "poll":
            await PollQrAsync(client, session, sessionPath);
            break;
        case "me":
            await MeAsync(client, session);
            break;
        case "playlists":
            await PlaylistsAsync(client, session);
            break;
        case "roaming":
            await RoamingAsync(client);
            break;
        case "probe":
            await ProbeAsync(client, args.Length > 1 ? args[1] : "492999804");
            break;
        case "find":
            await FindAsync(client, args.Length > 1 ? args[1] : "Taylor Swift");
            break;
        case "playlist":
            await PlaylistAsync(client, args.Length > 1 ? args[1] : "2877780345");
            break;
        case "raw":
            await RawDetailAsync(client, args.Length > 1 ? args[1] : "19292984");
            break;
        default:
            Console.WriteLine($"未知命令: {args[0]}");
            return 1;
    }
    return 0;
}
catch (NeteaseApiException ex)
{
    Console.WriteLine($"接口错误 [{ex.Kind}] code={ex.Code}: {ex.Message}");
    return 2;
}
catch (Exception ex)
{
    Console.WriteLine($"失败: {ex.GetType().Name}: {ex.Message}");
    return 3;
}

static void LoadSession(NeteaseSession session, string path)
{
    if (!File.Exists(path)) return;
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.TryGetProperty("deviceId", out var d) && d.ValueKind == JsonValueKind.String)
            session.DeviceId = d.GetString()!;
        if (doc.RootElement.TryGetProperty("cookies", out var cookies) && cookies.ValueKind == JsonValueKind.Object)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (var p in cookies.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) pairs.Add(new(p.Name, p.Value.GetString()!));
            session.ImportCookies(pairs);
        }
        Console.WriteLine($"已载入本地会话（登录态={session.IsLoggedIn}）");
    }
    catch (Exception ex) { Console.WriteLine("会话文件读取失败，按未登录继续: " + ex.Message); }
}

static void SaveSession(NeteaseSession session, string path)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var cookies = new JsonObject();
    foreach (var pair in session.ExportCookies()) cookies[pair.Key] = pair.Value;
    var root = new JsonObject { ["deviceId"] = session.DeviceId, ["cookies"] = cookies };
    File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

static string KeyPath(string sessionPath) => Path.Combine(Path.GetDirectoryName(sessionPath)!, "netease-qr-key.txt");

static async Task CreateQrAsync(NeteaseClient client, string sessionPath)
{
    string key = await new QrLogin(client).CreateKeyAsync();
    string url = QrLogin.BuildLoginUrl(key);
    using var generator = new QRCodeGenerator();
    using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
    byte[] png = new PngByteQRCode(data).GetGraphic(8);
    string qrPath = Path.Combine(Path.GetDirectoryName(sessionPath)!, "netease-login-qr.png");
    Directory.CreateDirectory(Path.GetDirectoryName(qrPath)!);
    await File.WriteAllBytesAsync(qrPath, png);
    await File.WriteAllTextAsync(KeyPath(sessionPath), key);
    Console.WriteLine("二维码: " + qrPath);
    Console.WriteLine("链接: " + url);
}

static async Task PollQrAsync(NeteaseClient client, NeteaseSession session, string sessionPath)
{
    string path = KeyPath(sessionPath);
    if (!File.Exists(path)) { Console.WriteLine("请先生成二维码（qr）。"); return; }
    string key = (await File.ReadAllTextAsync(path)).Trim();
    var state = await new QrLogin(client).CheckAsync(key);
    Console.WriteLine("状态: " + state switch
    {
        QrLoginState.Waiting => "等待扫码",
        QrLoginState.Scanned => "已扫码，请在手机上确认",
        QrLoginState.Authorized => "授权成功",
        _ => "二维码已过期，请重新生成",
    });
    if (state != QrLoginState.Authorized) return;
    if (!session.IsLoggedIn) { Console.WriteLine("授权成功但未取得 MUSIC_U。"); return; }
    SaveSession(session, sessionPath);
    Console.WriteLine("会话已保存: " + sessionPath);
    await MeAsync(client, session);
}

static async Task LoginAsync(NeteaseClient client, NeteaseSession session, string sessionPath)
{
    var qr = new QrLogin(client);
    string key = await qr.CreateKeyAsync();
    string url = QrLogin.BuildLoginUrl(key);
    using var generator = new QRCodeGenerator();
    using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
    var png = new PngByteQRCode(data).GetGraphic(8);
    string qrPath = Path.Combine(Path.GetDirectoryName(sessionPath)!, "netease-login-qr.png");
    Directory.CreateDirectory(Path.GetDirectoryName(qrPath)!);
    await File.WriteAllBytesAsync(qrPath, png);

    Console.WriteLine("二维码已生成，请用网易云音乐 App 扫码并确认：");
    Console.WriteLine("  " + qrPath);
    Console.WriteLine("（也可手动访问: " + url + "）");

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    var last = QrLoginState.Waiting;
    while (!timeout.IsCancellationRequested)
    {
        var state = await qr.CheckAsync(key, timeout.Token);
        if (state != last)
        {
            Console.WriteLine("  状态: " + state switch
            {
                QrLoginState.Waiting => "等待扫码",
                QrLoginState.Scanned => "已扫码，请在手机上确认",
                QrLoginState.Authorized => "授权成功",
                _ => "二维码已过期",
            });
            last = state;
        }
        if (state == QrLoginState.Authorized) break;
        if (state == QrLoginState.Expired)
        {
            Console.WriteLine("二维码过期，请重新运行 login。");
            return;
        }
        await Task.Delay(2000, timeout.Token);
    }
    if (!session.IsLoggedIn)
    {
        Console.WriteLine("超时或未取得 MUSIC_U，登录未完成。");
        return;
    }
    SaveSession(session, sessionPath);
    Console.WriteLine("会话已保存: " + sessionPath);
    await MeAsync(client, session);
}

static async Task MeAsync(NeteaseClient client, NeteaseSession session)
{
    if (!session.IsLoggedIn) { Console.WriteLine("未登录，请先运行 login。"); return; }
    var profile = await new AccountApi(client).GetProfileAsync();
    if (profile is null) { Console.WriteLine("未取得账号信息（登录态可能已失效）。"); return; }
    Console.WriteLine($"账号: {profile.Nickname} (userId={profile.UserId}, vipType={profile.VipType})");
    Console.WriteLine($"头像: {profile.AvatarUrl}");
}

static async Task PlaylistsAsync(NeteaseClient client, NeteaseSession session)
{
    if (!session.IsLoggedIn) { Console.WriteLine("未登录，请先运行 login。"); return; }
    var api = new AccountApi(client);
    var profile = await api.GetProfileAsync() ?? throw new InvalidOperationException("未取得账号信息");
    var playlists = await api.GetUserPlaylistsAsync(profile.UserId);
    Console.WriteLine($"歌单数: {playlists.Count}");
    foreach (var p in playlists.Take(15))
        Console.WriteLine($"  [{p.Id}] {p.Name}  曲目={p.TrackCount}{(p.IsPrivate ? "  (私密)" : "")}");
}

static async Task RoamingAsync(NeteaseClient client)
{
    var tracks = await new RoamingApi(client).GetBatchAsync(RoamingMode.Default, 3);
    Console.WriteLine($"漫游本批: {tracks.Count} 首");
    foreach (var t in tracks)
    {
        Console.WriteLine($"  [{t.SongId}] {t.Title} - {t.Artists}  {t.DurationMs / 1000}s");
        if (!string.IsNullOrEmpty(t.Reason)) Console.WriteLine($"      推荐理由: {t.Reason}");
    }
    if (tracks.Count == 0) return;
    var urls = await new SongApi(client).GetUrlsAsync([tracks[0].SongId]);
    foreach (var u in urls) PrintUrl(u, "exhigh");
}

static async Task RawDetailAsync(NeteaseClient client, string songId)
{
    var payload = new JsonObject { ["c"] = $"[{{\"id\":{songId}}}]", ["ids"] = $"[{songId}]" };
    using var doc = await client.WeapiAsync("v3/song/detail", payload, "catalog");
    var song = doc.RootElement.GetProperty("songs")[0];
    Console.WriteLine("顶层字段: " + string.Join(", ", song.EnumerateObject().Select(p => p.Name)));
    foreach (string key in (string[])["h", "m", "l", "sq", "hr", "pc"])
    {
        if (!song.TryGetProperty(key, out var q) || q.ValueKind != JsonValueKind.Object) continue;
        Console.WriteLine($"  {key}: {q.GetRawText()}");
    }
}

static async Task FindAsync(NeteaseClient client, string keyword)
{
    var tracks = await new CatalogApi(client).SearchSongsAsync(keyword, 5);
    Console.WriteLine($"在线搜索 '{keyword}' → {tracks.Count} 首");
    foreach (var t in tracks)
        Console.WriteLine($"  [{t.Id}] {t.Title} - {t.Artists} | {t.Album} | {t.DurationMs / 1000}s | fee={t.Fee} 无版权={t.NoCopyright}");
}

static async Task PlaylistAsync(NeteaseClient client, string playlistId)
{
    var api = new CatalogApi(client);
    var ids = await api.GetPlaylistTrackIdsAsync(playlistId);
    Console.WriteLine($"歌单 {playlistId} trackIds = {ids.Count}");
    if (ids.Count == 0) return;
    var take = ids.Take(5).ToList();
    var tracks = await api.GetTracksAsync(take);
    Console.WriteLine($"详情补全 {tracks.Count} 首：");
    foreach (var t in tracks)
        Console.WriteLine($"  [{t.Id}] {t.Title} - {t.Artists} | {t.Album} | {t.DurationMs / 1000}s");
    Console.WriteLine("封面示例: " + (tracks.Count > 0 ? tracks[0].CoverUrl : "(无)"));
}

static async Task ProbeAsync(NeteaseClient client, string songId)
{
    var urls = await new SongApi(client).GetUrlsAsync([songId]);
    if (urls.Count == 0 || urls[0].Url is null) { Console.WriteLine("取址失败，无法探测。"); return; }
    var u = urls[0];
    Console.WriteLine($"取址: level={u.Level} br={u.Bitrate} size={u.SizeBytes} type={u.Container} expi={u.ExpiresSeconds}s");

    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
    http.Timeout = TimeSpan.FromSeconds(20);
    // 与引擎 FfmpegHttpInput 一致：禁用压缩，避免 Content-Length 与实际字节不符。
    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
    http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Encoding", "identity");

    using var range = new HttpRequestMessage(HttpMethod.Get, u.Url);
    range.Headers.TryAddWithoutValidation("Range", "bytes=0-1023");
    using var response = await http.SendAsync(range);
    Console.WriteLine($"Range 请求 → HTTP {(int)response.StatusCode} {response.StatusCode}");
    Console.WriteLine($"  Content-Type: {response.Content.Headers.ContentType}");
    Console.WriteLine($"  Content-Length: {response.Content.Headers.ContentLength}");
    Console.WriteLine($"  Content-Range: {response.Content.Headers.ContentRange}");
    Console.WriteLine($"  Accept-Ranges: {string.Join(",", response.Headers.AcceptRanges)}");
    byte[] head = await response.Content.ReadAsByteArrayAsync();
    Console.WriteLine($"  实收字节: {head.Length}");
    Console.WriteLine(response.StatusCode == System.Net.HttpStatusCode.PartialContent
        ? "结论: CDN 支持 Range，seek 与分段缓存可直接实现。"
        : "结论: 未返回 206，Range 可能不支持，seek 需整段下载或另寻方案。");
}

static async Task UrlAsync(NeteaseClient client, string songId)
{
    var urls = await new SongApi(client).GetUrlsAsync([songId]);
    foreach (var u in urls) PrintUrl(u, "exhigh");
}

static void PrintUrl(NeteaseSongUrl u, string requested)
{
    Console.WriteLine($"  可播性={u.Availability} code={u.Code} level={u.Level} br={u.Bitrate} expi={u.ExpiresSeconds}s");
    if (u.Availability == NeteaseAvailability.Trial) Console.WriteLine($"  试听片段 {u.TrialSeconds} 秒");
    if (u.IsDowngraded(requested)) Console.WriteLine($"  已降级: 请求 {requested} → 实际 {u.Level}");
    Console.WriteLine($"  url={(u.Url is null ? "(null → 不可播)" : u.Url[..Math.Min(90, u.Url.Length)] + "...")}");
}

static async Task SearchAsync(NeteaseClient client, string keyword)
{
    Console.WriteLine($"weapi 搜索: {keyword}");
    var payload = new JsonObject { ["s"] = keyword, ["type"] = 1, ["limit"] = 5, ["offset"] = 0 };
    using var doc = await client.WeapiAsync("search/get", payload, "search");
    JsonElement root = doc.RootElement;
    if (!root.TryGetProperty("result", out var result) || !result.TryGetProperty("songs", out var songs))
    {
        Console.WriteLine("未返回 songs: " + root.GetRawText()[..Math.Min(300, root.GetRawText().Length)]);
        return;
    }
    foreach (var song in songs.EnumerateArray())
    {
        string name = song.TryGetProperty("name", out var v) ? v.GetString() ?? "" : "";
        string artists = "";
        if (song.TryGetProperty("artists", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
                artists += (artists.Length > 0 ? "/" : "") + (a.TryGetProperty("name", out var an) ? an.GetString() : "");
        long id = song.TryGetProperty("id", out var idv) ? idv.GetInt64() : 0;
        Console.WriteLine($"  [{id}] {name} - {artists}");
    }
}
