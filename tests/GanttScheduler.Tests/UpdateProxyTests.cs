using System.Net;
using GanttScheduler.Services;
using Microsoft.Extensions.Configuration;

namespace GanttScheduler.Tests;

public class UpdateProxyTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] items) =>
        new ConfigurationBuilder().AddInMemoryCollection(items.ToDictionary(i => i.Key, i => i.Value)).Build();

    [Fact]
    public void 주소가_비어_있으면_시스템_프록시다()
    {
        Assert.Null(UpdateProxy.From(Config()));
        Assert.Null(UpdateProxy.From(Config(("Update:Proxy:Address", "  "))));
    }

    [Fact]
    public void 주소만_적으면_Windows_로그인으로_인증한다()
    {
        var p = UpdateProxy.From(Config(("Update:Proxy:Address", "proxy.corp:8080")))!;
        Assert.Equal(new Uri("http://proxy.corp:8080"), p.Address);
        Assert.Null(p.User);
        Assert.Contains("Windows 로그인", p.Describe);
        var web = (WebProxy)p.ToWebProxy();
        Assert.Same(CredentialCache.DefaultCredentials, web.Credentials);
        Assert.True(web.BypassProxyOnLocal);
        Assert.Equal(new Uri("http://proxy.corp:8080"), web.GetProxy(new Uri("https://github.com/x")));
    }

    [Fact]
    public void 계정을_적으면_그_계정으로_인증하고_비밀번호는_보이지_않는다()
    {
        var p = UpdateProxy.From(Config(("Update:Proxy:Address", "http://proxy.corp:3128"), ("Update:Proxy:User", "svc"), ("Update:Proxy:Password", "비밀")))!;
        var cred = Assert.IsType<NetworkCredential>(((WebProxy)p.ToWebProxy()).Credentials);
        Assert.Equal(("svc", "비밀"), (cred.UserName, cred.Password));
        Assert.Contains("svc", p.Describe);
        Assert.DoesNotContain("비밀", p.Describe);
    }

    [Fact]
    public void 잘못된_주소는_시작할_때_거절한다()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => UpdateProxy.From(Config(("Update:Proxy:Address", "ftp://x:1"))));
        Assert.Contains("Update:Proxy:Address", ex.Message);
        Assert.Throws<InvalidOperationException>(() => UpdateProxy.From(Config(("Update:Proxy:Address", "::not a url::"))));
    }

    [Fact]
    public void 설정한_프록시가_HTTP_처리기에_들어간다()
    {
        var proxy = UpdateProxy.From(Config(("Update:Proxy:Address", "http://proxy.corp:8080")));
        var src = new UpdateSource("github:a/b", new AppBuild(new Version(0, 1, 0), null, "release", "S1"), null, null, proxy);
        Assert.Equal("http://proxy.corp:8080 (Windows 로그인 인증)", src.Proxy!.Describe);
    }

    // ── 프록시를 고르는 순서 (UpdateRoute) ──────────────────────────────
    private static readonly Uri GitHub = new("https://github.com/");

    private static byte[] WinHttp(int flags, string proxy, string bypass)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0x18); w.Write(7); w.Write(flags);
        w.Write(proxy.Length); w.Write(System.Text.Encoding.ASCII.GetBytes(proxy));
        w.Write(bypass.Length); w.Write(System.Text.Encoding.ASCII.GetBytes(bypass));
        return ms.ToArray();
    }

    private sealed class NoProxy : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => null;
        public bool IsBypassed(Uri host) => true;
    }

    [Fact]
    public void 설정이_있으면_설정한_프록시를_쓴다()
    {
        var cfg = UpdateProxy.From(Config(("Update:Proxy:Address", "proxy.corp:8080")));
        var r = UpdateRoute.Resolve(cfg, new NoProxy(), WinHttp(3, "other:1", ""), GitHub);
        Assert.Contains("설정 Update:Proxy", r.Describe);
        Assert.Equal(new Uri("http://proxy.corp:8080"), r.Proxy!.GetProxy(GitHub));
        Assert.False(r.Direct);
    }

    [Fact]
    public void 서비스_계정처럼_시스템_프록시가_없으면_서버_공용_WinHTTP_프록시를_쓴다()
    {
        var r = UpdateRoute.Resolve(null, new NoProxy(), WinHttp(3, "proxy.corp:3128", "<local>;*.corp"), GitHub);
        Assert.Contains("WinHTTP", r.Describe);
        Assert.Equal(new Uri("http://proxy.corp:3128"), r.Proxy!.GetProxy(GitHub));
        Assert.True(r.Proxy.IsBypassed(new Uri("http://files.corp/")));
        Assert.False(r.Proxy.IsBypassed(GitHub));
        Assert.Same(CredentialCache.DefaultCredentials, r.Proxy.Credentials);
    }

    [Fact]
    public void WinHTTP_가_직접_연결이면_직접_연결이라고_알린다()
    {
        // netsh winhttp reset proxy 의 값
        var reset = Convert.FromHexString("1800000000000000010000000000000000000000");
        var r = UpdateRoute.Resolve(null, new NoProxy(), reset, GitHub);
        Assert.True(r.Direct);
        Assert.Null(r.Proxy);
        Assert.Contains("직접 연결", r.Describe);
        Assert.True(UpdateRoute.Resolve(null, new NoProxy(), null, GitHub).Direct);
    }

    [Fact]
    public void WinHTTP_프로토콜별_목록에서는_https_프록시를_고른다()
    {
        Assert.Equal(new Uri("http://b:443"), WinHttpProxy.Parse(WinHttp(3, "http=a:80;https=b:443", ""))!.Address);
        Assert.Equal(new Uri("http://a:80"), WinHttpProxy.Parse(WinHttp(3, "http=a:80", ""))!.Address);
        Assert.Null(WinHttpProxy.Parse(new byte[] { 1, 2, 3 }));
        Assert.Null(WinHttpProxy.Parse(WinHttp(3, "proxy.corp:8080", "")[..20]));   // 프록시 문자열이 잘리면 없는 것으로
    }

    [Fact]
    public void 사용자_시스템_프록시가_있으면_그것을_쓴다()
    {
        var r = UpdateRoute.Resolve(null, new WebProxy("http://sys.corp:8080"), WinHttp(3, "other:1", ""), GitHub);
        Assert.Contains("시스템 프록시 http://sys.corp:8080", r.Describe);
        Assert.Null(r.Proxy);   // 처리기의 기본값(시스템 프록시)을 그대로 쓴다
    }
}
