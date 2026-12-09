using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Tests;

// 프로젝트(과제 묶음): 요약 계산 규칙, 과제 넣기·빼기의 활동·버전, 한 과제는 한 프로젝트에만, 삭제는 묶음만 푼다
public class GroupTests : IClassFixture<TestDb>
{
    private readonly TestDb _db;
    private DateOnly Today => _db.Clock.Today;
    private DateOnly D(int offset) => Today.AddDays(offset);

    public GroupTests(TestDb db) => _db = db;

    private async Task<int> NewProjectAsync(string title)
    {
        using var s = _db.NewScope();
        var cat = await s.Db.Categories.FirstAsync(c => c.Name == "물류");
        var corp = await s.Db.Locations.FirstAsync(l => l.Level == 1 && l.Name == "한국");
        return await s.Projects.CreateAsync(new ProjectInput(title, cat.Id, corp.Id, null, D(-10), null, null, null, null));
    }

    private async Task SetTargetsAsync(int projectId, params int[] offsets)
    {
        using var s = _db.NewScope();
        var stages = (await s.Projects.ViewAsync(projectId))!.Stages;
        for (var i = 0; i < offsets.Length && i < stages.Count; i++)
        {
            using var t = _db.NewScope();
            var st = (await t.Projects.ViewAsync(projectId))!.Stages[i];
            await t.Projects.SaveStageAsync(new StageInput(projectId, st.Id, st.Name, D(offsets[i]), null, null, false, st.Version));
        }
    }

    private static ProjectView PV(string state, DateOnly start, DateOnly? end, int progress, params StageView[] stages) => new()
    {
        State = state, StartDate = start, EndTarget = end, Progress = progress, Stages = stages.ToList(),
    };

    [Fact]
    public void 예상_종료는_완료일_목표일_예상_종료_지난_목표면_오늘_중_가장_늦은_날이다()
    {
        var today = new DateOnly(2026, 12, 9);
        var p = PV("active", today.AddDays(-30), today.AddDays(20), 40,
            new StageView { TargetDate = today.AddDays(-20), CompletedDate = today.AddDays(-18) },
            new StageView { TargetDate = today.AddDays(-2) },                                  // 지난 목표·미완료 → 오늘
            new StageView { TargetDate = today.AddDays(10), Forecast = today.AddDays(14) });  // 예상이 목표보다 늦음
        Assert.Equal(today.AddDays(14), Rules.ExpectedEnd(p, today));
        Assert.Equal(today, Rules.ExpectedEnd(PV("active", today, null, 0, new StageView { TargetDate = today.AddDays(-2) }), today));
        Assert.Null(Rules.ExpectedEnd(PV("dropped", today, null, 0, new StageView { TargetDate = today }), today));
        Assert.Null(Rules.ExpectedEnd(PV("active", today, null, 0, new StageView()), today));
    }

    [Fact]
    public void 여유는_근무일_거리이고_진행률은_기간_가중이다()
    {
        var cal = WorkCalendar.WeekendsOnly;
        var mon = new DateOnly(2026, 12, 7);
        Assert.Equal(5, Rules.GroupSlack(mon, mon.AddDays(7), cal));          // 다음 주 월요일 = 근무일 5일
        Assert.Equal(-5, Rules.GroupSlack(mon.AddDays(7), mon, cal));
        Assert.Null(Rules.GroupSlack(null, mon, cal));
        Assert.Null(Rules.GroupSlack(mon, null, cal));
        // 10일짜리 100% + 30일짜리 0% → 25%, 중단 과제는 빼고 센다
        var a = PV("done", mon, mon.AddDays(9), 100);
        var b = PV("active", mon, mon.AddDays(29), 0);
        var c = PV("dropped", mon, mon.AddDays(99), 0);
        Assert.Equal(25, Rules.GroupProgress(new[] { a, b, c }));
        Assert.Equal(0, Rules.GroupProgress(Array.Empty<ProjectView>()));
    }

