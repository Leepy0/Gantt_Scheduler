using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Tests;

// 공개 읽기 API(/api/projects·/api/groups)와 명세 화면(/api/docs): 이름 등록 없이 읽고, 다른 출처에서 부를 수 있고,
// 임베드 주소를 절대 주소로 준다. 사용자 주소(/api/unread)는 그대로 막힌다
public partial class HttpTests
{
    [Fact]
    public async Task 공개_API는_등록_없이_과제와_프로젝트를_읽고_임베드_주소를_준다()
    {
        using var fresh = new AppFactory();
        var client = fresh.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        int users;
        using (var db = fresh.Db.Open()) users = await db.Users.CountAsync();

        var res = await client.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("*", res.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("no-store", res.Headers.CacheControl?.ToString());
        var text = await res.Content.ReadAsStringAsync();
        // 한글은 \uXXXX 로 바꾸지 않는다
        Assert.Contains("본사 물류 자동화", text);
        var list = JsonDocument.Parse(text).RootElement;
        var items = list.GetProperty("items");
        Assert.Equal(list.GetProperty("count").GetInt32(), items.GetArrayLength());
        Assert.True(items.GetArrayLength() > 0);

        var grouped = items.EnumerateArray().First(p => p.GetProperty("group").ValueKind == JsonValueKind.Object);
        var id = grouped.GetProperty("id").GetInt32();
        foreach (var key in new[] { "title", "corporation", "category", "owner", "state", "stateLabel", "progress", "startDate", "updatedAt", "url" })
            Assert.True(grouped.TryGetProperty(key, out _), key);
        Assert.Equal($"http://localhost/Embed/Gantt?project={id}", grouped.GetProperty("embed").GetProperty("gantt").GetProperty("url").GetString());
        Assert.Equal($"http://localhost/Embed/Schedule?project={id}", grouped.GetProperty("embed").GetProperty("schedule").GetProperty("url").GetString());
        var tag = grouped.GetProperty("embed").GetProperty("gantt").GetProperty("tag").GetString()!;
        Assert.StartsWith($"<iframe src=\"http://localhost/Embed/Gantt?project={id}\"", tag);
        Assert.Contains("var o=\"http://localhost\"", tag);
        Assert.Contains($"title=\"{grouped.GetProperty("title").GetString()} · 프로젝트 일정\"", tag);
        // 태그 글자를 \uXXXX 로 바꾸지 않는다(받는 쪽이 눈으로 확인·복사하기 쉽게)
        Assert.Contains("<iframe src=", text);
        Assert.Equal("본사 물류 자동화", grouped.GetProperty("group").GetProperty("name").GetString());
        // 종료일 한 칸: 끝나지 않은 과제는 목표 종료
        if (grouped.GetProperty("closedOn").ValueKind == JsonValueKind.Null)
            Assert.Equal(grouped.GetProperty("targetEnd").ToString(), grouped.GetProperty("endDate").ToString());

        // 하나 읽기 · 없는 번호 404(JSON 본문 — 오류 화면 HTML 이 아니다)
        var one = JsonDocument.Parse(await client.GetStringAsync($"/api/projects/{id}")).RootElement;
        Assert.Equal(id, one.GetProperty("id").GetInt32());
        var missing = await client.GetAsync("/api/projects/999999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.False(JsonDocument.Parse(await missing.Content.ReadAsStringAsync()).RootElement.GetProperty("ok").GetBoolean());

        // 조건: 상태 · 검색 · 프로젝트, 모르는 상태는 400
        var open = JsonDocument.Parse(await client.GetStringAsync("/api/projects?state=open")).RootElement.GetProperty("items");
        Assert.All(open.EnumerateArray(), p => Assert.Contains(p.GetProperty("state").GetString(), new[] { "active", "hold" }));
        var delayed = JsonDocument.Parse(await client.GetStringAsync("/api/projects?state=delayed")).RootElement.GetProperty("items");
        Assert.All(delayed.EnumerateArray(), p => Assert.True(p.GetProperty("delayed").GetBoolean()));
        var search = JsonDocument.Parse(await client.GetStringAsync("/api/projects?q=" + Uri.EscapeDataString("미주 A제품 AGV"))).RootElement.GetProperty("items");
        Assert.Equal("미주 A제품 AGV 도입 검토", search.EnumerateArray().Single().GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/projects?state=nope")).StatusCode);

        // 프로젝트: 묶인 과제와 프로젝트 임베드 주소
        var groups = JsonDocument.Parse(await client.GetStringAsync("/api/groups")).RootElement.GetProperty("items");
        var g = groups.EnumerateArray().Single(x => x.GetProperty("name").GetString() == "본사 물류 자동화");
        var gid = g.GetProperty("id").GetInt32();
        Assert.Equal($"http://localhost/Embed/Group?group={gid}", g.GetProperty("embed").GetProperty("group").GetProperty("url").GetString());
        Assert.Contains(g.GetProperty("projects").EnumerateArray(), p => p.GetProperty("id").GetInt32() == id);
        Assert.Equal(g.GetProperty("counts").GetProperty("total").GetInt32(), g.GetProperty("projects").GetArrayLength());
        var members = JsonDocument.Parse(await client.GetStringAsync($"/api/projects?group={gid}")).RootElement.GetProperty("items");
        Assert.Equal(g.GetProperty("projects").GetArrayLength(), members.GetArrayLength());
        Assert.Equal(gid, JsonDocument.Parse(await client.GetStringAsync($"/api/groups/{gid}")).RootElement.GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/groups/999999")).StatusCode);

        // 다른 출처의 사전 요청(사설망 접근 포함)
        var pre = new HttpRequestMessage(HttpMethod.Options, "/api/projects");
        pre.Headers.Add("Origin", "http://weekly.example.local");
        pre.Headers.Add("Access-Control-Request-Method", "GET");
        pre.Headers.Add("Access-Control-Request-Private-Network", "true");
        var preRes = await client.SendAsync(pre);
        Assert.Equal(HttpStatusCode.NoContent, preRes.StatusCode);
        Assert.Equal("*", preRes.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", preRes.Headers.GetValues("Access-Control-Allow-Private-Network").Single());

        // 명세 화면도 등록 없이 열리고 지금 데이터의 응답 예를 보인다
        var docs = await client.GetAsync("/api/docs");
        Assert.Equal(HttpStatusCode.OK, docs.StatusCode);
        var html = WebUtility.HtmlDecode(await docs.Content.ReadAsStringAsync());
        Assert.Contains("API 명세", html);
        Assert.Contains("http://localhost/api/projects", html);
        Assert.Contains("id=\"api-sample-project\"", html);
        Assert.Contains("id=\"api-sample-group\"", html);

        // 사용자 주소는 그대로 막히고, 읽기만으로 사용자가 생기지 않는다
        var unread = new HttpRequestMessage(HttpMethod.Get, "/api/unread");
        unread.Headers.Add("Accept", "application/json");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(unread)).StatusCode);
        using (var db = fresh.Db.Open()) Assert.Equal(users, await db.Users.CountAsync());
    }
}
