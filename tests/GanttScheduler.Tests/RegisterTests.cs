using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Tests;

// 과제명 규칙·템플릿 묶음 글의 순수 규칙
public class ProjectTitleRulesTests
{
    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs) => pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public void 규칙에_값을_넣고_빈_항목과_겹친_공백_구분_글자를_정리한다()
    {
        var v = Values(("법인", "본사"), ("제품군", "A제품"), ("라인", null), ("기기", "AGV"), ("구분", "도입"));
        Assert.Equal("본사 A제품 AGV 도입", ProjectTitle.Compose("{법인} {제품군} {라인} {기기} {구분}", v));
        Assert.Equal("본사-A제품-AGV", ProjectTitle.Compose("{법인}-{제품군}-{라인}-{기기}", v));
        // 띄어쓰기가 다른 항목 이름도 같은 항목이다
        Assert.Equal("2026 본사", ProjectTitle.Compose("{착수연도} {법인}", Values(("착수 연도", "2026"), ("법인", "본사"))));
        // 비운 규칙은 기본 규칙
        Assert.Equal(ProjectTitle.DefaultRule, ProjectTitle.RuleOrDefault("  "));
    }

    [Fact]
    public void 모르는_항목_짝이_안_맞는_중괄호_항목_없는_규칙은_거절한다()
    {
        Assert.Contains("{지역}", Assert.Throws<RuleException>(() => ProjectTitle.Validate("{법인} {지역}")).Message);
        Assert.Throws<RuleException>(() => ProjectTitle.Validate("{법인} {제품군"));
        Assert.Throws<RuleException>(() => ProjectTitle.Validate("고정 이름"));
        ProjectTitle.Validate(null);
        ProjectTitle.Validate("{법인} {제품군} {라인} {기기} {차수} {구분}");
        Assert.True(ProjectTitle.HasRound("{법인} {차수}"));
        Assert.False(ProjectTitle.HasRound(null));
    }

    [Fact]
    public void 템플릿_묶음_글은_단계_기간_작업_선행_동시를_읽고_문제를_줄로_알린다()
    {
        var r = TemplateSetText.Parse(string.Join("\n", TemplateSetText.Header,
            "검토,,,5,,", "검토,현장 실사,0,2,,", "검토,사양 검토,2,3,현장 실사,", "교육,,,3,,동시", "제작,,,,,", "제작,제작,0,10,,"));
        Assert.Empty(r.Issues);
        Assert.Equal(new[] { "검토", "교육", "제작" }, r.Stages.Select(s => s.Name));
        Assert.Equal(5, r.Stages[0].DefaultWorkDays);
        Assert.True(r.Stages[1].Parallel);
        Assert.Null(r.Stages[2].DefaultWorkDays);
        var spec = r.Stages[0].Works[1];
        Assert.Equal((2, 3), (spec.OffsetWorkDays, spec.DurationWorkDays));
        Assert.Equal(r.Stages[0].Works[0].Id, spec.PredecessorTemplateWorkId);
        Assert.Equal(3, r.WorkCount);

        var bad = TemplateSetText.Parse("검토,,,오일,,\n검토,실사,0,0,없는 작업,\n,고아 작업,0,1,,");
        Assert.Contains(bad.Issues, i => i.Line == 1 && i.Message.Contains("오일"));
        Assert.Contains(bad.Issues, i => i.Line == 2 && i.Message.Contains("기간"));
        Assert.Contains(bad.Issues, i => i.Line == 2 && i.Message.Contains("없는 작업"));

        var cycle = TemplateSetText.Parse("A,,,1,,\nA,가,0,1,나,\nA,나,0,1,가,");
        Assert.Single(cycle.Issues, i => i.Message.Contains("돌고"));
        Assert.Contains("단계를 하나 이상", Assert.Single(TemplateSetText.Parse("").Issues).Message);
    }

    [Fact]
    public void 기본_단계를_묶음_글로_쓰면_다시_읽어도_같다()
    {
        var a = new StageTemplate { Id = 1, Name = "검토", SortOrder = 1, DefaultWorkDays = 5 };
        a.Works.Add(new TemplateWork { Id = 10, Title = "실사", OffsetWorkDays = 0, DurationWorkDays = 2, SortOrder = 1 });
        a.Works.Add(new TemplateWork { Id = 11, Title = "사양", OffsetWorkDays = 2, DurationWorkDays = 3, SortOrder = 2, PredecessorTemplateWorkId = 10 });
        var b = new StageTemplate { Id = 2, Name = "교육", SortOrder = 2, DefaultWorkDays = 3, Parallel = true };
        var back = TemplateSetText.Parse(TemplateSetText.Write(new[] { b, a }));
        Assert.Empty(back.Issues);
        Assert.Equal(new[] { "검토", "교육" }, back.Stages.Select(s => s.Name));
        Assert.True(back.Stages[1].Parallel);
        Assert.Equal(back.Stages[0].Works[0].Id, back.Stages[0].Works[1].PredecessorTemplateWorkId);
    }
}

