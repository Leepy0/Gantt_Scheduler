using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace GanttScheduler.Services;

// ── 업데이트 확인·받기의 연결 경로와 실패 설명 ─────────────────────────────
// ASH 는 로그인한 사용자의 PC 에서 돌아 그 사람의 프록시 설정·Windows 자격 증명을 그대로 쓴다.
// 이 서버는 Windows 서비스 전용 계정(NT SERVICE\…)으로 돌기 때문에 .NET 의 "시스템 프록시"(그 계정의 사용자 설정)가 비어 있어
// 사내망에서는 프록시 없이 직접 나가다 막힌다. 그래서 프록시를 고르는 순서를 정해 두고, 실패하면 어느 주소에서 왜 막혔는지 그대로 보여 준다.

// 받아 오는 중 연결 단계에서 실패했다 — 어느 주소였는지 함께 들고 다닌다 (화면에 호스트를 보여 원인을 좁히기 위해)
public sealed class UpdateConnectionException : Exception
{
    public UpdateConnectionException(string url, HttpRequestException inner) : base(inner.Message, inner) => Url = url;
    public string Url { get; }
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : Url;
    public HttpRequestException Http => (HttpRequestException)InnerException!;
}

// 업데이트 요청이 실제로 거칠 프록시와, 화면·진단에 보일 설명
public sealed record UpdateRoute(IWebProxy? Proxy, string Describe, bool Direct)
{
    // github.com 과 zip 이 넘어가는 주소. 방화벽·프록시 허용 목록 안내에 쓴다
    public const string GitHubHosts = "github.com, release-assets.githubusercontent.com, objects.githubusercontent.com";

    // 고르는 순서: 설정(Update:Proxy) → 이 계정의 시스템 프록시 → 서버 공용 WinHTTP 프록시(netsh winhttp) → 직접 연결
    // WinHTTP 설정은 서비스 계정도 읽을 수 있는 컴퓨터 단위 값이라, 관리자가 `netsh winhttp set proxy` 나
    // `netsh winhttp import proxy source=ie` 로 넣어 두면 따로 적지 않아도 된다
    public static UpdateRoute Resolve(UpdateProxy? configured, IWebProxy system, byte[]? winHttpSettings, Uri probe)
    {
        if (configured != null) return new(configured.ToWebProxy(), "설정 Update:Proxy " + configured.Describe, false);
        if (ProxyOf(system, probe) is { } sys) return new(null, $"시스템 프록시 {sys.Scheme}://{sys.Authority}", false);
        if (WinHttpProxy.Parse(winHttpSettings) is { } win)
            return new(win.ToWebProxy(), $"서버 공용 WinHTTP 프록시 {win.Address.Scheme}://{win.Address.Authority} (netsh winhttp, Windows 로그인 인증)", false);
        return new(null, "없음 — 직접 연결", true);
    }

    public static UpdateRoute ForServer(UpdateProxy? configured, Uri probe)
    {
        byte[]? win = null;
        // 설정이 있으면 레지스트리를 볼 필요가 없다
        if (configured == null && ProxyOf(HttpClient.DefaultProxy, probe) == null) win = WinHttpProxy.ReadMachine();
        return Resolve(configured, HttpClient.DefaultProxy, win, probe);
    }

    private static Uri? ProxyOf(IWebProxy p, Uri probe)
    {
        try
        {
            if (p.IsBypassed(probe)) return null;
            var u = p.GetProxy(probe);
            return u == null || u == probe ? null : u;
        }
        catch (Exception) { return null; }   // 자동 구성 스크립트 오류 등 — 직접 연결로 본다
    }
}

// Windows 의 컴퓨터 단위 WinHTTP 프록시 (HKLM\…\Internet Settings\Connections\WinHttpSettings)
// 형식: DWORD 크기, DWORD 일련번호, DWORD 플래그(2 = 프록시 사용), DWORD 길이 + 프록시 문자열, DWORD 길이 + 예외 목록
public sealed record WinHttpProxy(Uri Address, string[] Bypass)
{
    private const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings\Connections";

