using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Tests;

// 상세 '표 편집': 여러 단계·작업을 한 번에 저장(한 트랜잭션), 이름만 적은 새 작업의 일정 제안, 동시 수정
public class TableEditTests : IClassFixture<TestDb>
{
    private readonly TestDb _db;
    private static DateOnly Day(int month, int day) => new(2026, month, day);

    public TableEditTests(TestDb db) => _db = db;

    private async Task<int> NewProjectAsync(string title)
    {
        using var s = _db.NewScope();
        var cat = await s.Db.Categories.FirstAsync(c => c.Name == "물류");
        var corp = await s.Db.Locations.FirstAsync(l => l.Level == 1 && l.Name == "한국");
        return await s.Projects.CreateAsync(new ProjectInput(title, cat.Id, corp.Id, null, Day(10, 1), null, null, null, null));
    }

    private async Task<ProjectView> ViewAsync(int id)
    {
        using var s = _db.NewScope();
        return (await s.Projects.ViewAsync(id))!;
    }

    // 지금 과제를 그대로 옮긴 표(고친 줄 없음)
    private static (List<TableStageRow> Stages, List<TableWorkRow> Works) Table(ProjectView p)
    {
        var stages = p.Stages.Select(s => new TableStageRow("s" + s.Id, s.Id, s.Version, s.Name, s.AutoTarget && s.Works.Count > 0 ? null : s.TargetDate, s.Parallel, false)).ToList();
        var works = p.Stages.SelectMany(s => s.Works.Select(w => new TableWorkRow("w" + w.Id, w.Id, w.Version, "s" + s.Id, w.Title, w.Owner,
            w.PlanStart, w.PlanEnd, p.Links.Where(l => l.To == w.Id).Select(l => new TableLink("w" + l.From, l.Type, l.Lag)).ToList(), false))).ToList();
        return (stages, works);
    }

