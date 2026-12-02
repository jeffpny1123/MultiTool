using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using MultiTool.UI;

namespace MultiTool.Net;

// =====================================================================
//  VPN：成個工具箱嘅連線經你嘅 VPN（WireGuard 設定檔 / SOCKS5 代理），電腦其他程式唔受影響。
//
//  做法：程式入面開一個本機代理（127.0.0.1，HTTP + SOCKS5 同一個 port），
//  所有連線（HttpClient、內置網頁 WebView2、郵件、叫出嚟嘅工具）都經佢，
//  佢再經 WireGuard 隧道（wireproxy，用戶空間，唔會新增網卡）或者遠端 SOCKS5 出去。
//  斷線保護：VPN 唔通就唔准直接連（唔會漏真實 IP）。改設定要重新開程式先生效。
// =====================================================================

internal enum VpnMode { Off, WireGuard, Socks5, Nord }
internal enum VpnState { Off, Connecting, Connected, Failed }

internal sealed class VpnConfig
{
    public VpnMode Mode { get; set; }
    public string WgName { get; set; } = "";
    public string WgConf { get; set; } = "";   // DPAPI 加密
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1080;
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";     // DPAPI 加密
    public bool KillSwitch { get; set; } = true;
    // NordVPN 一鍵連接：access token（DPAPI 加密）、國家（0 = 自動揀最快）、儲存時產生嘅 WireGuard 設定（DPAPI 加密）
    public string NordToken { get; set; } = "";
    public int NordCountry { get; set; }
    public string NordCountryName { get; set; } = "";
    public string NordServer { get; set; } = "";
    public string NordConf { get; set; } = "";
    /// <summary>虛擬定位：內置網頁問位置時答 VPN 所在地。</summary>
    public bool FakeLocation { get; set; } = true;

    public VpnConfig Clone() => (VpnConfig)MemberwiseClone();
}

internal sealed class VpnException : Exception
{
    public VpnException(string m) : base(m) { }
}

internal static class Vpn
{
    private static string FilePath => Path.Combine(AppPaths.Data, "vpn.json");
    public static VpnConfig Config { get; private set; } = Load();

    /// <summary>今次開程式有冇開 VPN（開咗先會經本機代理）。</summary>
    public static bool Running { get; private set; }
    public static int ProxyPort { get; private set; }
    public static VpnState State { get; private set; } = VpnState.Off;
    public static string Ip { get; private set; } = "";
    public static string Where { get; private set; } = "";

    /// <summary>標題列顯示嘅連線目的地（例如「Taiwan #123」）。</summary>
    public static string Destination
    {
        get
        {
            var c = Config;
            string name = c.Mode switch
            {
                VpnMode.Nord => c.NordServer,
                VpnMode.WireGuard => c.WgName,
                VpnMode.Socks5 => c.Host.Trim(),
                _ => "",
            };
            if (name.Length == 0) name = Where;
            return name;
        }
    }
    public static string Error { get; private set; } = "";
    /// <summary>狀態變咗（可能喺背景 thread 觸發）。</summary>
    public static event Action? Changed;

    private const string Bypass = "*.rabi;localhost;127.0.0.1;[::1];*.local;*.localhost;10.0.0.0/8;172.16.0.0/12;192.168.0.0/16;169.254.0.0/16;100.64.0.0/10";

