using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 등록 화면의 과제명 채우기: 고른 기본 정보. Purpose 는 구분(도입·증설 …) — 과제에 저장하지 않고 이름에만 쓴다
public record TitleInput(int CategoryId, int LocationId, List<ItemInput>? Items, string? Purpose, string? Vendor, DateOnly? StartDate);

// Title: 규칙으로 만든 이름, Duplicate: 같은 이름의 과제가 이미 있다(규칙에 {차수}가 있으면 2차·3차를 붙여 피한 뒤에도 겹칠 때만)
public record TitleSuggestion(string Title, string Rule, bool Duplicate);

// 관리 화면의 규칙 미리보기 한 줄: 지금 이름 → 규칙대로 만든 이름 (구분은 저장하지 않으므로 지금 이름에 든 구분 이름을 찾아 쓴다)
public record TitlePreviewRow(int ProjectId, string Current, string Composed);

// 단계·작업 표의 출발점(템플릿) 목록 한 줄. Id 가 없으면 유형의 기본 단계
public record TemplateOption(int? Id, string Name, int Stages, int Works);

// 표에 채울 단계·작업: 붙여넣기 글(Text — 등록할 때 그대로 보낸다)과 서버가 해석한 미리보기
public record TreeRows(string Text, ProjectPastePreview Preview);

// '비슷한 과제에서' 찾기 결과
public record SimilarProject(int Id, string Title, string Category, string State, DateOnly StartDate, int Stages, int Works);

// 과제 등록 화면 개편: 과제명 규칙, 단계·작업 표의 출발점(유형 템플릿·템플릿 묶음·비슷한 과제)
public partial class ProjectService
{
    // ── 과제명 ─────────────────────────────────────────────────────────

    public async Task<TitleSuggestion> SuggestTitleAsync(TitleInput input)
    {
        var category = await _db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == input.CategoryId);
        var rule = ProjectTitle.RuleOrDefault(category?.TitleRule);
        var values = await TitleValuesAsync(category, input.LocationId, input.Items ?? new(), input.Purpose, input.Vendor, input.StartDate ?? _clock.Today);
        var taken = (await _db.LiveProjects.AsNoTracking().Select(p => p.Title).ToListAsync())
            .Select(t => t.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        values[ProjectTitle.Round] = "";
        var title = ProjectTitle.Compose(rule, values);
        if (title.Length > 0 && taken.Contains(title) && ProjectTitle.HasRound(rule))
        {
            for (var round = 2; round <= ProjectTitle.MaxRound; round++)
            {
                values[ProjectTitle.Round] = ProjectTitle.RoundText(round);
                var next = ProjectTitle.Compose(rule, values);
                if (!taken.Contains(next)) { title = next; break; }
            }
        }
        return new TitleSuggestion(title, rule, title.Length > 0 && taken.Contains(title));
    }

