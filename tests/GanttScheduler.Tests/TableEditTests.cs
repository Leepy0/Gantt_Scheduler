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
            w.PlanStart, w.PlanEnd, w.Predecessors.Count == 1 ? "w" + w.Predecessors[0] : null, w.Predecessors.Count > 1, false))).ToList();
        return (stages, works);
    }

    [Fact]
    public async Task 이름만_적은_새_작업은_차례로_이어지는_일정을_제안받고_한_번에_저장된다()
    {
        var id = await NewProjectAsync("표 편집 저장");
        var p = await ViewAsync(id);
        var (stages, works) = Table(p);
        var first = stages[0];
        works.Add(new TableWorkRow("n1", null, null, first.Key, "현장 실사", "김물류", null, null, null, false, true));
        works.Add(new TableWorkRow("n2", null, null, first.Key, "사양 검토", null, null, null, "n1", false, true));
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
        works.Add(new TableWorkRow("n1", null, null, stages[0].Key, "잘못된 작업", null, Day(12, 10), Day(12, 1), null, false, true));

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
        works.Add(new TableWorkRow("n1", null, null, second.Key, "남길 작업", null, null, null, null, false, true));
        works.Add(new TableWorkRow("n2", null, null, second.Key, "지울 작업", null, null, null, "n1", false, true));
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
}
