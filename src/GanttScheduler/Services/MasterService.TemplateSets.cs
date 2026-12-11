using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 관리 > 유형·단계 > 템플릿 묶음 한 줄 (Issues: 글 해석 문제 — 문제가 있는 묶음은 등록 화면에서 고를 때 거절된다)
public record TemplateSetView(int Id, int CategoryId, string Name, string Body, bool Active, int Sort, int Stages, int Works, List<string> Issues);

public record TemplateSetSave(int? Id, int CategoryId, string? Name, string? Body);

// 해석 결과 미리보기: 단계 줄마다 이름·기간·작업 수, 문제 목록
public record TemplateSetPreview(List<TemplateSetStageView> Stages, List<string> Issues);
public record TemplateSetStageView(string Name, int? DefaultWorkDays, bool Parallel, List<string> Works);

// 유형의 단계·작업 템플릿 묶음(기본 단계 외의 다른 구성). 글 형식·해석은 Domain/TemplateSetText
public partial class MasterService
{
    public async Task<List<TemplateSetView>> TemplateSetsAsync(int categoryId) =>
        (await _db.TemplateSets.AsNoTracking().Where(s => s.CategoryId == categoryId).ToListAsync())
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Id)
            .Select(s =>
            {
                var parsed = TemplateSetText.Parse(s.Body);
                return new TemplateSetView(s.Id, s.CategoryId, s.Name, s.Body, s.IsActive, s.SortOrder, parsed.Stages.Count, parsed.WorkCount,
                    parsed.Issues.Select(IssueText).ToList());
            }).ToList();

    public static TemplateSetPreview PreviewTemplateSet(string? body)
    {
        var parsed = TemplateSetText.Parse(body);
        return new TemplateSetPreview(parsed.Stages.Select(t => new TemplateSetStageView(t.Name, t.DefaultWorkDays, t.Parallel,
                t.Works.Select(w => $"{w.Title} (+{w.OffsetWorkDays}, {w.DurationWorkDays}일)").ToList())).ToList(),
            parsed.Issues.Select(IssueText).ToList());
    }

    // 새 묶음의 시작 글: 유형의 기본 단계·작업 템플릿
    public async Task<string> TemplateSetStarterAsync(int categoryId)
    {
        var category = await _db.Categories.AsNoTracking().Include(c => c.StageTemplates).ThenInclude(t => t.Works).AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == categoryId) ?? throw NotFound();
        return TemplateSetText.Write(category.StageTemplates);
    }

    public async Task SaveTemplateSetAsync(TemplateSetSave input)
    {
        RequireAdmin();
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) throw new RuleException("묶음 이름 입력", "name");
        if (name.Length > Limits.TemplateSetName) throw new RuleException($"이름은 {Limits.TemplateSetName}자 이내로 입력", "name");
        var body = (input.Body ?? "").Replace("\r", "").Trim() + "\n";
        if (body.Length > Limits.TemplateSetBody) throw new RuleException($"내용은 {Limits.TemplateSetBody}자 이내로 입력", "body");
        var parsed = TemplateSetText.Parse(body);
        if (parsed.Issues.Count > 0) throw new RuleException(IssueText(parsed.Issues[0]), "body");
        await RequireParentAsync(_db.Categories.Where(c => c.Id == input.CategoryId), "유형");

        TemplateSet e;
        var siblings = await _db.TemplateSets.Where(s => s.CategoryId == input.CategoryId).ToListAsync();
        if (siblings.Any(s => s.Id != input.Id && string.Equals(s.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
            throw new RuleException("이 유형에 같은 이름의 묶음이 있음", "name");
        if (input.Id == null)
        {
            e = new TemplateSet { CategoryId = input.CategoryId, SortOrder = NextSort(siblings.Select(s => s.SortOrder)) };
            _db.TemplateSets.Add(e);
        }
        else e = siblings.FirstOrDefault(s => s.Id == input.Id.Value) ?? throw NotFound();
        Diff("이름", e.Name, name);
        // 내용은 길어 이력에 글을 담지 않고 단계·작업 수만 남긴다
        if (e.Id != 0 && e.Body != body)
        {
            var before = TemplateSetText.Parse(e.Body);
            Diff("내용", $"단계 {before.Stages.Count}·작업 {before.WorkCount}", $"단계 {parsed.Stages.Count}·작업 {parsed.WorkCount}" + (before.Stages.Count == parsed.Stages.Count && before.WorkCount == parsed.WorkCount ? " (고침)" : ""));
        }
        e.Name = name;
        e.Body = body;
        LogSave("template-set", e, () => e.Id, "템플릿 묶음", name);
        await _db.SaveChangesAsync();
    }

    // 사용 중지/다시 사용(Active) 또는 삭제(Active 없음). 묶음은 과제가 참조하지 않으므로(등록 시점 복사) 지워도 된다
    public async Task ToggleTemplateSetAsync(int id, bool? active)
    {
        RequireAdmin();
        var e = await _db.TemplateSets.FirstOrDefaultAsync(s => s.Id == id) ?? throw NotFound();
        if (active == null)
        {
            _db.TemplateSets.Remove(e);
            LogToggle("template-set", e.Id, "템플릿 묶음", e.Name, null, null);
        }
        else
        {
            var was = e.IsActive;
            e.IsActive = active.Value;
            LogToggle("template-set", e.Id, "템플릿 묶음", e.Name, was, e.IsActive);
        }
        await _db.SaveChangesAsync();
    }

    public async Task MoveTemplateSetAsync(int id, int dir, int? toId = null)
    {
        RequireAdmin();
        var e = await _db.TemplateSets.FirstOrDefaultAsync(s => s.Id == id) ?? throw NotFound();
        var all = await _db.TemplateSets.Where(s => s.CategoryId == e.CategoryId).ToListAsync();
        if (Swap(all.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList(), e, dir, (x, v) => x.SortOrder = v, x => x.Id == toId)) LogMove("template-set", e.Id, "템플릿 묶음", e.Name, dir);
        await _db.SaveChangesAsync();
    }

    private static string IssueText(TemplateSetText.Issue i) => i.Line > 0 ? $"{i.Line}번째 줄: {i.Message}" : i.Message;
}