    // 관리 화면: 규칙을 저장하기 전에 이 유형의 최근 과제에 적용해 본다(이미 등록된 과제의 이름은 바꾸지 않는다)
    public async Task<List<TitlePreviewRow>> TitlePreviewAsync(int categoryId, string? rule, int take = 5)
    {
        ProjectTitle.Validate(rule);
        var category = await _db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == categoryId)
            ?? throw new RuleException("유형을 찾을 수 없습니다.");
        var purposes = (await _db.ProjectPurposes.AsNoTracking().ToListAsync()).Select(x => x.Name).OrderByDescending(n => n.Length).ToList();
        var recent = await _db.LiveProjects.AsNoTracking().Where(p => p.CategoryId == categoryId)
            .Include(p => p.Equipments).Include(p => p.Containers)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(take).AsSplitQuery().ToListAsync();
        var result = new List<TitlePreviewRow>();
        foreach (var p in recent)
        {
            var items = category.Kind == CategoryKind.Container
                ? p.Containers.Select(c => new ItemInput(c.ContainerTypeId, c.Quantity, null)).ToList()
                : p.Equipments.Select(e => new ItemInput(e.EquipmentTypeId, e.Quantity, null)).ToList();
            var purpose = purposes.FirstOrDefault(n => p.Title.Contains(n, StringComparison.OrdinalIgnoreCase));
            var values = await TitleValuesAsync(category, p.LocationId, items, purpose, p.Vendor, p.StartDate);
            // 지금 이름에 차수(2차 …)가 있으면 그대로 넣어 본다 — 같은 이름 판정은 미리보기에서 하지 않는다
            var round = System.Text.RegularExpressions.Regex.Match(p.Title, @"(\d+)차");
            values[ProjectTitle.Round] = round.Success ? round.Value : "";
            result.Add(new TitlePreviewRow(p.Id, p.Title, ProjectTitle.Compose(rule, values)));
        }
        return result;
    }

    // 규칙 항목의 값. 위치는 법인(약칭 우선)·제품군·라인·층, 기기는 대분류 이름(여러 개면 가운뎃점), 용기는 용기 이름
    private async Task<Dictionary<string, string?>> TitleValuesAsync(Category? category, int locationId, List<ItemInput> items, string? purpose, string? vendor, DateOnly start)
    {
        var chain = locationId > 0 ? (await LocationsAsync()).Chain(locationId) : new List<Location>();
        string? At(int level) => chain.FirstOrDefault(l => l.Level == level) is { } l
            ? (level == 1 && !string.IsNullOrWhiteSpace(l.ShortName) ? l.ShortName : l.Name) : null;
        var kind = category?.Kind ?? CategoryKind.General;
        string? equipment = null, container = null;
        var ids = items.Where(i => i.TypeId > 0).Select(i => i.TypeId).Distinct().ToList();
        if (ids.Count > 0 && kind == CategoryKind.Automation)
        {
            var types = await _db.EquipmentTypes.AsNoTracking().ToListAsync();
            var byId = types.ToDictionary(t => t.Id);
            equipment = string.Join("·", ids.Where(byId.ContainsKey).Select(id => byId[id].ParentId is int up && byId.TryGetValue(up, out var top) ? top.Name : byId[id].Name).Distinct());
        }
        if (ids.Count > 0 && kind == CategoryKind.Container)
        {
            var types = (await _db.ContainerTypes.AsNoTracking().ToListAsync()).ToDictionary(t => t.Id);
            container = string.Join("·", ids.Where(types.ContainsKey).Select(id => types[id].Name).Distinct());
        }
        return new Dictionary<string, string?>
        {
            [ProjectTitle.Corporation] = At(1),
            [ProjectTitle.ProductGroup] = At(2),
            [ProjectTitle.Line] = At(3),
            [ProjectTitle.Floor] = At(4),
            [ProjectTitle.Category] = category?.Name,
            [ProjectTitle.Equipment] = equipment,
            [ProjectTitle.Container] = container,
            [ProjectTitle.Purpose] = purpose?.Trim(),
            [ProjectTitle.Vendor] = vendor?.Trim(),
            [ProjectTitle.Year] = start.Year.ToString(),
            [ProjectTitle.Month] = $"{start.Month}월",
            [ProjectTitle.Round] = "",
        };
    }

    // 등록 화면의 구분 후보(사용 중인 것)
    public async Task<List<string>> PurposeNamesAsync() =>
        (await _db.ProjectPurposes.AsNoTracking().Where(x => x.IsActive).ToListAsync())
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => x.Name).ToList();

    // ── 단계·작업 표의 출발점 ─────────────────────────────────────────────

    // 유형의 템플릿 목록: 기본 단계 + 사용 중인 템플릿 묶음 (묶음의 단계·작업 수는 글을 해석해 센다)
    public async Task<List<TemplateOption>> TemplateOptionsAsync(int categoryId)
    {
        var category = await CategoryForCreateAsync(categoryId) ?? throw new RuleException("과제 유형을 먼저 골라 주세요.", "categoryId");
        var list = new List<TemplateOption> { new(null, "기본 단계", category.StageTemplates.Count, category.StageTemplates.Sum(t => t.Works.Count)) };
        var sets = (await _db.TemplateSets.AsNoTracking().Where(s => s.CategoryId == categoryId && s.IsActive).ToListAsync())
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Id);
        foreach (var s in sets)
        {
            var parsed = TemplateSetText.Parse(s.Body);
            list.Add(new TemplateOption(s.Id, s.Name, parsed.Stages.Count, parsed.WorkCount));
        }
        return list;
    }

    // 고른 템플릿(기본 단계 또는 묶음)을 착수일에서 펼친 표. 법인을 골랐으면 입고 단계에 추천 입고일을 넣는다.
    // 묶음의 단계 이름이 기본 단계와 같으면 등록할 때 종류(검수·입고)·체크리스트를 이어받는다(붙여넣기 규칙)
    public async Task<TreeRows> TemplateRowsAsync(int categoryId, int? setId, DateOnly? startDate, int? locationId)
    {
        var category = await CategoryForCreateAsync(categoryId) ?? throw new RuleException("과제 유형을 먼저 골라 주세요.", "categoryId");
        var start = startDate ?? _clock.Today;
        Rules.ValidateStartDate(start, _clock.Today);
        List<StageTemplate> templates;
        if (setId is int id)
        {
            var set = await _db.TemplateSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.CategoryId == categoryId)
                ?? throw new RuleException("템플릿 묶음을 찾을 수 없습니다. 화면을 새로 고쳐 주세요.");
            var parsed = TemplateSetText.Parse(set.Body);
            if (parsed.Issues.Count > 0) throw new RuleException($"템플릿 묶음 '{set.Name}' 에 문제가 있습니다: {parsed.Issues[0].Message} 관리자에게 알려 주세요.");
            // 종류(검수·입고)는 이름이 같은 기본 단계에서 — 추천 입고일을 넣을 단계를 알아보려고
            foreach (var t in parsed.Stages)
                t.Kind = category.StageTemplates.FirstOrDefault(x => Same(x.Name, t.Name))?.Kind ?? StageKind.Normal;
            templates = parsed.Stages;
        }
        else templates = category.StageTemplates.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        if (templates.Count == 0) throw new RuleException("이 유형에는 기본 단계가 없습니다. 단계를 직접 넣어 주세요.");

        int? lead = null;
        if (locationId is int loc && loc > 0) lead = (await LocationsAsync()).CorporationOf(loc)?.OceanLeadDays;
        var text = TemplateText(templates, start, await CalendarAsync(), exampleWorks: false, lead, Tsv);
        return new TreeRows(text, await PreviewProjectPasteAsync(new ProjectPasteInput(categoryId, start, text)));
    }

    // 비슷한 과제 찾기: 이름에 검색어가 든 과제(같은 유형 먼저, 최근 순). 검색어가 없으면 같은 유형의 최근 과제
    public async Task<List<SimilarProject>> SimilarProjectsAsync(int categoryId, string? q, int take = 20)
    {
        var query = _db.LiveProjects.AsNoTracking();
        var term = (q ?? "").Trim();
        if (term.Length > 0) query = query.Where(p => p.Title.Contains(term));
        else query = query.Where(p => p.CategoryId == categoryId);
        var rows = await query.OrderByDescending(p => p.CategoryId == categoryId).ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(take)
            .Select(p => new
            {
                p.Id, p.Title, Category = p.Category!.Name, p.State, p.StartDate,
                Stages = p.Stages.Count, Works = p.Stages.SelectMany(s => s.Works).Count(),
            }).ToListAsync();
        return rows.Select(r => new SimilarProject(r.Id, r.Title, r.Category, Views.Label(r.State), r.StartDate, r.Stages, r.Works)).ToList();
    }

    // 고른 과제의 단계·작업을 새 착수일로 옮긴 표(복제와 같은 규칙: 근무일로 옮기고 의존 위반은 밀어 정리). 담당은 그대로,
    // 선행은 '끝나면 시작'으로만 옮긴다(붙여넣기 형식이 간격·유형을 담지 않으므로)
    public async Task<TreeRows> ProjectRowsAsync(int categoryId, int sourceId, DateOnly? startDate)
    {
        var src = await LoadForChangeAsync(sourceId) ?? throw new RuleException("과제를 찾을 수 없습니다. 삭제되었을 수 있습니다.");
        var start = startDate ?? _clock.Today;
        Rules.ValidateStartDate(start, _clock.Today);
        var cal = await CalendarAsync();
        DateOnly Shift(DateOnly d) => cal.Shift(d, cal.NextWorkingDay(src.StartDate), cal.NextWorkingDay(start));

        var copy = new Project { StartDate = start };
        var map = new Dictionary<int, WorkItem>();
        var stageOf = new Dictionary<WorkItem, Stage>();
        foreach (var s in Rules.Ordered(src))
        {
            var stage = new Stage { Name = s.Name, Kind = s.Kind, SortOrder = s.SortOrder, Parallel = s.Parallel, AutoTarget = s.AutoTarget,
                TargetDate = s.TargetDate == null ? null : Shift(s.TargetDate.Value) };
            foreach (var w in s.Works.OrderBy(w => w.PlanStart).ThenBy(w => w.Id))
            {
                var (ps, pe) = Rules.Place(Shift(cal.NextWorkingDay(w.PlanStart)), Rules.WorkDays(w, cal), cal);
                var c = new WorkItem { Id = w.Id, Title = w.Title, OwnerId = w.OwnerId, PlanStart = ps, PlanEnd = pe };
                map[w.Id] = c;
                stageOf[c] = stage;
                stage.Works.Add(c);
            }
            copy.Stages.Add(stage);
        }
        foreach (var l in src.Links.Where(l => map.ContainsKey(l.PredecessorId) && map.ContainsKey(l.SuccessorId)))
            copy.Links.Add(new WorkLink { Predecessor = map[l.PredecessorId], PredecessorId = l.PredecessorId, Successor = map[l.SuccessorId], SuccessorId = l.SuccessorId, Type = LinkType.FS });
        foreach (var m in Rules.Reschedule(copy, cal))
        {
            m.Work.PlanStart = m.NewStart;
            m.Work.PlanEnd = m.NewEnd;
        }

        var ownerIds = map.Values.Where(w => w.OwnerId != null).Select(w => w.OwnerId!.Value).Distinct().ToList();
        var ownerRows = await _db.Users.AsNoTracking().Where(u => ownerIds.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync();
        var owners = ownerRows.ToDictionary(u => u.Id, u => u.Name);
        var lines = new List<string> { Tsv(PasteColumns.All) };
        foreach (var stage in copy.Stages)
        {
            // 작업에 맞추는 단계는 목표일을 비워 둔다(등록할 때 작업 일정으로 다시 채운다)
            lines.Add(Tsv(stage.Name, null, null, null, stage.AutoTarget && stage.Works.Count > 0 ? null : stage.TargetDate == null ? null : Fmt(stage.TargetDate),
                null, null, stage.Parallel && copy.Stages[0] != stage ? "동시" : null));
            foreach (var w in stage.Works)
            {
                var link = copy.Links.FirstOrDefault(l => ReferenceEquals(l.Successor, w));
                var pred = link?.Predecessor;
                var predStage = pred == null ? null : stageOf[pred];
                lines.Add(Tsv(stage.Name, w.Title, w.OwnerId is int o ? owners.GetValueOrDefault(o) : null, Fmt(w.PlanStart), Fmt(w.PlanEnd),
                    predStage == null || ReferenceEquals(predStage, stage) ? null : predStage.Name, pred?.Title, null));
            }
        }
        var text = string.Join("\n", lines) + "\n";
        return new TreeRows(text, await PreviewProjectPasteAsync(new ProjectPasteInput(categoryId, start, text)));
    }

    // 작업 기간(근무일)을 고치면 종료일을 서버가 정한다 — 화면은 근무일을 계산하지 않는다
    public async Task<DateOnly> WorkEndAsync(DateOnly start, int days)
    {
        if (days < 1 || days > 999) throw new RuleException("기간은 1~999 근무일로 입력해 주세요.", "days");
        var cal = await CalendarAsync();
        return Rules.Place(cal.NextWorkingDay(start), days, cal).End;
    }

    // 표 글은 TAB 으로 나눈다 — 이름에 쉼표가 있어도 칸이 갈리지 않게(InputText.Cells 는 TAB 이 있으면 TAB 으로만 나눈다)
    private static string Tsv(params string?[] cells) => string.Join("\t", cells.Select(c => (c ?? "").Replace("\t", " ").Replace("\n", " ")));
}