    public static byte[]? ReadMachine()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key);
            return k?.GetValue("WinHttpSettings") as byte[];
        }
        catch (Exception) { return null; }   // 읽을 수 없으면 없는 것으로 본다
    }

    public static WinHttpProxy? Parse(byte[]? b)
    {
        if (b == null || b.Length < 16) return null;
        try
        {
            var flags = BitConverter.ToInt32(b, 8);
            if ((flags & 2) == 0) return null;
            var pos = 12;
            var proxy = ReadString(b, ref pos);
            var bypass = pos + 4 <= b.Length ? ReadString(b, ref pos) : "";
            var address = PickHttps(proxy);
            if (address == null) return null;
            return new WinHttpProxy(address, bypass.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        catch (ArgumentException) { return null; }
    }

    private static string ReadString(byte[] b, ref int pos)
    {
        var len = BitConverter.ToInt32(b, pos);
        pos += 4;
        if (len < 0 || pos + len > b.Length) throw new ArgumentException("WinHttpSettings 길이가 맞지 않습니다.");
        var s = Encoding.ASCII.GetString(b, pos, len);
        pos += len;
        return s;
    }

    // "proxy:8080" 또는 "http=a:80;https=b:443" — github.com 은 https 이므로 https= 를 먼저, 없으면 이름 없는 항목, 그다음 http=
    private static Uri? PickHttps(string list)
    {
        var items = list.Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        string? Of(string scheme) => items.FirstOrDefault(i => i.StartsWith(scheme + "=", StringComparison.OrdinalIgnoreCase))?[(scheme.Length + 1)..];
        var pick = Of("https") ?? items.FirstOrDefault(i => !i.Contains('=')) ?? Of("http");
        if (string.IsNullOrWhiteSpace(pick)) return null;
        if (!pick.Contains("://")) pick = "http://" + pick;
        return Uri.TryCreate(pick, UriKind.Absolute, out var u) ? u : null;
    }

    public IWebProxy ToWebProxy() => new WebProxy(Address)
    {
        BypassProxyOnLocal = Bypass.Contains("<local>", StringComparer.OrdinalIgnoreCase),
        // WinHTTP 예외는 와일드카드(*.corp), WebProxy 는 정규식이다
        BypassList = Bypass.Where(x => !x.Equals("<local>", StringComparison.OrdinalIgnoreCase))
            .Select(x => "^" + Regex.Escape(x).Replace(@"\*", ".*") + "$").ToArray(),
        Credentials = CredentialCache.DefaultCredentials,
    };
}

// 확인·받기 실패를 사람이 고칠 수 있는 말로 바꾼다. 모두 "연결 실패" 한 줄로 뭉뚱그리면 DNS·프록시·인증서 중 무엇인지 알 수 없다
public static class UpdateFailure
{
    private const string Upload = " 안 되면 배포 파일(zip)을 직접 올려 적용할 수 있습니다.";

    public static (string Message, string Fix) Explain(Exception ex, string host, UpdateRoute route)
    {
        var via = $" (프록시: {route.Describe})";
        var setProxy = route.Direct
            ? "서버가 프록시 없이 직접 나가고 있습니다. 사내망이면 설정 Update:Proxy:Address 에 사내 프록시를 적거나, 서버에서 `netsh winhttp import proxy source=ie` 로 공용 프록시를 넣어 주세요."
            : "프록시 주소가 맞는지, 그 프록시가 " + UpdateRoute.GitHubHosts + " 를 허용하는지 확인하세요.";
        switch (ex)
        {
            case UpdateException u:
                return (u.Message, u.Fix);
            case UpdateConnectionException c:
            {
                var h = c.Http;
                host = c.Host;
                if (h.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                    return ($"프록시가 인증을 거절했습니다 (407, {host}){via}.",
                        "서비스 계정은 서버 컴퓨터 계정으로 인증돼 거절되는 경우가 많습니다. 설정 Update:Proxy:User·Password 에 프록시 계정을 적어 주세요." + Upload);
                if (h.StatusCode is { } code)
                    return ($"{host} 가 요청을 거절했습니다 ({(int)code}){via}.",
                        "방화벽·프록시 허용 목록에 " + UpdateRoute.GitHubHosts + " 가 있는지 확인하세요." + Upload);
                return h.HttpRequestError switch
                {
                    HttpRequestError.NameResolutionError => ($"{host} 주소를 찾지 못했습니다 (DNS){via}.", setProxy + Upload),
                    HttpRequestError.SecureConnectionError => ($"{host} 와 보안 연결(TLS)을 맺지 못했습니다{via}: {Inner(h)}",
                        "사내 프록시가 HTTPS 를 검사하면 회사 루트 인증서를 서버의 '로컬 컴퓨터' 인증서 저장소(신뢰할 수 있는 루트 인증 기관)에 넣어야 합니다." + Upload),
                    HttpRequestError.ProxyTunnelError => ($"프록시를 거쳐 {host} 로 연결하지 못했습니다{via}: {Inner(h)}",
                        "프록시 주소와 허용 목록(" + UpdateRoute.GitHubHosts + ")을 확인하세요." + Upload),
                    _ => ($"{host} 에 연결하지 못했습니다{via}: {Inner(h)}", setProxy + Upload),
                };
            }
            case OperationCanceledException:
                return ($"{host} 가 응답하지 않습니다{via}.", setProxy + Upload);
            case HttpRequestException h2:
                return ($"{host} 에 연결하지 못했습니다{via}: {Inner(h2)}", setProxy + Upload);
            default:
                return ("업데이트를 처리하지 못했습니다: " + ex.Message, "잠시 후 다시 시도하세요.");
        }
    }

    // 가장 안쪽 원인 (소켓 오류·인증서 오류 문구가 여기에 있다)
    private static string Inner(Exception e)
    {
        while (e.InnerException != null) e = e.InnerException;
        return e.Message;
    }
}