    [Fact]
    public async Task 과제를_넣고_빼면_과제_이력과_버전이_바뀌고_한_과제는_한_프로젝트에만_든다()
    {
        var p1 = await NewProjectAsync("묶음 시뮬레이션");
        var p2 = await NewProjectAsync("묶음 AGV");
        await SetTargetsAsync(p1, 5, 10);
        await SetTargetsAsync(p2, 20, 40);
        int gid, other;
        using (var s = _db.NewScope())
        {
            gid = await s.Projects.CreateGroupAsync(new GroupInput("묶음 물류 자동화", null, Today.AddDays(60), "설명"));
            other = await s.Projects.CreateGroupAsync(new GroupInput("다른 묶음", null, null, null));
        }
        int v1;
        using (var s = _db.NewScope()) v1 = (await s.Db.Projects.SingleAsync(p => p.Id == p1)).Version;
        using (var s = _db.NewScope())
        {
            await Assert.ThrowsAsync<ConflictException>(() => s.Projects.AddToGroupAsync(gid, p1, v1 - 1));
            await s.Projects.AddToGroupAsync(gid, p1, v1);
        }
        using (var s = _db.NewScope()) await s.Projects.AddToGroupAsync(gid, p2);
        using (var s = _db.NewScope())
        {
            var ex = await Assert.ThrowsAsync<RuleException>(() => s.Projects.AddToGroupAsync(other, p2));
            Assert.Contains("다른 프로젝트", ex.Message);
            var p = await s.Db.Projects.SingleAsync(x => x.Id == p1);
            Assert.Equal(gid, p.GroupId);
            Assert.True(p.Version > v1);
            Assert.True(await s.Db.Activities.AnyAsync(a => a.ProjectId == p1 && a.Type == ActivityType.Edited && a.Text.Contains("프로젝트 → 묶음 물류 자동화")));
        }

        // 묶인 과제끼리의 단계 연결은 프로젝트 화면에 보인다
        using (var s = _db.NewScope())
        {
            var a = (await s.Projects.ViewAsync(p1))!.Stages[1];
            var b = (await s.Projects.ViewAsync(p2))!.Stages[1];
            await s.Projects.AddStageLinkAsync(new StageLinkInput(b.Id, a.Id, "pred", 0));
        }
        using (var s = _db.NewScope())
        {
            var g = (await s.Projects.GroupViewAsync(gid))!;
            Assert.Equal(2, g.Members.Count);
            Assert.Equal(2, g.Summary.Total);
            Assert.Single(g.Links);
            Assert.False(g.Links[0].Violated);
            Assert.Contains("묶음 시뮬레이션", g.Links[0].Text);
            // 프로젝트 예상 종료 = 가장 늦은 과제 예상 종료, 여유 = 그날부터 가동 목표까지 근무일
            var last = g.Members.Max(m => m.Expected);
            Assert.Equal(last, g.Summary.Expected);
            Assert.Equal("묶음 AGV", g.Summary.ExpectedBy);
            var cal = await s.Projects.CalendarAsync();
            Assert.Equal(cal.Distance(last!.Value, Today.AddDays(60)), g.Summary.Slack);
            Assert.True(g.CanDelete);   // 만든 사람이 담당자
            Assert.DoesNotContain(await s.Projects.GroupCandidatesAsync(), c => c.Id == p1 || c.Id == p2);
            // 과제 상세 머리의 링크
            var view = (await s.Projects.ViewAsync(p1))!;
            Assert.Equal(gid, view.GroupId);
            Assert.Equal("묶음 물류 자동화", view.GroupName);
            var rows = await s.Projects.GroupsAsync();
            Assert.Contains(rows, r => r.Id == gid && r.Titles.Count == 2);
        }

        using (var s = _db.NewScope()) await s.Projects.RemoveFromGroupAsync(gid, p2);
        using (var s = _db.NewScope())
        {
            Assert.Null((await s.Db.Projects.SingleAsync(x => x.Id == p2)).GroupId);
            Assert.True(await s.Db.Activities.AnyAsync(a => a.ProjectId == p2 && a.Text.Contains("'묶음 물류 자동화'에서 뺌")));
            await Assert.ThrowsAsync<RuleException>(() => s.Projects.RemoveFromGroupAsync(gid, p2));
            Assert.Empty((await s.Projects.GroupViewAsync(gid))!.Links);    // 밖의 과제와의 연결은 프로젝트 화면에 없다
        }
    }

    [Fact]
    public async Task 정보_수정은_버전을_보고_삭제는_담당자나_관리자만_하고_과제는_남긴다()
    {
        var p = await NewProjectAsync("삭제 묶음 과제");
        int gid;
        using (var s = _db.NewScope("묶음 담당"))
        {
            gid = await s.Projects.CreateGroupAsync(new GroupInput("삭제 묶음", null, null, null));
            await s.Projects.AddToGroupAsync(gid, p);
        }
        using (var s = _db.NewScope())
        {
            await Assert.ThrowsAsync<ConflictException>(() => s.Projects.UpdateGroupAsync(gid, new GroupInput("새 이름", "묶음 담당", null, null, "hold", 99)));
            await Assert.ThrowsAsync<RuleException>(() => s.Projects.UpdateGroupAsync(gid, new GroupInput(" ", "묶음 담당", null, null)));
            await Assert.ThrowsAsync<RuleException>(() => s.Projects.UpdateGroupAsync(gid, new GroupInput("새 이름", "묶음 담당", D(-4000), null)));
            await s.Projects.UpdateGroupAsync(gid, new GroupInput("새 이름", "묶음 담당", D(30), "메모", "hold", 0));
            var g = await s.Db.ProjectGroups.SingleAsync(x => x.Id == gid);
            Assert.Equal(("새 이름", ProjectState.Hold, 1), (g.Name, g.State, g.Version));
            Assert.Equal(D(30), g.TargetDate);
        }
        using (var s = _db.NewScope("묶음 남"))
        {
            // 담당도 관리자도 아닌 사람은 지울 수 없다
            Assert.False((await s.Projects.GroupViewAsync(gid))!.CanDelete);
            await Assert.ThrowsAsync<RuleException>(() => s.Projects.DeleteGroupAsync(gid));
        }
        using (var s = _db.NewScope("묶음 담당")) await s.Projects.DeleteGroupAsync(gid, 1);
        using (var s = _db.NewScope())
        {
            Assert.False(await s.Db.ProjectGroups.AnyAsync(x => x.Id == gid));
            var row = await s.Db.Projects.SingleAsync(x => x.Id == p);
            Assert.Null(row.GroupId);
            Assert.True(await s.Db.Activities.AnyAsync(a => a.ProjectId == p && a.Text.Contains("프로젝트 삭제로 '새 이름'에서 빠짐")));
        }
    }
}