    // ---------------- 設定 ----------------
    private static VpnConfig Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<VpnConfig>(File.ReadAllText(FilePath)) ?? new VpnConfig();
        }
        catch (Exception ex) { AppPaths.LogError("VPN 設定", ex); }
        return new VpnConfig();
    }

    public static void Save(VpnConfig c)
    {
        Config = c.Clone();
        Directory.CreateDirectory(AppPaths.Data);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static string Protect(string s)
    {
        if (s.Length == 0) return "";
        try { return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    public static string Unprotect(string s)
    {
        if (s.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    /// <summary>設定齊唔齊：唔齊回傳原因。</summary>
    public static string? Problem(VpnConfig c) => c.Mode switch
    {
        VpnMode.WireGuard => WgCheck(Unprotect(c.WgConf)),
        VpnMode.Nord => Unprotect(c.NordToken).Trim().Length == 0 ? Lang.T("未填 NordVPN token") : WgCheck(Unprotect(c.NordConf)),
        VpnMode.Socks5 => c.Host.Trim().Length == 0 ? Lang.T("未填伺服器") : c.Port is < 1 or > 65535 ? Lang.T("Port 唔啱") : null,
        _ => null,
    };

    /// <summary>WireGuard 類（自己匯入嘅設定檔或者 NordVPN）：都係用 wireproxy。</summary>
    public static bool IsWg(VpnConfig c) => c.Mode is VpnMode.WireGuard or VpnMode.Nord;
    /// <summary>今次用嘅 WireGuard 設定（已解密）。</summary>
    public static string WgText(VpnConfig c) => Unprotect(c.Mode == VpnMode.Nord ? c.NordConf : c.WgConf);

    // ---------------- NordVPN（一鍵連接）----------------
    // 用 NordVPN 網站本身用嘅公開 API：token 換 NordLynx（WireGuard）私密金鑰，再揀負載最低嘅伺服器。
    private const string NordApi = "https://api.nordvpn.com/v1/";
    public const string NordTokenPage = "https://my.nordaccount.com/dashboard/nordvpn/manual-configuration/";

    /// <summary>直接連 NordVPN API（唔經工具箱自己嘅代理，費事 VPN 未通時卡住）。</summary>
    private static HttpClient NordHttp() => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<List<(int Id, string Name)>> NordCountriesAsync(CancellationToken ct)
    {
        using var h = NordHttp();
        using var doc = JsonDocument.Parse(await h.GetStringAsync(NordApi + "servers/countries", ct));
        return doc.RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("id").GetInt32(), e.GetProperty("name").GetString() ?? ""))
            .Where(x => x.Item2.Length > 0).OrderBy(x => x.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>用 token 攞金鑰，揀最快嘅伺服器（指定國家或者自動），砌一個 WireGuard 設定。</summary>
    public static async Task<(string Conf, string Server)> NordConfAsync(string token, int country, CancellationToken ct)
    {
        token = token.Trim();
        if (token.Length == 0) throw new VpnException(Lang.T("未填 NordVPN token"));
        using var h = NordHttp();
        string key;
        using (var req = new HttpRequestMessage(HttpMethod.Get, NordApi + "users/services/credentials"))
        {
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("token:" + token)));
            using var r = await h.SendAsync(req, ct);
            if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden)
                throw new VpnException(Lang.T("NordVPN token 唔啱或者過咗期，請喺 Nord 帳戶網站產生一個新嘅"));
            r.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            key = doc.RootElement.TryGetProperty("nordlynx_private_key", out var k) ? k.GetString() ?? "" : "";
            if (key.Length == 0) throw new VpnException(Lang.T("NordVPN 帳戶冇 NordLynx 金鑰（訂閱可能已過期）"));
        }
        string url = NordApi + "servers/recommendations?filters%5Bservers_technologies%5D%5Bidentifier%5D=wireguard_udp&limit=1" +
                     (country > 0 ? "&filters%5Bcountry_id%5D=" + country : "");
        using var sdoc = JsonDocument.Parse(await h.GetStringAsync(url, ct));
        var srv = sdoc.RootElement.EnumerateArray().FirstOrDefault();
        if (srv.ValueKind != JsonValueKind.Object) throw new VpnException(Lang.T("呢個國家暫時冇 NordVPN 伺服器"));
        string host = srv.GetProperty("hostname").GetString() ?? "", ip = srv.GetProperty("station").GetString() ?? "";
        string pub = srv.GetProperty("technologies").EnumerateArray()
            .Where(t => t.GetProperty("identifier").GetString() == "wireguard_udp")
            .SelectMany(t => t.GetProperty("metadata").EnumerateArray())
            .Where(m => m.GetProperty("name").GetString() == "public_key")
            .Select(m => m.GetProperty("value").GetString() ?? "").FirstOrDefault() ?? "";
        if (ip.Length == 0 || pub.Length == 0) throw new VpnException(Lang.T("NordVPN 伺服器資料唔齊，請再試"));
        string where = "";
        try { where = srv.GetProperty("locations")[0].GetProperty("country").GetProperty("name").GetString() ?? ""; } catch { }
        string conf = string.Join("\n", new[]
        {
            "[Interface]", "PrivateKey = " + key, "Address = 10.5.0.2/32", "DNS = 103.86.96.100, 103.86.99.100", "",
            "[Peer]", "PublicKey = " + pub, "AllowedIPs = 0.0.0.0/0", "Endpoint = " + ip + ":51820", "PersistentKeepalive = 25", "",
        });
        // 顯示名：好似 NordVPN app 咁「Taiwan #123」
        var num = System.Text.RegularExpressions.Regex.Match(host, @"^[a-z-]+(\d+)");
        string label = where.Length > 0 && num.Success ? where + " #" + num.Groups[1].Value : host;
        return (conf, label);
    }

    // ---------------- 啟動 ----------------
    private static TcpListener? _listener;
    private static bool _stopping;
    private static System.Threading.Timer? _timer;

    /// <summary>開程式時叫（未開任何網頁 / 連線之前）。</summary>
    public static void Start()
    {
        var c = Config;
        if (c.Mode == VpnMode.Off) return;
        string? problem = Problem(c);
        if (problem != null && !c.KillSwitch) { State = VpnState.Failed; Error = problem; return; }
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start(256);
            ProxyPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }
        catch (Exception ex)
        {
            AppPaths.LogError("VPN 本機代理", ex);
            State = VpnState.Failed; Error = ex.Message;
            return;
        }
        Running = true;
        State = VpnState.Connecting;
        HttpClient.DefaultProxy = new LocalProxy(new Uri($"http://127.0.0.1:{ProxyPort}"));
        // 叫出嚟嘅工具（影片下載、AI 命令列、腳本等）跟環境變數用代理
        string http = $"http://127.0.0.1:{ProxyPort}";
        Environment.SetEnvironmentVariable("HTTP_PROXY", http);
        Environment.SetEnvironmentVariable("HTTPS_PROXY", http);
        Environment.SetEnvironmentVariable("ALL_PROXY", $"socks5h://127.0.0.1:{ProxyPort}");
        Environment.SetEnvironmentVariable("NO_PROXY", "localhost,127.0.0.1,::1,.local,.localhost,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16");
        _ = Task.Run(() => AcceptLoop(_listener));
        if (problem != null) { State = VpnState.Failed; Error = problem; }
        else if (IsWg(c)) StartWg();
        Application.ApplicationExit += (_, _) => Stop();
        _ = Task.Run(async () => { await Task.Delay(1500); await CheckAsync(); });
        _timer = new System.Threading.Timer(_ => _ = CheckAsync(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    }

    public static void Stop()
    {
        _stopping = true;
        try { _timer?.Dispose(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { if (_wg is { HasExited: false }) _wg.Kill(); } catch { }
    }

    /// <summary>內置網頁（WebView2）用：開咗 VPN 就加代理參數。</summary>
    public static CoreWebView2EnvironmentOptions? WvOptions(string? extra = null)
    {
        string args = extra ?? "";
        if (Running)
            args = (args + $" --proxy-server=http://127.0.0.1:{ProxyPort} --proxy-bypass-list={Bypass} --force-webrtc-ip-handling-policy=disable_non_proxied_udp").Trim();
        return args.Length == 0 ? null : new CoreWebView2EnvironmentOptions(args);
    }

    /// <summary>TcpClient 連線（郵件、遠端桌面）：開咗 VPN 就經本機代理。</summary>
    public static async Task ConnectAsync(TcpClient c, string host, int port, CancellationToken ct = default)
    {
        if (!Running || IsLocal(host)) { await c.ConnectAsync(host, port, ct); return; }
        await c.ConnectAsync(IPAddress.Loopback, ProxyPort, ct);
        await SocksHandshake(c.GetStream(), host, port, null, null, ct);
    }

    /// <summary>本機 / 內聯網地址：唔經 VPN。</summary>
    public static bool IsLocal(string host)
    {
        host = host.Trim().Trim('[', ']').TrimEnd('.');
        if (host.Length == 0) return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var suf in new[] { ".localhost", ".local", ".lan", ".home.arpa", ".rabi" })
            if (host.EndsWith(suf, StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            var b = ip.GetAddressBytes();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
                return b[0] == 10 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) ||
                       (b[0] == 169 && b[1] == 254) || (b[0] == 100 && (b[1] & 0xC0) == 64);
            return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
        }
        return !host.Contains('.');   // 冇點嘅名（例如 NAS 名）= 內聯網
    }

    private sealed class LocalProxy : IWebProxy
    {
        private readonly Uri _u;
        public LocalProxy(Uri u) => _u = u;
        public ICredentials? Credentials { get; set; }
        public Uri GetProxy(Uri destination) => _u;
        public bool IsBypassed(Uri host) => host.IsLoopback || IsLocal(host.Host);
    }

    // ---------------- 狀態 ----------------
    private static int _checking;

    /// <summary>經 VPN 查而家出去嘅 IP 同地區。</summary>
    public static async Task CheckAsync()
    {
        if (!Running || Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var (ip, where, loc) = await LookupFullAsync(h);
            Ip = ip; Where = where; Error = "";
            if (loc != null) Loc = loc;
            State = VpnState.Connected;
        }
        catch (Exception ex)
        {
            State = VpnState.Failed;
            Error = Short(ex);
        }
        finally { Interlocked.Exchange(ref _checking, 0); }
        try { Changed?.Invoke(); } catch { }
    }

    public static async Task<(string Ip, string Where)> LookupAsync(HttpClient h)
    {
        var (ip, where, _) = await LookupFullAsync(h);
        return (ip, where);
    }

    /// <summary>經 VPN 出去嘅 IP、地區，同埋大約位置（緯度、經度）。</summary>
    public static async Task<(string Ip, string Where, (double Lat, double Lon)? Loc)> LookupFullAsync(HttpClient h)
    {
        h.DefaultRequestHeaders.UserAgent.ParseAdd(Program.FileName);
        using var doc = JsonDocument.Parse(await h.GetStringAsync("https://ipinfo.io/json"));
        var j = doc.RootElement;
        string S(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        string where = string.Join(" · ", new[] { S("country"), S("city") }.Where(x => x.Length > 0));
        (double, double)? loc = null;
        var parts = S("loc").Split(',');
        if (parts.Length == 2 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var la)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lo))
            loc = (la, lo);
        return (S("ip"), where, loc);
    }

    // ---------------- 虛擬定位（內置網頁）----------------
    private static (double Lat, double Lon)? _loc;
    /// <summary>VPN 出口嘅大約位置；未知 = null。</summary>
    public static (double Lat, double Lon)? Loc
    {
        get => _loc;
        private set { _loc = value; try { LocKnown?.Invoke(); } catch { } }
    }
    private static event Action? LocKnown;

    /// <summary>開一個 WebView2，順手加虛擬定位（所有內置網頁都經呢度開）。</summary>
    public static async Task<CoreWebView2Controller> ControllerAsync(CoreWebView2Environment env, IntPtr hwnd)
    {
        var ctl = await env.CreateCoreWebView2ControllerAsync(hwnd);
        try { AttachLocation(ctl.CoreWebView2); } catch (Exception ex) { AppPaths.LogError("虛擬定位", ex); }
        return ctl;
    }

    /// <summary>開咗 VPN 同虛擬定位：網頁問位置（navigator.geolocation）就答 VPN 所在地，唔會攞你真實位置。</summary>
    private static void AttachLocation(CoreWebView2 core)
    {
        if (!Running || !Config.FakeLocation) return;
        var ui = SynchronizationContext.Current;
        bool done = false;
        void Add()
        {
            if (done || Loc is not { } l) return;
            done = true;
            _ = core.AddScriptToExecuteOnDocumentCreatedAsync(LocationScript(l.Lat, l.Lon));
        }
        if (Loc != null) { Add(); return; }
        // 位置未知（啱啱開程式）：知道咗先加（之後開嘅頁面生效）
        Action? h = null;
        h = () =>
        {
            LocKnown -= h;
            if (ui != null) ui.Post(_ => { try { Add(); } catch { } }, null);
        };
        LocKnown += h;
    }

    private static string LocationScript(double lat, double lon)
    {
        string la = lat.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture), lo = lon.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        return "(() => { try {" +
               "const c = { latitude: " + la + ", longitude: " + lo + ", accuracy: 1000, altitude: null, altitudeAccuracy: null, heading: null, speed: null };" +
               "const pos = () => ({ coords: c, timestamp: Date.now() }); let n = 0;" +
               "const g = { getCurrentPosition(ok) { setTimeout(() => ok && ok(pos()), 20); }, watchPosition(ok) { setTimeout(() => ok && ok(pos()), 20); return ++n; }, clearWatch() {} };" +
               "Object.defineProperty(Navigator.prototype, 'geolocation', { get: () => g, configurable: true });" +
               "if (navigator.permissions && navigator.permissions.query) { const q = navigator.permissions.query.bind(navigator.permissions);" +
               "navigator.permissions.query = (d) => d && d.name === 'geolocation' ? Promise.resolve({ state: 'granted', onchange: null }) : q(d); }" +
               "} catch (e) {} })();";
    }

    public static string Short(Exception ex)
    {
        var e = ex;
        while (e.InnerException != null && e is HttpRequestException or TaskCanceledException or AggregateException) e = e.InnerException;
        if (e is TaskCanceledException or TimeoutException or OperationCanceledException) return Lang.T("連線逾時");
        if (e is VpnException) return e.Message;
        if (e is SocketException) return Lang.T("連唔到 VPN");
        return e.Message;
    }

    /// <summary>試一個未儲存嘅設定：回傳經佢出去嘅 IP 同地區。</summary>
    public static async Task<(string Ip, string Where)> TestAsync(VpnConfig c, CancellationToken ct)
    {
        if (Problem(c) is { } p) throw new VpnException(p);
        Process? temp = null;
        string? confPath = null;
        try
        {
            WebProxy proxy;
            if (IsWg(c))
            {
                if (!WgReady) throw new VpnException(Lang.T("未安裝 WireGuard 元件"));
                int port = FreePort();
                (temp, confPath) = LaunchWg(WgText(c), port, null);
                proxy = new WebProxy($"socks5://127.0.0.1:{port}");
                await Task.Delay(800, ct);
            }
            else
            {
                proxy = new WebProxy($"socks5://{c.Host.Trim()}:{c.Port}");
                if (c.User.Length > 0) proxy.Credentials = new NetworkCredential(c.User, Unprotect(c.Pass));
            }
            Exception? last = null;
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    using var h = new HttpClient(new HttpClientHandler { Proxy = proxy, UseProxy = true }) { Timeout = TimeSpan.FromSeconds(15) };
                    return await LookupAsync(h).WaitAsync(ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    last = ex;
                    if (temp is { HasExited: true }) throw new VpnException(Lang.T("WireGuard 設定檔用唔到：") + WgLastLine());
                    await Task.Delay(1000, ct);
                }
            }
            throw new VpnException(Short(last!));
        }
        finally
        {
            try { if (temp is { HasExited: false }) temp.Kill(); } catch { }
            try { if (confPath != null) File.Delete(confPath); } catch { }
        }
    }

    // ---------------- WireGuard（wireproxy）----------------
    private const string WgUrl = "https://github.com/windtf/wireproxy/releases/download/v1.1.3/wireproxy_windows_amd64.tar.gz";
    private const string WgSha256 = "bce041ea9fe0f8a3351301dcbe29cdf6a523bb25cf9c62f17ebb5699a8051d0f";
    public static string WgDir => Path.Combine(AppPaths.Data, "tools", "wireproxy");
    public static string WgExe => Path.Combine(WgDir, "wireproxy.exe");
    public static bool WgReady => File.Exists(WgExe);

    /// <summary>下載 WireGuard 元件（wireproxy，ISC 授權，約 4 MB），核對 SHA-256。</summary>
    public static async Task InstallWgAsync(Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(WgDir);
        string tmp = Path.Combine(WgDir, "wireproxy.tar.gz.part");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Program.FileName);
            using var resp = await http.GetAsync(WgUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1, done = 0;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(tmp);
            var buf = new byte[1 << 16];
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                progress(total > 0 ? (double)done / total : -1);
            }
        }
        try
        {
            string hash;
            using (var fs = File.OpenRead(tmp)) hash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            if (hash != WgSha256) throw new VpnException(Lang.T("下載嘅檔案核對唔到（可能被改過），已刪除。"));
            await Task.Run(() =>
            {
                using var fs = File.OpenRead(tmp);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                using var tr = new TarReader(gz);
                TarEntry? e;
                while ((e = tr.GetNextEntry()) != null)
                {
                    if (!Path.GetFileName(e.Name).Equals("wireproxy.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    e.ExtractToFile(WgExe + ".new", true);
                    File.Move(WgExe + ".new", WgExe, true);
                    return;
                }
                throw new VpnException(Lang.T("壓縮檔入面搵唔到 wireproxy.exe"));
            }, ct);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>WireGuard 設定檔有冇齊必要嘢：唔齊回傳原因。</summary>
    public static string? WgCheck(string conf)
    {
        if (conf.Trim().Length == 0) return Lang.T("未匯入 WireGuard 設定檔");
        var d = ParseWg(conf);
        if (!d.Any(s => s.Name == "interface" && s.Keys.ContainsKey("privatekey"))) return Lang.T("設定檔冇 PrivateKey");
        if (!d.Any(s => s.Name == "interface" && s.Keys.ContainsKey("address"))) return Lang.T("設定檔冇 Address");
        if (!d.Any(s => s.Name == "peer" && s.Keys.ContainsKey("publickey") && s.Keys.ContainsKey("endpoint"))) return Lang.T("設定檔冇伺服器（Peer / Endpoint）");
        return null;
    }

    /// <summary>設定檔嘅伺服器地址（顯示用）。</summary>
    public static string WgEndpoint(string conf) =>
        ParseWg(conf).FirstOrDefault(s => s.Name == "peer" && s.Keys.ContainsKey("endpoint"))?.Keys["endpoint"].FirstOrDefault() ?? "";

    private sealed record WgSection(string Name, Dictionary<string, List<string>> Keys, List<(string K, string V)> Lines);

    private static List<WgSection> ParseWg(string conf)
    {
        var list = new List<WgSection>();
        WgSection? cur = null;
        foreach (var raw in conf.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                cur = new WgSection(line[1..^1].Trim().ToLowerInvariant(), new(), new());
                list.Add(cur);
                continue;
            }
            int eq = line.IndexOf('=');
            if (cur == null || eq <= 0) continue;
            string k = line[..eq].Trim(), v = line[(eq + 1)..].Trim();
            var key = k.ToLowerInvariant();
            if (!cur.Keys.TryGetValue(key, out var vals)) cur.Keys[key] = vals = new();
            vals.Add(v);
            cur.Lines.Add((k, v));
        }
        return list;
    }

    /// <summary>轉做 wireproxy 用嘅設定：淨係留 WireGuard 本身嘅欄位，加 SOCKS5 入口；冇 DNS 就用 1.1.1.1（經隧道查）。</summary>
    private static string WireproxyConf(string conf, int port)
    {
        var keep = new Dictionary<string, string[]>
        {
            ["interface"] = new[] { "privatekey", "address", "dns", "mtu", "listenport" },
            ["peer"] = new[] { "publickey", "presharedkey", "endpoint", "allowedips", "persistentkeepalive" },
        };
        var sb = new StringBuilder();
        foreach (var s in ParseWg(conf))
        {
            if (!keep.TryGetValue(s.Name, out var ok)) continue;
            sb.Append(s.Name == "interface" ? "[Interface]\n" : "[Peer]\n");
            foreach (var (k, v) in s.Lines)
                if (ok.Contains(k.ToLowerInvariant())) sb.Append(k).Append(" = ").Append(v).Append('\n');
            if (s.Name == "interface" && !s.Keys.ContainsKey("dns")) sb.Append("DNS = 1.1.1.1\n");
            if (s.Name == "peer" && !s.Keys.ContainsKey("persistentkeepalive")) sb.Append("PersistentKeepalive = 25\n");
            sb.Append('\n');
        }
        sb.Append("[Socks5]\nBindAddress = 127.0.0.1:").Append(port).Append('\n');
        return sb.ToString();
    }

    private static Process? _wg;
    private static int _wgPort;
    private static int _wgFails;
    private static readonly LinkedList<string> _wgLog = new();

    private static string WgLastLine()
    {
        lock (_wgLog) return _wgLog.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? _wgLog.LastOrDefault() ?? "";
    }

    private static (Process P, string Conf) LaunchWg(string conf, int port, Action<Process>? exited)
    {
        string path = Path.Combine(Path.GetTempPath(), "rabi-wg-" + Guid.NewGuid().ToString("N") + ".conf");
        File.WriteAllText(path, WireproxyConf(conf, port));
        var psi = new ProcessStartInfo(WgExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = WgDir,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(path);
        foreach (var k in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" }) psi.Environment.Remove(k);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void Log(string? l)
        {
            if (string.IsNullOrWhiteSpace(l)) return;
            lock (_wgLog) { _wgLog.AddLast(l.Trim()); while (_wgLog.Count > 40) _wgLog.RemoveFirst(); }
        }
        p.OutputDataReceived += (_, e) => Log(e.Data);
        p.ErrorDataReceived += (_, e) => Log(e.Data);
        if (exited != null) p.Exited += (_, _) => exited(p);
        p.Start();
        MultiTool.Ai.ChildJob.Add(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        // 設定檔有私密金鑰：wireproxy 讀完就刪
        _ = Task.Run(async () => { await Task.Delay(5000); try { File.Delete(path); } catch { } });
        return (p, path);
    }

    private static void StartWg()
    {
        if (_stopping) return;
        if (!WgReady) { State = VpnState.Failed; Error = Lang.T("未安裝 WireGuard 元件"); return; }
        try
        {
            if (_wgPort == 0) _wgPort = FreePort();
            (_wg, _) = LaunchWg(WgText(Config), _wgPort, OnWgExit);
        }
        catch (Exception ex)
        {
            AppPaths.LogError("VPN WireGuard", ex);
            State = VpnState.Failed; Error = ex.Message;
        }
    }

    /// <summary>wireproxy 停咗：標示斷線，之後自動再開（斷線期間連線全部封鎖）。</summary>
    private static void OnWgExit(Process p)
    {
        if (_stopping || p != _wg) return;
        State = VpnState.Failed;
        Error = Lang.T("WireGuard 停咗：") + WgLastLine();
        AppPaths.LogError("VPN WireGuard", new Exception(Error));
        try { Changed?.Invoke(); } catch { }
        int wait = Math.Min(30, 3 << Math.Min(_wgFails++, 3));
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(wait));
            if (_stopping) return;
            StartWg();
            await Task.Delay(2000);
            await CheckAsync();
            if (State == VpnState.Connected) _wgFails = 0;
        });
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    // ---------------- 本機代理（HTTP + SOCKS5）----------------
    private static async Task AcceptLoop(TcpListener l)
    {
        while (!_stopping)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(); }
            catch { if (_stopping) return; await Task.Delay(100); continue; }
            _ = Task.Run(() => Serve(c));
        }
    }

    private static async Task Serve(TcpClient client)
    {
        using var _ = client;
        client.NoDelay = true;
        var s = client.GetStream();
        try
        {
            var first = new byte[1];
            if (await s.ReadAsync(first) == 0) return;
            if (first[0] == 5) await ServeSocks(s);
            else await ServeHttp(s, first[0]);
        }
        catch { }
    }

    private static async Task ServeSocks(NetworkStream s)
    {
        var n = await ReadN(s, 1);
        await ReadN(s, n[0]);
        await s.WriteAsync(new byte[] { 5, 0 });
        var req = await ReadN(s, 4);
        if (req[1] != 1) { await s.WriteAsync(new byte[] { 5, 7, 0, 1, 0, 0, 0, 0, 0, 0 }); return; }   // 淨係支援 CONNECT
        string host = req[3] switch
        {
            1 => new IPAddress(await ReadN(s, 4)).ToString(),
            4 => new IPAddress(await ReadN(s, 16)).ToString(),
            3 => Encoding.ASCII.GetString(await ReadN(s, (await ReadN(s, 1))[0])),
            _ => throw new VpnException("atyp"),
        };
        var pb = await ReadN(s, 2);
        int port = pb[0] << 8 | pb[1];
        Stream up;
        try { up = await UpstreamAsync(host, port); }
        catch { await s.WriteAsync(new byte[] { 5, 5, 0, 1, 0, 0, 0, 0, 0, 0 }); return; }
        await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        await Pipe(s, up);
    }

    private static async Task ServeHttp(NetworkStream s, byte first)
    {
        var buf = new byte[64 * 1024];
        buf[0] = first;
        int len = 1, end;
        while ((end = HeaderEnd(buf, len)) < 0)
        {
            if (len == buf.Length) return;
            int r = await s.ReadAsync(buf.AsMemory(len));
            if (r == 0) return;
            len += r;
        }
        string head = Encoding.Latin1.GetString(buf, 0, end);
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length < 3) return;
        string method = parts[0], target = parts[1], version = parts[2];
        var rest = buf.AsMemory(end, len - end);
        if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            if (!SplitHostPort(target, 443, out var host, out var port)) return;
            Stream up;
            try { up = await UpstreamAsync(host, port); }
            catch { await Reply502(s); return; }
            await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"));
            if (rest.Length > 0) await up.WriteAsync(rest);
            await Pipe(s, up);
            return;
        }
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "http") { await Reply502(s); return; }
        Stream up2;
        try { up2 = await UpstreamAsync(uri.IdnHost, uri.Port); }
        catch { await Reply502(s); return; }
        var sb = new StringBuilder();
        sb.Append(method).Append(' ').Append(uri.PathAndQuery).Append(' ').Append(version).Append("\r\n");
        foreach (var l in lines.Skip(1))
        {
            if (l.Length == 0) continue;
            var name = l.Split(':')[0].Trim();
            if (name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) || name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(l).Append("\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");
        await up2.WriteAsync(Encoding.Latin1.GetBytes(sb.ToString()));
        if (rest.Length > 0) await up2.WriteAsync(rest);
        await Pipe(s, up2);
    }

    private static Task Reply502(Stream s) =>
        s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")).AsTask();

    private static int HeaderEnd(byte[] b, int len)
    {
        for (int i = 3; i < len; i++)
            if (b[i] == '\n' && b[i - 1] == '\r' && b[i - 2] == '\n' && b[i - 3] == '\r') return i + 1;
        return -1;
    }

    private static bool SplitHostPort(string t, int def, out string host, out int port)
    {
        port = def;
        if (t.StartsWith('['))
        {
            int close = t.IndexOf(']');
            if (close < 0) { host = ""; return false; }
            host = t[1..close];
            if (close + 2 < t.Length && t[close + 1] == ':' && !int.TryParse(t[(close + 2)..], out port)) return false;
            return true;
        }
        int colon = t.LastIndexOf(':');
        if (colon < 0) { host = t; return host.Length > 0; }
        host = t[..colon];
        return int.TryParse(t[(colon + 1)..], out port) && host.Length > 0;
    }

    private static async Task Pipe(Stream a, Stream b)
    {
        using (b)
        {
            var t1 = a.CopyToAsync(b);
            var t2 = b.CopyToAsync(a);
            try { await Task.WhenAny(t1, t2); } catch { }
            try { a.Dispose(); } catch { }
        }
    }

    /// <summary>經 VPN 連去目的地（本機 / 內聯網直接連）。斷線保護開咗就唔准退返直接連。</summary>
    private static async Task<Stream> UpstreamAsync(string host, int port)
    {
        if (IsLocal(host)) return await DirectAsync(host, port);
        var c = Config;
        try
        {
            if (Problem(c) != null) throw new VpnException(Error);
            if (IsWg(c))
            {
                // wireproxy 啱啱開 / 重新開緊：等多陣（最多大約 10 秒）
                for (int i = 0; ; i++)
                {
                    try { return await SocksAsync("127.0.0.1", _wgPort, null, null, host, port); }
                    catch (SocketException) when (i < 20 && !_stopping) { await Task.Delay(500); }
                }
            }
            return await SocksAsync(c.Host.Trim(), c.Port, c.User, Unprotect(c.Pass), host, port);
        }
        catch when (!c.KillSwitch)
        {
            return await DirectAsync(host, port);
        }
    }

    private static async Task<Stream> DirectAsync(string host, int port)
    {
        var t = new TcpClient { NoDelay = true };
        using var to = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await t.ConnectAsync(host, port, to.Token); }
        catch { t.Dispose(); throw; }
        return t.GetStream();
    }

    private static async Task<Stream> SocksAsync(string proxyHost, int proxyPort, string? user, string? pass, string host, int port)
    {
        var t = new TcpClient { NoDelay = true };
        using var to = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await t.ConnectAsync(proxyHost, proxyPort, to.Token);
            var s = t.GetStream();
            await SocksHandshake(s, host, port, user, pass, to.Token);
            return s;
        }
        catch { t.Dispose(); throw; }
    }

    private static async Task SocksHandshake(Stream s, string host, int port, string? user, string? pass, CancellationToken ct)
    {
        bool auth = !string.IsNullOrEmpty(user);
        await s.WriteAsync(auth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 }, ct);
        var r = await ReadN(s, 2, ct);
        if (r[0] != 5) throw new VpnException(Lang.T("VPN 伺服器回應唔啱"));
        if (r[1] == 2)
        {
            if (!auth) throw new VpnException(Lang.T("VPN 伺服器要登入"));
            var ub = Encoding.UTF8.GetBytes(user!);
            var pw = Encoding.UTF8.GetBytes(pass ?? "");
            var m = new byte[3 + ub.Length + pw.Length];
            m[0] = 1; m[1] = (byte)ub.Length; ub.CopyTo(m, 2); m[2 + ub.Length] = (byte)pw.Length; pw.CopyTo(m, 3 + ub.Length);
            await s.WriteAsync(m, ct);
            var a = await ReadN(s, 2, ct);
            if (a[1] != 0) throw new VpnException(Lang.T("VPN 帳戶名或者密碼唔啱"));
        }
        else if (r[1] != 0) throw new VpnException(Lang.T("VPN 伺服器唔接受呢個登入方式"));
        var req = new List<byte> { 5, 1, 0 };
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            req.Add(ip.AddressFamily == AddressFamily.InterNetwork ? (byte)1 : (byte)4);
            req.AddRange(ip.GetAddressBytes());
        }
        else
        {
            var hb = Encoding.ASCII.GetBytes(host);
            req.Add(3); req.Add((byte)hb.Length); req.AddRange(hb);
        }
        req.Add((byte)(port >> 8)); req.Add((byte)port);
        await s.WriteAsync(req.ToArray(), ct);
        var rep = await ReadN(s, 4, ct);
        if (rep[1] != 0) throw new VpnException(Lang.F("VPN 連唔到目的地（{0}）", rep[1]));
        int skip = rep[3] switch { 1 => 4, 4 => 16, 3 => (await ReadN(s, 1, ct))[0], _ => 0 };
        await ReadN(s, skip + 2, ct);
    }

    private static async Task<byte[]> ReadN(Stream s, int n, CancellationToken ct = default)
    {
        var b = new byte[n];
        int got = 0;
        while (got < n)
        {
            int r = await s.ReadAsync(b.AsMemory(got), ct);
            if (r == 0) throw new IOException("closed");
            got += r;
        }
        return b;
    }
}

