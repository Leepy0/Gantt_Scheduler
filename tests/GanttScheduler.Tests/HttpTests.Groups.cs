using System.Net;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Tests;

// 프로젝트 화면: 목록·상세가 열리고, 폼으로 만들고 과제를 넣고 뺀다
public partial class HttpTests
{
    [Fact]
    public async Task 프로젝트_화면에서_만들고_과제를_넣고_뺀다()
    {
        var client = await RegisteredClientAsync();
        var list = await client.GetAsync("/Groups");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var html = await list.Content.ReadAsStringAsync();
        Assert.Contains("본사 물류 자동화", html);        // 견본 데이터의 프로젝트

        var created = await client.PostAsync("/Groups", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "HTTP 묶음", ["Owner"] = "", ["TargetDate"] = DateTime.Today.AddDays(90).ToString("yyyy-MM-dd"),
            ["__RequestVerificationToken"] = TokenOf(html),
        }));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var at = created.Headers.Location!.OriginalString;
        Assert.Contains("/Groups/Detail", at);

        var detail = await client.GetAsync(at);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var page = await detail.Content.ReadAsStringAsync();
        Assert.Contains("묶인 과제 없음", page);
        Assert.Contains("id=\"members-dlg\"", page);    // 과제 넣기·빼기 창

        int pid, gid;
        using (var db = _factory.Db.Open())
        {
            gid = await db.ProjectGroups.Where(g => g.Name == "HTTP 묶음").Select(g => g.Id).SingleAsync();
            pid = await db.Projects.Where(p => p.GroupId == null && p.DeletedAt == null).OrderBy(p => p.Id).Select(p => p.Id).FirstAsync();
        }
        var add = await client.PostAsync($"/Groups/Detail?id={gid}&handler=Add", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ProjectId"] = pid.ToString(), ["__RequestVerificationToken"] = TokenOf(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
        page = await client.GetStringAsync($"/Groups/Detail?id={gid}");
        Assert.Contains($"data-member=\"{pid}\"", page);
        Assert.Contains("id=\"gantt\"", page);
        // 과제 넣기·빼기 창: 체크를 푼(Keep 에 없는) 과제는 빠지고 Add 의 과제는 들어간다 — 뺐다가 다시 넣는다
        var members = await client.PostAsync($"/Groups/Detail?id={gid}&handler=Members", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenOf(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, members.StatusCode);
        page = await client.GetStringAsync($"/Groups/Detail?id={gid}");
        Assert.DoesNotContain($"data-member=\"{pid}\"", page);
        members = await client.PostAsync($"/Groups/Detail?id={gid}&handler=Members", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Add"] = pid.ToString(), ["__RequestVerificationToken"] = TokenOf(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, members.StatusCode);
        page = await client.GetStringAsync($"/Groups/Detail?id={gid}");
        Assert.Contains($"data-member=\"{pid}\"", page);
        // 과제 상세 머리에 프로젝트 링크
        Assert.Contains("id=\"p-group\"", await client.GetStringAsync($"/Projects/Detail?id={pid}"));

        // 이미 다른 프로젝트의 과제는 화면에 이유를 보인다(500 이 아니라)
        using (var db = _factory.Db.Open())
        {
            var other = await db.ProjectGroups.Where(g => g.Name == "본사 물류 자동화").Select(g => g.Id).SingleAsync();
            var bad = await client.PostAsync($"/Groups/Detail?id={other}&handler=Add", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["ProjectId"] = pid.ToString(), ["__RequestVerificationToken"] = TokenOf(page),
            }));
            Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
            // 서버 문구는 Razor 가 문자 참조로 적는다 — 풀어서 본다
            Assert.Contains("이미 다른 프로젝트", WebUtility.HtmlDecode(await bad.Content.ReadAsStringAsync()));
        }

        var remove = await client.PostAsync($"/Groups/Detail?id={gid}&handler=Remove", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ProjectId"] = pid.ToString(), ["__RequestVerificationToken"] = TokenOf(page),
        }));
        Assert.Equal(HttpStatusCode.Redirect, remove.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Groups/Detail?id=999999")).StatusCode);
    }
}

public partial class HttpTests
{
    [Fact]
    public async Task 프로젝트_임베드는_등록_없이_열리고_과제_줄과_완료_목표선을_보인다()
    {
        // 이름 등록 없는 클라이언트 — 다른 사이트의 iframe 에서 여는 것과 같다
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        int gid;
        using (var db = _factory.Db.Open())
            gid = await db.ProjectGroups.Where(g => g.Name == "본사 물류 자동화").Select(g => g.Id).SingleAsync();
        var res = await client.GetAsync($"/Embed/Group?group={gid}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("frame-ancestors", res.Headers.GetValues("Content-Security-Policy").Single());
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains("본사 물류 자동화", html);
        Assert.Contains("eg-name is-project", html);
        Assert.Contains("본사 A제품 3라인 AGV 도입", html);
        Assert.Contains("class=\"eg-goal\"", html);
        Assert.Contains("data-stamp-url=\"/Embed/Group?handler=Stamp\"", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Embed/Group?handler=Stamp")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Embed/Group?group=999999")).StatusCode);
        // 과제 번호(?project=)로는 프로젝트를 찾지 않는다 — 두 임베드의 번호가 섞이지 않게
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Embed/Group?project={gid}")).StatusCode);
    }
}