// 등록 화면 개편: 과제명 채우기, 표의 출발점(템플릿·묶음·비슷한 과제), 관리(규칙·약칭·구분·묶음)
public class RegisterServiceTests : IClassFixture<TestDb>
{
    private readonly TestDb _db;
    private static DateOnly Day(int month, int day) => new(2026, month, day);

    public RegisterServiceTests(TestDb db) => _db = db;

    private static async Task<(int Cat, int Loc)> RefsAsync(TestDb.Scope s, string category, string corp, params string[] path)
    {
        var cat = (await s.Db.Categories.FirstAsync(c => c.Name == category)).Id;
        var all = await s.Db.Locations.ToListAsync();
        var loc = all.First(l => l.Level == 1 && l.Name == corp);
        foreach (var name in path) loc = all.First(l => l.ParentId == loc.Id && l.Name == name);
        return (cat, loc.Id);
    }

    [Fact]
    public async Task 과제명은_유형_규칙과_법인_약칭으로_만들고_같은_이름이_있으면_차수를_붙인다()
    {
        using var s = _db.NewScope();
        var (cat, loc) = await RefsAsync(s, "물류 자동화", "한국", "A제품", "3라인");
        var agv = (await s.Db.EquipmentTypes.FirstAsync(e => e.Name == "ANT" && e.Parent!.Name == "AGV")).Id;
        var items = new List<ItemInput> { new(agv, 12, null) };

        // 샘플에 '본사 A제품 3라인 AGV 도입'이 있다 → 규칙의 {차수}로 2차
        var dup = await s.Projects.SuggestTitleAsync(new TitleInput(cat, loc, items, "도입", null, Day(10, 12)));
        Assert.Equal("본사 A제품 3라인 AGV 2차 도입", dup.Title);
        Assert.False(dup.Duplicate);

        var fresh = await s.Projects.SuggestTitleAsync(new TitleInput(cat, loc, items, "교체", null, Day(10, 12)));
        Assert.Equal("본사 A제품 3라인 AGV 교체", fresh.Title);

        // 규칙에 차수가 없는 유형(물류 — 기본 규칙)은 이름을 그대로 두고 겹친다고 알린다
        var (general, loc2) = await RefsAsync(s, "물류", "유럽");
        var name = (await s.Projects.SuggestTitleAsync(new TitleInput(general, loc2, null, "개선", null, Day(10, 12)))).Title;
        Assert.Equal("유럽 개선", name);
        await s.Projects.CreateAsync(new ProjectInput(name, general, loc2, null, Day(10, 12), null, null, null, null));
        Assert.True((await s.Projects.SuggestTitleAsync(new TitleInput(general, loc2, null, "개선", null, Day(10, 12)))).Duplicate);
    }

    [Fact]
    public async Task 관리자는_규칙_약칭_구분을_바꾸고_규칙_미리보기로_최근_과제에_적용해_본다()
    {
        using var s = _db.NewScope();
        var cat = await s.Db.Categories.FirstAsync(c => c.Name == "용기");
        var preview = await s.Projects.TitlePreviewAsync(cat.Id, "{법인} {용기} {구분}");
        Assert.NotEmpty(preview);
        Assert.Throws<RuleException>(() => ProjectTitle.Validate("{없음}"));
        await Assert.ThrowsAsync<RuleException>(() => s.Masters.SaveAsync(new MasterSave("category", 1, cat.Id, null, cat.Name, null, null, null, null, null, null, TitleRule: "{없음}")));

        await s.Masters.SaveAsync(new MasterSave("category", 1, cat.Id, null, cat.Name, null, null, null, null, null, null, TitleRule: "{착수 연도} {법인} {용기}"));
        var corp = await s.Db.Locations.FirstAsync(l => l.Level == 1 && l.Name == "미주");
        await s.Masters.SaveAsync(new MasterSave("location", 1, corp.Id, null, corp.Name, corp.Country, corp.OceanLeadDays, null, null, null, null, ShortName: "US"));
        await s.Masters.SaveAsync(new MasterSave("purpose", 1, null, null, "이전", null, null, null, null, null, null));
        await Assert.ThrowsAsync<RuleException>(() => s.Masters.SaveAsync(new MasterSave("purpose", 1, null, null, "이전", null, null, null, null, null, null)));

        using var t = _db.NewScope();
        var pallet = (await t.Db.ContainerTypes.FirstAsync(c => c.Name == "파렛트")).Id;
        var title = await t.Projects.SuggestTitleAsync(new TitleInput(cat.Id, corp.Id, new() { new(pallet, 10, null) }, null, null, Day(11, 2)));
        Assert.Equal("2026 US 파렛트", title.Title);
        Assert.Contains("이전", await t.Projects.PurposeNamesAsync());
        var log = await t.Db.MasterChanges.Where(c => c.Kind == "category" || c.Kind == "purpose" || c.Kind == "location").Select(c => c.Text).ToListAsync();
        Assert.Contains(log, x => x.Contains("과제명 규칙"));
        Assert.Contains(log, x => x.Contains("약칭"));
    }

