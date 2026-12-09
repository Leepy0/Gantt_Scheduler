using System.Net;
using GanttScheduler.Data;
using GanttScheduler.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GanttScheduler.Tests;

// 임베드 화면: 이름 등록 없이 열리고, 설정한 출처만 iframe 에 넣을 수 있고, 이번 주 변경을 보인다
public partial class HttpTests
{
    [Fact]
    public async Task 임베드_화면은_등록_없이_열리고_설정한_출처만_넣을_수_있다()
    {
        using var fresh = new AppFactory(new() { ["Embed:FrameAncestors:0"] = "https://weekly.example.local" });
        var client = fresh.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        int users, projectId;
        string reasonShown;
        using (var db = fresh.Db.Open())
        {
            users = await db.Users.CountAsync();
            projectId = await db.Projects.OrderBy(p => p.Id).Select(p => p.Id).FirstAsync();
        }
        // 이번 주 변경이 하나 있게 (서비스가 남기는 문구 그대로)
        using (var scope = fresh.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            var work = await db.WorkItems.Include(w => w.Stage).Where(w => w.Stage!.ProjectId == projectId).OrderBy(w => w.Id).FirstAsync();
            var code = await db.DelayReasons.OrderBy(r => r.Id).FirstOrDefaultAsync();
            reasonShown = code == null ? "입고 2일 늦음" : $"{code.Name} · 입고 2일 늦음";
            db.Activities.Add(new Activity
            {
                ProjectId = projectId, StageId = work.StageId, WorkItemId = work.Id, Type = ActivityType.WorkPlanChanged,
                Text = $"[{work.Title}] 목표 일정 2026-12-01~2026-12-10 → 2026-12-01~2026-12-12",
                OldValue = "2026-12-01~2026-12-10", NewValue = "2026-12-01~2026-12-12",
                Reason = "입고 2일 늦음", ReasonCode = code?.Id,
                UserId = await db.Users.Select(u => u.Id).FirstAsync(), At = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var gantt = await client.GetAsync($"/Embed/Gantt?project={projectId}");
        Assert.Equal(HttpStatusCode.OK, gantt.StatusCode);
        Assert.Equal("frame-ancestors 'self' https://weekly.example.local", gantt.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(gantt.Headers.Contains("X-Frame-Options"));
        var html = WebUtility.HtmlDecode(await gantt.Content.ReadAsStringAsync());
        Assert.Contains("data-embed-gantt", html);
        Assert.Contains("이번 주 변경", html);
        Assert.Contains(": 종료 12/10 → 12/12", html);
        // 바꿀 때 남긴 사유(분류 · 내용)가 항목 뒤에 붙는다
        Assert.Contains($"종료 12/10 → 12/12<span class=\"eg-reason\"> — 사유: {reasonShown}</span>", html);
        // 이번 주 변경은 접힌 채(open 없음)로 내려가고 제목 줄에 건수가 보인다 — 펼침은 embed.js 가 기억한 값으로 연다
        Assert.Contains("<details class=\"eg-changes\" data-eg-changes>", html);
        Assert.Matches(@"eg-count num"">\d+건", html);
        Assert.Contains("eg-bar", html);
        // 간략히·자세히(기본 간략히)와 단계별 작업 접기: 단계 줄마다 자리(이전·진행·다음 — 그 밖은 빈 값), 작업 줄은 속한 단계 번호
        Assert.Contains("data-eg-mode data-default=\"brief\"", html);
        Assert.Contains("data-eg-sfold-all", html);
        Assert.Contains("data-eg-role=\"진행\"", html);
        Assert.Matches(@"data-eg-sw=""\d+""", html);
        // 이름 옆 일정: 목표 "~yy.MM.dd"(연하게), 완료했으면 실적 완료일(진하게)
        Assert.Matches(@"<span class=""eg-target""[^>]*>~\d{2}\.\d{2}\.\d{2}</span>", html);
        Assert.Contains("data-eg-mode data-default=\"full\"", WebUtility.HtmlDecode(await client.GetStringAsync($"/Embed/Gantt?project={projectId}&view=full")));
        // 날짜 줄의 월요일 글자에 ISO 주차
        Assert.Matches(@"\d{2}/\d{2} \(W\d{2}\)", html);
        // 바뀐 막대에 테두리를 두르지 않는다(범례에도 없다)
        Assert.DoesNotMatch(@"class=""eg-bar[^""]*changed", html);
        Assert.DoesNotContain("sw-changed", html);
        Assert.Contains($"href=\"/Projects/Detail?id={projectId}\" target=\"_blank\"", html);
        // 메뉴·사용자 이름이 없는 화면
        Assert.DoesNotContain("사용자 바꾸기", html);

        var schedule = await client.GetAsync($"/Embed/Schedule?project={projectId}");
        Assert.Equal(HttpStatusCode.OK, schedule.StatusCode);
        html = WebUtility.HtmlDecode(await schedule.Content.ReadAsStringAsync());
        Assert.Contains("data-embed-schedule", html);
        Assert.Contains("계획 일정", html);
        Assert.Contains("완료 일자", html);
        Assert.Contains("t-done", html);

        // 없는 과제는 404, 확인값은 상황판과 같은 데이터 버전
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Embed/Gantt?project=999999")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Embed/Schedule")).StatusCode);
        var stamp = await client.GetStringAsync("/Embed/Gantt?handler=Stamp");
        Assert.Contains("\"stamp\"", stamp);

        // 사용자를 만들지 않고, 다른 화면은 여전히 SAMEORIGIN·이름 등록
        using (var db = fresh.Db.Open()) Assert.Equal(users, await db.Users.CountAsync());
        var other = await client.GetAsync("/Welcome");
        Assert.Equal("SAMEORIGIN", other.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(other.Headers.Contains("Content-Security-Policy"));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync($"/Projects/Detail?id={projectId}")).StatusCode);
    }

    [Fact]
    public async Task 과제_상세에_임베드_주소_단추가_있다()
    {
        var client = await RegisteredClientAsync();
        var html = await client.GetStringAsync("/Projects/Detail?id=1");
        Assert.Contains("id=\"embed-btn\"", html);
        Assert.Contains("data-embed-project=\"1\"", html);
        Assert.Contains("/js/embed-share.js", html);
        // 창의 샘플 그림
        foreach (var img in new[] { "/img/embed-gantt.png", "/img/embed-schedule.png" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(img)).StatusCode);
    }
}