    [Fact]
    public async Task 이름만_적은_새_작업은_차례로_이어지는_일정을_제안받고_한_번에_저장된다()
    {
        var id = await NewProjectAsync("표 편집 저장");
        var p = await ViewAsync(id);
        var (stages, works) = Table(p);
        var first = stages[0];
        works.Add(new TableWorkRow("n1", null, null, first.Key, "현장 실사", "김물류", null, null, null, true));
        works.Add(new TableWorkRow("n2", null, null, first.Key, "사양 검토", null, null, null, new() { new TableLink("n1") }, true));
        stages[1] = stages[1] with { Name = stages[1].Name + " (수정)", Changed = true };
        stages.Add(new TableStageRow("n3", null, null, "추가 단계", null, false, true));

        TablePreview pv;
        using (var s = _db.NewScope()) pv = await s.Projects.PreviewTableAsync(new TableInput(id, stages, works, null, null));
        Assert.Equal(0, pv.ErrorCount);
        var c1 = pv.Rows.Single(r => r.Key == "n1");
        var c2 = pv.Rows.Single(r => r.Key == "n2");
        Assert.NotNull(c1.SuggestStart);
        Assert.Equal(ProjectService.DefaultWorkDays, c1.WorkDays);
        Assert.True(c2.SuggestStart > c1.SuggestEnd, "선행 다음 근무일부터 이어져야 함");

        works = works.Select(w => w.Key == "n1" ? w with { PlanStart = c1.SuggestStart, PlanEnd = c1.SuggestEnd }
            : w.Key == "n2" ? w with { PlanStart = c2.SuggestStart, PlanEnd = c2.SuggestEnd } : w).ToList();
        using (var s = _db.NewScope()) await s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null));

        var after = await ViewAsync(id);
        Assert.Equal(stages[1].Name, after.Stages[1].Name);
        Assert.Equal("추가 단계", after.Stages[^1].Name);
        var a = after.Stages[0].Works.Single(w => w.Title == "현장 실사");
        var b = after.Stages[0].Works.Single(w => w.Title == "사양 검토");
        Assert.Equal(new[] { a.Id }, b.Predecessors);
        Assert.Equal("김물류", a.Owner);

        using var scope = _db.NewScope();
        var texts = await scope.Db.Activities.AsNoTracking().Where(x => x.ProjectId == id).Select(x => x.Text).ToListAsync();
        Assert.Contains(texts, t => t.Contains("작업 추가: 현장 실사"));
        Assert.Contains(texts, t => t.Contains("작업 추가: 사양 검토"));
        Assert.Contains(texts, t => t.StartsWith("단계 추가: 추가 단계"));
        Assert.Contains(texts, t => t.StartsWith("단계명 변경:"));
        await ScheduleAssert.AssertSchedulableAsync(_db, id);
    }

    [Fact]
    public async Task 한_줄이라도_거절되면_앞에서_저장한_줄도_모두_되돌린다()
    {
        var id = await NewProjectAsync("표 편집 되돌림");
        var p = await ViewAsync(id);
        var (stages, works) = Table(p);
        var oldName = stages[0].Name;
        stages[0] = stages[0] with { Name = "바뀌면 안 됨", Changed = true };
        stages.Add(new TableStageRow("n9", null, null, "생기면 안 되는 단계", null, false, true));
        // 시작이 종료보다 늦은 작업 — 작업 저장에서 거절된다(단계 저장 뒤)
        works.Add(new TableWorkRow("n1", null, null, stages[0].Key, "잘못된 작업", null, Day(12, 10), Day(12, 1), null, true));

        using (var s = _db.NewScope())
            await Assert.ThrowsAsync<RuleException>(() => s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null)));

        var after = await ViewAsync(id);
        Assert.Equal(oldName, after.Stages[0].Name);
        Assert.Equal(p.Stages.Count, after.Stages.Count);
        Assert.DoesNotContain(after.Stages.SelectMany(s => s.Works), w => w.Title == "잘못된 작업");
    }

    [Fact]
    public async Task 그_사이_다른_사람이_고친_줄을_고치면_409_로_알린다()
    {
        var id = await NewProjectAsync("표 편집 충돌");
        var p = await ViewAsync(id);
        var (stages, works) = Table(p);
        // 다른 사람이 첫 단계 이름을 먼저 바꿈
        using (var s = _db.NewScope())
        {
            var st = p.Stages[0];
            await s.Projects.SaveStageAsync(new StageInput(id, st.Id, st.Name + "!", st.TargetDate, st.CompletedDate, null, false, st.Version));
        }
        stages[0] = stages[0] with { Name = "내 이름", Changed = true };
        using (var s = _db.NewScope())
            await Assert.ThrowsAsync<ConflictException>(() => s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null)));

        // 표에 없는 단계가 생겼어도(다른 사람이 추가) 모르는 순서로 덮어쓰지 않는다
        using (var s = _db.NewScope()) await s.Projects.SaveStageAsync(new StageInput(id, null, "남이 넣은 단계", null, null, null, false));
        var (fresh, freshWorks) = Table(await ViewAsync(id));
        var stale = fresh.Where(x => x.Name != "남이 넣은 단계").ToList();
        using (var s = _db.NewScope())
            await Assert.ThrowsAsync<ConflictException>(() => s.Projects.SaveTableAsync(new TableInput(id, stale, freshWorks, null, null)));
    }

    [Fact]
    public async Task 단계를_지우면_그_작업도_함께_지우고_다른_단계로_옮긴_작업은_남는다()
    {
        var id = await NewProjectAsync("표 편집 삭제");
        var p = await ViewAsync(id);
        var (stages, works) = Table(p);
        // 둘째 단계에 작업 둘을 만들어 둔다
        TablePreview pv;
        var second = stages[1];
        works.Add(new TableWorkRow("n1", null, null, second.Key, "남길 작업", null, null, null, null, true));
        works.Add(new TableWorkRow("n2", null, null, second.Key, "지울 작업", null, null, null, new() { new TableLink("n1") }, true));
        using (var s = _db.NewScope()) pv = await s.Projects.PreviewTableAsync(new TableInput(id, stages, works, null, null));
        works = works.Select(w => pv.Rows.Single(r => r.Key == w.Key) is { SuggestStart: { } st } r ? w with { PlanStart = st, PlanEnd = r.SuggestEnd } : w).ToList();
        using (var s = _db.NewScope()) await s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null));

        p = await ViewAsync(id);
        (stages, works) = Table(p);
        var gone = stages[1];
        var keep = works.Single(w => w.Title == "남길 작업");
        // '남길 작업'은 셋째 단계로 옮기고 둘째 단계는 지운다(지울 작업은 단계와 함께)
        var third = stages[2];
        var moved = keep with { StageKey = third.Key, Changed = true, PlanStart = p.Stages[2].WorkMin, PlanEnd = p.Stages[2].WorkMin.AddDays(2) };
        works = works.Where(w => w.StageKey != gone.Key).Append(moved).ToList();
        stages.RemoveAt(1);
        using (var s = _db.NewScope())
            await s.Projects.SaveTableAsync(new TableInput(id, stages, works, new List<TableDelete> { new(gone.Id!.Value, gone.Version) }, null));

        var after = await ViewAsync(id);
        Assert.DoesNotContain(after.Stages, s => s.Id == gone.Id);
        var all = after.Stages.SelectMany(s => s.Works).ToList();
        Assert.DoesNotContain(all, w => w.Title == "지울 작업");
        Assert.Equal(third.Id, all.Single(w => w.Title == "남길 작업").StageId);
    }

    // 앞 작업(10/12~10/16)·겹치는 뒤 작업(10/14~10/15)·그 뒤 작업(10/19~10/20)
    private async Task<(int Id, int A, int B, int C)> ThreeWorksAsync(string title)
    {
        var id = await NewProjectAsync(title);
        var stage = (await ViewAsync(id)).Stages[0].Id;
        async Task<int> Add(string name, DateOnly from, DateOnly to)
        {
            using var s = _db.NewScope();
            await s.Projects.SaveWorkAsync(new WorkInput(null, stage, name, null, null, from, to, null, null, 0, null, null));
            return (await ViewAsync(id)).Stages[0].Works.Single(w => w.Title == name).Id;
        }
        return (id, await Add("앞", Day(10, 12), Day(10, 16)), await Add("뒤", Day(10, 14), Day(10, 15)), await Add("끝", Day(10, 19), Day(10, 20)));
    }

    [Fact]
    public async Task 선행을_고른_줄은_겹치면_기간을_지킨_채_뒤로_옮긴_일정을_받고_그대로_저장된다()
    {
        var (id, a, b, c) = await ThreeWorksAsync("표 선행 자동 맞춤");
        var (stages, works) = Table(await ViewAsync(id));
        // 이어진 줄(앞 → 뒤 → 끝)은 앞 줄이 옮겨진 일정에 맞춘다
        works = works.Select(w => w.Id == b ? w with { Links = new() { new TableLink("w" + a, "fs", 1) }, Changed = true, Fit = true }
            : w.Id == c ? w with { Links = new() { new TableLink("w" + b), new TableLink("w" + a, "ss") }, Changed = true, Fit = true } : w).ToList();
        TablePreview pv;
        using (var s = _db.NewScope()) pv = await s.Projects.PreviewTableAsync(new TableInput(id, stages, works, null, null));
        Assert.Equal(0, pv.ErrorCount);
        var rb = pv.Rows.Single(r => r.Key == "w" + b);
        var rc = pv.Rows.Single(r => r.Key == "w" + c);
        Assert.True(rb.Fitted && rc.Fitted);
        Assert.Equal((Day(10, 20), Day(10, 21)), (rb.SuggestStart!.Value, rb.SuggestEnd!.Value));     // 10/16 종료 + 간격 1근무일
        Assert.Equal((Day(10, 22), Day(10, 23)), (rc.SuggestStart!.Value, rc.SuggestEnd!.Value));

        works = works.Select(w => pv.Rows.Single(r => r.Key == w.Key) is { SuggestStart: not null } r ? w with { PlanStart = r.SuggestStart, PlanEnd = r.SuggestEnd, Fit = false } : w).ToList();
        using (var s = _db.NewScope()) await s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null));
        var after = await ViewAsync(id);
        Assert.Equal(new[] { (a, b, "fs", 1), (a, c, "ss", 0), (b, c, "fs", 0) }.OrderBy(x => x), after.Links.Select(l => (l.From, l.To, l.Type, l.Lag)).OrderBy(x => x));
        Assert.Equal(Day(10, 22), after.Stages[0].Works.Single(w => w.Id == c).PlanStart);
        Assert.DoesNotContain(after.Stages[0].Works, w => w.DepViolation);
    }

    [Fact]
    public async Task 앞뒤를_바꿔_이어도_선행_줄부터_저장해_순환으로_거절되지_않는다()
    {
        var (id, a, b, _) = await ThreeWorksAsync("표 선행 뒤집기");
        var (stages, works) = Table(await ViewAsync(id));
        var linked = works.Select(w => w.Id == b ? w with { Links = new() { new TableLink("w" + a) }, PlanStart = Day(10, 19), PlanEnd = Day(10, 20), Changed = true } : w).ToList();
        using (var s = _db.NewScope()) await s.Projects.SaveTableAsync(new TableInput(id, stages, linked, null, null));

        (stages, works) = Table(await ViewAsync(id));
        works = works.Select(w => w.Id == a ? w with { Links = new() { new TableLink("w" + b) }, PlanStart = Day(10, 21), PlanEnd = Day(10, 27), Changed = true }
            : w.Id == b ? w with { Links = null, Changed = true } : w).ToList();
        using (var s = _db.NewScope()) Assert.Equal(0, (await s.Projects.PreviewTableAsync(new TableInput(id, stages, works, null, null))).ErrorCount);
        using (var s = _db.NewScope()) await s.Projects.SaveTableAsync(new TableInput(id, stages, works, null, null));
        var link = Assert.Single((await ViewAsync(id)).Links);
        Assert.Equal((b, a), (link.From, link.To));
    }

    [Fact]
    public async Task 작업_미리보기의_fit_은_겹칠_때만_옮기고_시작한_작업과_막히는_이유는_그대로_둔다()
    {
        var (id, a, b, c) = await ThreeWorksAsync("시트 선행 자동 맞춤");
        using var s = _db.NewScope();
        var on = new List<LinkInput> { new(a) };
        var moved = await s.Projects.PreviewWorkPlanAsync(b, Day(10, 14), Day(10, 15), links: on, fit: true);
        Assert.Empty(moved.Violations);
        Assert.Equal(new PlanFit(Day(10, 19), Day(10, 20), true), moved.Fit);
        Assert.Equal(2, moved.WorkDays);
        // 겹치지 않으면 그대로(앞으로 당기지 않는다), 선행을 풀면 보낸 일정 그대로
        Assert.Equal(new PlanFit(Day(10, 19), Day(10, 20), false), (await s.Projects.PreviewWorkPlanAsync(c, Day(10, 19), Day(10, 20), links: on, fit: true)).Fit);
        Assert.Equal(new PlanFit(Day(10, 14), Day(10, 15), false), (await s.Projects.PreviewWorkPlanAsync(b, Day(10, 14), Day(10, 15), links: new(), fit: true)).Fit);
        // 이미 시작한 작업은 옮기지 않는다
        Assert.False((await s.Projects.PreviewWorkPlanAsync(b, Day(10, 14), Day(10, 15), links: on, actuals: new PreviewActuals(Day(10, 14), null, 0), fit: true)).Fit!.Moved);
        // fit 이 없으면 예전처럼 막히는 이유를 알린다
        Assert.True(Assert.Single((await s.Projects.PreviewWorkPlanAsync(b, Day(10, 14), Day(10, 15), links: on)).Violations).Blocking);
        // 자기 자신을 선행으로 두면 이유를 알린다
        Assert.True(Assert.Single((await s.Projects.PreviewWorkPlanAsync(b, Day(10, 14), Day(10, 15), links: new() { new LinkInput(b) }, fit: true)).Violations).Blocking);
        // 새 작업의 처음 일정은 고른 선행 모두를 지킨다
        var stage = (await ViewAsync(id)).Stages[0].Id;
        Assert.Equal(Day(10, 22), (await s.Projects.SuggestWorkAsync(stage, new() { new LinkInput(a), new LinkInput(c, 1) }, 2)).Start);
    }
}