// =====================================================================
//  設定頁嘅 VPN 卡 + 設定視窗
// =====================================================================

internal static class VpnUi
{
    public static string StatusText(out Color color)
    {
        var c = Vpn.Config;
        if (!Vpn.Running)
        {
            color = Ui.TextDim;
            if (c.Mode != VpnMode.Off) return Lang.T("已設定，重新開程式先生效");
            return Vpn.State == VpnState.Failed ? Lang.T("未開啟：") + Vpn.Error : Lang.T("未開啟");
        }
        switch (Vpn.State)
        {
            case VpnState.Connected:
                color = Ui.Success;
                return Lang.T("已連接") + "  " + Vpn.Ip + (Vpn.Where.Length > 0 ? "（" + Vpn.Where + "）" : "");
            case VpnState.Failed:
                color = Ui.Danger;
                return Lang.T("未連接：") + Vpn.Error + (c.KillSwitch ? Lang.T("（斷線保護：已封鎖所有連線）") : "");
            default:
                color = Ui.TextDim;
                return Lang.T("連緊…");
        }
    }

    /// <summary>設定頁嘅 VPN 卡。</summary>
    public static CardPanel Card(Form owner)
    {
        var card = new CardPanel
        {
            Title = "VPN",
            Hint = Lang.T("開咗之後，成個工具箱嘅連線（內置網頁、下載、AI、郵件、更新，同埋佢開嘅工具）都經你嘅 VPN，你部電腦其他程式唔受影響。NordVPN 貼一次 token 就可以一鍵連接；Surfshark 等用佢哋提供嘅 WireGuard 設定檔或者 SOCKS5 代理，唔使開佢哋個 app。")
        };
        var row = new FlowLayoutPanel { AutoSize = true, BackColor = Ui.Card, WrapContents = true };
        var status = Ui.Text_("", Ui.TextDim, Ui.F(9.75f), new Padding(0, Ui.S(9), Ui.S(14), 0));
        void Refresh()
        {
            if (status.IsDisposed) return;
            status.Text = "● " + StatusText(out var col);
            status.ForeColor = col;
        }
        var set = new FancyButton { Text = Lang.T("設定 VPN…"), Kind = BtnKind.Primary };
        set.Size = set.GetPreferredSize(Size.Empty);
        set.Click += (_, _) => { using var d = new VpnDialog(); d.ShowDialog(owner); Refresh(); };
        var check = new FancyButton { Text = Lang.T("檢查連線"), Kind = BtnKind.Default };
        check.Size = check.GetPreferredSize(Size.Empty);
        check.Click += async (_, _) =>
        {
            if (!Vpn.Running) { Refresh(); return; }
            check.Enabled = false;
            status.Text = "● " + Lang.T("檢查緊…"); status.ForeColor = Ui.TextDim;
            await Vpn.CheckAsync();
            if (!check.IsDisposed) check.Enabled = true;
            Refresh();
        };
        Action onChanged = () => { if (!status.IsDisposed && status.IsHandleCreated) status.BeginInvoke(Refresh); };
        Vpn.Changed += onChanged;
        status.Disposed += (_, _) => Vpn.Changed -= onChanged;
        set.Margin = check.Margin = new Padding(0, 0, Ui.S(10), Ui.S(4));
        row.Controls.Add(set);
        row.Controls.Add(check);
        row.Controls.Add(status);
        Refresh();
        card.SetContent(row);
        return card;
    }
}