    [Fact]
    public async Task 템플릿_묶음을_저장하고_등록_표로_펼치면_기본_단계의_종류와_체크리스트를_이어받는다()
    {
        int cat, loc, setId;
        using (var s = _db.NewScope())
        {
            (cat, loc) = await RefsAsync(s, "물류 자동화", "동남아");
            await Assert.ThrowsAsync<RuleException>(() => s.Masters.SaveTemplateSetAsync(new TemplateSetSave(null, cat, "틀린 묶음", "검토,실사,0,1,없음,")));
            await s.Masters.SaveTemplateSetAsync(new TemplateSetSave(null, cat, "빠른 교체",
                "단계,작업명,시작(근무일),기간(근무일),선행 작업,동시\n검토,,,3,,\n검토,현장 실사,0,2,,\n검수,,,2,,\n입고,,,,,\n설치,,,5,,\n설치,기계 설치,0,3,,\n설치,시운전,3,2,기계 설치,"));
            setId = (await s.Masters.TemplateSetsAsync(cat)).Single(x => x.Name == "빠른 교체").Id;
            var options = await s.Projects.TemplateOptionsAsync(cat);
            Assert.Equal("기본 단계", options[0].Name);
            Assert.Contains(options, o => o.Id == setId && o.Stages == 4 && o.Works == 3);
        }

        string text;
        using (var s = _db.NewScope())
        {
            var rows = await s.Projects.TemplateRowsAsync(cat, setId, Day(10, 12), loc);
            Assert.Equal(0, rows.Preview.ErrorCount);
            Assert.Equal(new[] { "검토", "검수", "입고", "설치" }, rows.Preview.Stages.Select(x => x.Name));
            // 기본 기간이 없는 입고는 법인(동남아, 해상 12일)의 추천 입고일 — 검수 목표일 + 12일
            var inspection = rows.Preview.Stages[1].TargetDate!.Value;
            Assert.Equal(inspection.AddDays(12), rows.Preview.Stages[2].TargetDate);
            Assert.True(rows.Preview.Stages[1].FromTemplate);
            Assert.Equal("기계 설치", rows.Preview.Works.Single(w => w.Title == "시운전").Predecessor);
            text = rows.Text;
        }

        int id;
        using (var s = _db.NewScope())
            id = await s.Projects.CreateAsync(new ProjectInput("묶음으로 등록", cat, loc, null, Day(10, 12), null, null, null, null, PasteText: text));
        using (var s = _db.NewScope())
        {
            var p = await s.Db.Projects.Include(x => x.Stages).ThenInclude(x => x.Checks).Include(x => x.Stages).ThenInclude(x => x.Works).Include(x => x.Links).FirstAsync(x => x.Id == id);
            var inspection = p.Stages.Single(x => x.Name == "검수");
            Assert.Equal(StageKind.Inspection, inspection.Kind);
            Assert.Equal(3, inspection.Checks.Count);
            Assert.Equal(StageKind.Inbound, p.Stages.Single(x => x.Name == "입고").Kind);
            Assert.Single(p.Links);
        }

        // 사용 중지한 묶음은 등록 화면 목록에서 빠지고, 지우면 관리 목록에서도 빠진다
        using (var s = _db.NewScope())
        {
            await s.Masters.ToggleTemplateSetAsync(setId, false);
            Assert.DoesNotContain(await s.Projects.TemplateOptionsAsync(cat), o => o.Id == setId);
            await s.Masters.ToggleTemplateSetAsync(setId, null);
            Assert.DoesNotContain(await s.Masters.TemplateSetsAsync(cat), x => x.Id == setId);
        }
    }

    [Fact]
    public async Task 비슷한_과제에서_가져오면_단계_작업을_새_착수일로_옮기고_선행과_담당을_잇는다()
    {
        using var s = _db.NewScope();
        var src = await s.Db.Projects.Include(p => p.Stages).ThenInclude(x => x.Works).Include(p => p.Links)
            .Where(p => p.Links.Count > 0).OrderBy(p => p.Id).FirstAsync();
        var found = await s.Projects.SimilarProjectsAsync(src.CategoryId, src.Title[..4]);
        Assert.Contains(found, f => f.Id == src.Id);

        var rows = await s.Projects.ProjectRowsAsync(src.CategoryId, src.Id, Day(11, 2));
        Assert.Equal(0, rows.Preview.ErrorCount);
        Assert.Equal(src.Stages.Count, rows.Preview.Stages.Count);
        Assert.Equal(src.Stages.Sum(x => x.Works.Count), rows.Preview.Works.Count);
        Assert.All(rows.Preview.Works, w => Assert.True(w.PlanStart >= Day(11, 2)));
        Assert.True(rows.Preview.Works.Count(w => w.Predecessor != null) >= 1);

        Assert.Equal(Day(10, 14), await s.Projects.WorkEndAsync(Day(10, 12), 3));     // 월·화·수
        await Assert.ThrowsAsync<RuleException>(() => s.Projects.WorkEndAsync(Day(10, 12), 0));
    }
}