internal sealed class VpnDialog : Form
{
    private readonly VpnConfig _c = Vpn.Config.Clone();
    private readonly RadioButton _off, _nord, _wg, _socks;
    private readonly Panel _nordPanel, _wgPanel, _socksPanel;
    private readonly TextBox _nordToken;
    private readonly ComboBox _nordCountry = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private string _nordConf = "";
    private readonly Label _wgFile, _result;
    private readonly TextBox _host, _port, _user, _pass;
    private readonly CheckBox _kill, _loc;
    private readonly FancyButton _import, _test, _save;
    private string _conf;
    private CancellationTokenSource? _cts;

    public VpnDialog()
    {
        Text = Program.AppName + " - VPN";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Ui.Card; ForeColor = Ui.Text;
        AutoScaleMode = AutoScaleMode.None;
        Font = Ui.F(9.75f);
        _conf = Vpn.Unprotect(_c.WgConf);
        int W = Ui.S(540), pad = Ui.S(20), y = Ui.S(16), cw = W - pad * 2;
        Label Lbl(string t, Color col, Font f, int h)
        {
            var l = new Label { Text = t, ForeColor = col, Font = f, AutoSize = false, Bounds = new Rectangle(pad, y, cw, h), BackColor = Ui.Card };
            Controls.Add(l); y += h;
            return l;
        }
        Lbl("VPN", Ui.Text, Ui.F(12f, FontStyle.Bold), Ui.S(30));
        Lbl(Lang.T("成個工具箱嘅連線都會經呢個 VPN；改完要重新開程式先生效。"), Ui.TextDim, Ui.F(9f), Ui.S(24));
        y += Ui.S(6);

        RadioButton Radio(string t)
        {
            var r = new RadioButton { Text = t, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(pad, y, cw, Ui.S(26)) };
            Controls.Add(r); y += Ui.S(28);
            return r;
        }
        _off = Radio(Lang.T("唔用 VPN"));
        _nord = Radio(Lang.T("NordVPN（一鍵連接，有加密）"));

        // ---- NordVPN ----
        _nordConf = Vpn.Unprotect(_c.NordConf);
        _nordPanel = new Panel { Bounds = new Rectangle(pad + Ui.S(24), y, cw - Ui.S(24), Ui.S(140)), BackColor = Ui.Card };
        {
            int nlw = Ui.S(96), nfw = _nordPanel.Width - nlw;
            _nordPanel.Controls.Add(new Label { Text = "Access token", ForeColor = Ui.TextDim, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(0, Ui.S(8), nlw, Ui.S(22)) });
            _nordToken = new TextBox { Text = Vpn.Unprotect(_c.NordToken), UseSystemPasswordChar = true };
            _nordToken.TextChanged += (_, _) => _nordConf = "";
            _nordPanel.Controls.Add(new InputHost(_nordToken, nfw) { Location = new Point(nlw, 0), Margin = new Padding(0) });
            _nordPanel.Controls.Add(new Label { Text = Lang.T("國家"), ForeColor = Ui.TextDim, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(0, Ui.S(46), nlw, Ui.S(22)) });
            _nordCountry.Items.Add(new NordOpt(0, Lang.T("自動（最快）")));
            if (_c.NordCountry > 0) _nordCountry.Items.Add(new NordOpt(_c.NordCountry, _c.NordCountryName.Length > 0 ? _c.NordCountryName : "#" + _c.NordCountry));
            _nordCountry.SelectedIndex = _nordCountry.Items.Count - 1;
            _nordCountry.SelectedIndexChanged += (_, _) => _nordConf = "";
            _nordPanel.Controls.Add(new InputHost(_nordCountry, Ui.S(240)) { Location = new Point(nlw, Ui.S(38)), Margin = new Padding(0) });
            var help = new Label
            {
                Text = Lang.T("喺 Nord 帳戶網站「NordVPN → 手動設定 → 產生新 token」攞一次 token 貼入嚟；揀國家之後撳「儲存並重新開啟」，會自動揀最快嘅伺服器。"),
                ForeColor = Ui.TextFaint, Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(0, Ui.S(78), _nordPanel.Width, Ui.S(38)), BackColor = Ui.Card
            };
            var link = new Label { Text = Lang.T("打開 Nord 帳戶網站 ↗"), ForeColor = Ui.Accent, BackColor = Ui.Card, Font = Ui.F(8.75f), AutoSize = true, Cursor = Cursors.Hand, Location = new Point(0, Ui.S(118)) };
            link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(Vpn.NordTokenPage) { UseShellExecute = true }); } catch { } };
            _nordPanel.Controls.AddRange(new Control[] { help, link });
        }
        Controls.Add(_nordPanel); y += _nordPanel.Height + Ui.S(4);
        _wg = Radio(Lang.T("WireGuard 設定檔（建議：有加密）"));

        // ---- WireGuard ----
        _wgPanel = new Panel { Bounds = new Rectangle(pad + Ui.S(24), y, cw - Ui.S(24), Ui.S(96)), BackColor = Ui.Card };
        _import = new FancyButton { Text = Lang.T("匯入 .conf 檔…"), Kind = BtnKind.Default, Font = Ui.F(9.5f) };
        _import.Bounds = new Rectangle(0, 0, Math.Max(Ui.S(130), _import.GetPreferredSize(Size.Empty).Width), Ui.S(32));
        _import.Click += (_, _) => ImportConf();
        _wgFile = new Label { AutoSize = false, Bounds = new Rectangle(_import.Right + Ui.S(10), Ui.S(7), _wgPanel.Width - _import.Right - Ui.S(10), Ui.S(22)), ForeColor = Ui.TextDim, BackColor = Ui.Card, AutoEllipsis = true };
        var wgHelp = new Label
        {
            Text = Lang.T("Surfshark：網頁「VPN → 手動設定 → 桌面或手機 → WireGuard」產生金鑰，揀地區再下載設定檔。NordVPN 用上面嘅一鍵連接。"),
            ForeColor = Ui.TextFaint, Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(0, Ui.S(40), _wgPanel.Width, Ui.S(52)), BackColor = Ui.Card
        };
        _wgPanel.Controls.AddRange(new Control[] { _import, _wgFile, wgHelp });
        Controls.Add(_wgPanel); y += _wgPanel.Height + Ui.S(4);

        _socks = Radio(Lang.T("SOCKS5 代理（冇加密，淨係換 IP）"));
        // ---- SOCKS5 ----
        _socksPanel = new Panel { Bounds = new Rectangle(pad + Ui.S(24), y, cw - Ui.S(24), Ui.S(150)), BackColor = Ui.Card };
        int sy = 0, lw = Ui.S(96), fw = _socksPanel.Width - lw;
        TextBox Field_(string label, string value, int width, bool pw = false)
        {
            _socksPanel.Controls.Add(new Label { Text = label, ForeColor = Ui.TextDim, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(0, sy + Ui.S(8), lw, Ui.S(22)) });
            var tb = new TextBox { Text = value, UseSystemPasswordChar = pw };
            var host = new InputHost(tb, width) { Location = new Point(lw, sy), Margin = new Padding(0) };
            _socksPanel.Controls.Add(host);
            sy += Ui.S(38);
            return tb;
        }
        _host = Field_(Lang.T("伺服器"), _c.Host, fw);
        _host.PlaceholderText = "nl.socks.nordhold.net";
        _port = Field_("Port", _c.Port.ToString(), Ui.S(100));
        _user = Field_(Lang.T("帳戶名"), _c.User, fw);
        _pass = Field_(Lang.T("密碼"), Vpn.Unprotect(_c.Pass), fw, true);
        Controls.Add(_socksPanel); y += _socksPanel.Height;
        var socksHelp = new Label
        {
            Text = Lang.T("帳戶名同密碼要用 VPN 網站「手動設定」入面嘅 service credentials，唔係你登入網站嘅密碼。"),
            ForeColor = Ui.TextFaint, Font = Ui.F(8.75f), AutoSize = false, Bounds = new Rectangle(pad + Ui.S(24), y, cw - Ui.S(24), Ui.S(36)), BackColor = Ui.Card
        };
        Controls.Add(socksHelp); y += Ui.S(42);

        _kill = new CheckBox { Text = Lang.T("斷線保護：VPN 唔通就封鎖所有連線（唔會漏真實 IP）"), Checked = _c.KillSwitch, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(pad, y, cw, Ui.S(26)) };
        Controls.Add(_kill); y += Ui.S(30);
        _loc = new CheckBox { Text = Lang.T("虛擬定位：內置網頁問位置時，答 VPN 所在地（唔會用你真實位置）"), Checked = _c.FakeLocation, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = false, Bounds = new Rectangle(pad, y, cw, Ui.S(26)) };
        Controls.Add(_loc); y += Ui.S(32);
        _result = Lbl("", Ui.TextDim, Ui.F(9f), Ui.S(40));
        y += Ui.S(4);

        _save = new FancyButton { Text = Lang.T("儲存並重新開啟"), Kind = BtnKind.Primary, Font = Ui.F(9.5f) };
        _save.Size = new Size(Math.Max(Ui.S(140), _save.GetPreferredSize(Size.Empty).Width), Ui.S(32));
        _save.Location = new Point(W - pad - _save.Width, y);
        _save.Click += (_, _) => SaveAndRestart();
        _test = new FancyButton { Text = Lang.T("測試連線"), Kind = BtnKind.Default, Font = Ui.F(9.5f) };
        _test.Size = new Size(Math.Max(Ui.S(100), _test.GetPreferredSize(Size.Empty).Width), Ui.S(32));
        _test.Location = new Point(_save.Left - Ui.S(8) - _test.Width, y);
        _test.Click += async (_, _) => await TestAsync();
        var cancel = new FancyButton { Text = Lang.T("取消"), Kind = BtnKind.Ghost, Font = Ui.F(9.5f), DialogResult = DialogResult.Cancel };
        cancel.Bounds = new Rectangle(pad, y, Ui.S(90), Ui.S(32));
        Controls.AddRange(new Control[] { _save, _test, cancel });
        CancelButton = cancel;
        ClientSize = new Size(W, y + Ui.S(32) + pad);

        (_c.Mode switch { VpnMode.WireGuard => _wg, VpnMode.Socks5 => _socks, VpnMode.Nord => _nord, _ => _off }).Checked = true;
        foreach (var r in new[] { _off, _nord, _wg, _socks }) r.CheckedChanged += (_, _) => Sync();
        HandleCreated += async (_, _) => await LoadCountriesAsync();
        Sync();
        ShowConfName();
        HandleCreated += (_, _) => DarkTheme.DarkTitleBar(this);
        FormClosed += (_, _) => _cts?.Cancel();
    }

    private VpnMode Mode => _nord.Checked ? VpnMode.Nord : _wg.Checked ? VpnMode.WireGuard : _socks.Checked ? VpnMode.Socks5 : VpnMode.Off;

    private sealed record NordOpt(int Id, string Name) { public override string ToString() => Name; }

    /// <summary>NordVPN 國家清單（唔使 token）。</summary>
    private async Task LoadCountriesAsync()
    {
        try
        {
            var list = await Vpn.NordCountriesAsync(CancellationToken.None);
            if (IsDisposed || list.Count == 0) return;
            int keep = (_nordCountry.SelectedItem as NordOpt)?.Id ?? 0;
            _nordCountry.BeginUpdate();
            _nordCountry.Items.Clear();
            _nordCountry.Items.Add(new NordOpt(0, Lang.T("自動（最快）")));
            foreach (var (id, name) in list) _nordCountry.Items.Add(new NordOpt(id, name));
            _nordCountry.SelectedItem = _nordCountry.Items.Cast<NordOpt>().FirstOrDefault(o => o.Id == keep) ?? _nordCountry.Items[0];
            _nordCountry.EndUpdate();
            _nordConf = Vpn.Unprotect(_c.NordConf);   // 揀返原本嘅國家唔算改咗
        }
        catch (Exception ex) { AppPaths.LogError("NordVPN 國家", ex); }
    }

    /// <summary>NordVPN：用 token 攞金鑰同揀伺服器（未攞或者改過 token / 國家先要攞）。</summary>
    private async Task<bool> PrepareNordAsync()
    {
        if (Mode != VpnMode.Nord || _nordConf.Length > 0) return true;
        _result.Text = Lang.T("連緊 NordVPN，揀緊最快嘅伺服器…"); _result.ForeColor = Ui.TextDim;
        try
        {
            var opt = _nordCountry.SelectedItem as NordOpt ?? new NordOpt(0, "");
            var (conf, server) = await Vpn.NordConfAsync(_nordToken.Text, opt.Id, CancellationToken.None);
            if (IsDisposed) return false;
            _nordConf = conf;
            _c.NordServer = server;
            _c.NordCountry = opt.Id;
            _c.NordCountryName = opt.Id > 0 ? opt.Name : "";
            _result.Text = Lang.T("伺服器：") + server;
            return true;
        }
        catch (Exception ex)
        {
            if (!IsDisposed) { _result.Text = Vpn.Short(ex); _result.ForeColor = Ui.Danger; }
            return false;
        }
    }

    private void Sync()
    {
        _nordPanel.Enabled = _nord.Checked;
        _wgPanel.Enabled = _wg.Checked;
        _socksPanel.Enabled = _socks.Checked;
        _kill.Enabled = _loc.Enabled = !_off.Checked;
        _test.Enabled = !_off.Checked;
        _result.Text = "";
    }

    private void ShowConfName()
    {
        if (_conf.Trim().Length == 0) { _wgFile.Text = Lang.T("未匯入"); _wgFile.ForeColor = Ui.TextFaint; return; }
        var problem = Vpn.WgCheck(_conf);
        _wgFile.Text = problem ?? (_c.WgName.Length > 0 ? _c.WgName + "  " : "") + Vpn.WgEndpoint(_conf);
        _wgFile.ForeColor = problem == null ? Ui.Text : Ui.Danger;
    }

    private void ImportConf()
    {
        using var ofd = new OpenFileDialog { Filter = Lang.T("WireGuard 設定檔") + " (*.conf)|*.conf|" + Lang.T("所有檔案") + " (*.*)|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var fi = new FileInfo(ofd.FileName);
            if (fi.Length > 64 * 1024) throw new VpnException(Lang.T("呢個唔似 WireGuard 設定檔"));
            var text = File.ReadAllText(ofd.FileName);
            if (Vpn.WgCheck(text) is { } p) throw new VpnException(p);
            _conf = text;
            _c.WgName = Path.GetFileNameWithoutExtension(ofd.FileName);
            ShowConfName();
            _result.Text = "";
        }
        catch (Exception ex)
        {
            _result.Text = ex.Message;
            _result.ForeColor = Ui.Danger;
        }
    }

    /// <summary>將畫面上嘅設定寫入 _c；唔啱回傳原因。</summary>
    private string? Collect()
    {
        _c.Mode = Mode;
        _c.KillSwitch = _kill.Checked;
        _c.FakeLocation = _loc.Checked;
        _c.WgConf = Vpn.Protect(_conf);
        _c.NordToken = Vpn.Protect(_nordToken.Text.Trim());
        _c.NordConf = Vpn.Protect(_nordConf);
        _c.Host = _host.Text.Trim();
        _c.User = _user.Text.Trim();
        _c.Pass = Vpn.Protect(_pass.Text);
        if (!int.TryParse(_port.Text.Trim(), out var port)) return Lang.T("Port 唔啱");
        _c.Port = port;
        return Vpn.Problem(_c);
    }

    /// <summary>WireGuard 元件未裝就問一問再下載。</summary>
    private async Task<bool> EnsureWgAsync()
    {
        if (!(Mode is VpnMode.WireGuard or VpnMode.Nord) || Vpn.WgReady) return true;
        if (MessageBox.Show(this, Lang.T("WireGuard 要下載一個細元件（wireproxy，開源，約 4 MB）。而家下載？"), Program.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        _cts = new CancellationTokenSource();
        try
        {
            await Vpn.InstallWgAsync(p => BeginInvoke(() =>
            {
                _result.Text = Lang.T("下載緊 WireGuard 元件…") + (p >= 0 ? $" {p:P0}" : "");
                _result.ForeColor = Ui.TextDim;
            }), _cts.Token);
            return true;
        }
        catch (Exception ex)
        {
            if (!IsDisposed) { _result.Text = Lang.T("下載失敗：") + Vpn.Short(ex); _result.ForeColor = Ui.Danger; }
            return false;
        }
    }

    private async Task TestAsync()
    {
        _test.Enabled = _save.Enabled = false;
        try
        {
            if (!await PrepareNordAsync()) return;
            if (Collect() is { } p) { _result.Text = p; _result.ForeColor = Ui.Danger; return; }
            if (!await EnsureWgAsync()) return;
            _result.Text = Lang.T("測試緊…"); _result.ForeColor = Ui.TextDim;
            _cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var (ip, where) = await Vpn.TestAsync(_c, _cts.Token);
            if (IsDisposed) return;
            _result.Text = Lang.T("成功：經 VPN 出去嘅 IP 係") + " " + ip + (where.Length > 0 ? "（" + where + "）" : "");
            _result.ForeColor = Ui.Success;
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _result.Text = Lang.T("測試失敗：") + Vpn.Short(ex);
            _result.ForeColor = Ui.Danger;
        }
        finally
        {
            if (!IsDisposed) { _test.Enabled = Mode != VpnMode.Off; _save.Enabled = true; }
        }
    }

    private async void SaveAndRestart()
    {
        _save.Enabled = false;
        if (!await PrepareNordAsync()) { if (!IsDisposed) _save.Enabled = true; return; }
        if (IsDisposed) return;
        if (Mode != VpnMode.Off && Collect() is { } p) { _result.Text = p; _result.ForeColor = Ui.Danger; _save.Enabled = true; return; }
        if (Mode == VpnMode.Off) Collect();
        bool ok = await EnsureWgAsync();
        if (IsDisposed) return;
        _save.Enabled = true;
        if (!ok) return;
        Vpn.Save(_c);
        if (MessageBox.Show(this, Lang.T("VPN 設定已儲存，要重新開程式先生效，運行中嘅腳本會停止。而家重新開？"), Program.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { DialogResult = DialogResult.OK; return; }
        DialogResult = DialogResult.OK;
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" });
        }
        catch (Exception ex) { AppPaths.LogError("重新啟動", ex); }
        Application.Exit();
    }
}
