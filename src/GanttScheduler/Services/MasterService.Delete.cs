using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 기준 정보 삭제 — '사용 중지'(숨김, 기존 과제는 그대로)와 따로 고르는 '삭제'(행을 지움).
// 과제·사용자·기록이 가리키는 항목은 지우지 않는다: 지우면 옛 과제의 법인·유형·기기 표시가 빈칸이 되고, 휴지통 과제를 복원할 때도 깨진다.
// 휴지통 과제도 아직 행이 있어 FK 로 묶여 있으므로 함께 센다(영구 삭제되거나 자동 정리되면 지울 수 있다).
// 협력사·과제 구분은 과제에 이름(글자)으로만 남으므로 쓰인 적이 있어도 지울 수 있다.
public partial class MasterService
{
    public async Task DeleteAsync(MasterRef r)
    {
        RequireAdmin();
        Notice = null;
        switch (r.Kind)
        {
            case "location":
            {
                var e = await _db.Locations.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                // 제품군은 법인 공통 — 모든 법인의 같은 제품군을 함께 지운다(어느 법인에서든 하위 항목이 있거나 과제가 쓰면 거절)
                var targets = e.Level == 2 ? await SameGroupsAsync(e.Name) : new List<Location> { e };
                var ids = targets.Select(x => x.Id).ToList();
                await NoChildrenAsync(_db.Locations.Where(x => x.ParentId != null && ids.Contains(x.ParentId.Value)).CountAsync());
                await NotUsedByProjectsAsync(_db.Projects.Where(p => ids.Contains(p.LocationId) || ids.Contains(p.CorporationId)));
                _db.Locations.RemoveRange(targets);
                LogToggle("location", e.Id, LocationLevels[e.Level - 1], e.Name, null, null);
                break;
            }
            case "category" when r.Level == 1:
            {
                var e = await _db.Categories.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                await NotUsedByProjectsAsync(_db.Projects.Where(p => p.CategoryId == e.Id));
                // 딸린 단계·작업 템플릿과 템플릿 묶음은 과제가 등록할 때 복사해 가므로(규칙 9) 함께 지워도 기존 과제는 그대로다.
                // 기본 작업끼리의 선행은 DB 의 자기 참조 FK 가 cascade 하지 않으므로 먼저 끊는다
                var stages = await _db.StageTemplates.Include(x => x.CheckItems).Include(x => x.Works).Where(x => x.CategoryId == e.Id).ToListAsync();
                foreach (var t in stages)
                {
                    foreach (var w in t.Works) w.PredecessorTemplateWorkId = null;
                    _db.TemplateWorks.RemoveRange(t.Works);
                    _db.TemplateCheckItems.RemoveRange(t.CheckItems);
                }
                _db.StageTemplates.RemoveRange(stages);
                _db.TemplateSets.RemoveRange(await _db.TemplateSets.Where(x => x.CategoryId == e.Id).ToListAsync());
                _db.Categories.Remove(e);
                LogToggle("category", e.Id, "유형", e.Name, null, null);
                break;
            }
            case "equipment":
            {
                var e = await _db.EquipmentTypes.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                await NoChildrenAsync(_db.EquipmentTypes.Where(x => x.ParentId == e.Id).CountAsync());
                var ids = await _db.ProjectEquipments.Where(x => x.EquipmentTypeId == e.Id).Select(x => x.ProjectId).Distinct().ToListAsync();
                await NotUsedByProjectsAsync(_db.Projects.Where(p => ids.Contains(p.Id)));
                _db.EquipmentTypes.Remove(e);
                LogToggle("equipment", e.Id, e.ParentId == null ? "기기 대분류" : "기기 하위 타입", e.Name, null, null);
                break;
            }
            case "container":
            {
                var e = await _db.ContainerTypes.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                var ids = await _db.ProjectContainers.Where(x => x.ContainerTypeId == e.Id).Select(x => x.ProjectId).Distinct().ToListAsync();
                await NotUsedByProjectsAsync(_db.Projects.Where(p => ids.Contains(p.Id)));
                _db.ContainerTypes.Remove(e);
                LogToggle("container", e.Id, "용기", e.Name, null, null);
                break;
            }
            case "vendor":
            {
                var e = await _db.Vendors.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                _db.Vendors.Remove(e);
                LogToggle("vendor", e.Id, "협력사", e.Name, null, null);
                Notice = "협력사 삭제 완료. 기존 과제에 적힌 협력사 이름은 그대로 남음";
                break;
            }
            case "purpose":
            {
                var e = await _db.ProjectPurposes.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                _db.ProjectPurposes.Remove(e);
                LogToggle("purpose", e.Id, "과제 구분", e.Name, null, null);
                break;
            }
            case "reason":
            {
                var e = await _db.DelayReasons.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                // 활동의 ReasonCode 는 FK 없는 참조라 DB 는 막지 않는다 — 지우면 사유 분석에서 그 기록의 분류가 사라지므로 여기서 막는다
                var used = await _db.Activities.CountAsync(a => a.ReasonCode == e.Id);
                if (used > 0)
                    throw new RuleException($"일정 변경 기록 {used}건(휴지통 과제 포함)이 이 분류를 쓰고 있어 삭제할 수 없음. 새 기록에서 숨기려면 사용 중지");
                _db.DelayReasons.Remove(e);
                LogToggle("reason", e.Id, "지연 사유", e.Name, null, null);
                break;
            }
            case "org":
            {
                var e = await _db.OrgUnits.FirstOrDefaultAsync(x => x.Id == r.Id) ?? throw NotFound();
                await NoChildrenAsync(_db.OrgUnits.Where(x => x.ParentId == e.Id).CountAsync());
                // 사용 중지한 사용자도 소속(FK)을 가리키므로 함께 센다
                var people = await _db.Users.CountAsync(u => u.OrgUnitId == e.Id);
                if (people > 0)
                    throw new RuleException($"사용자 {people}명(사용 중지 포함)이 이 소속이라 삭제할 수 없음. 소속을 옮기거나 사용 중지");
                _db.OrgUnits.Remove(e);
                LogToggle("org", e.Id, e.Level == 1 ? "그룹" : "파트", e.Name, null, null);
                break;
            }
            case "user":
                throw new RuleException("사용자는 삭제하지 않음. 사용 중지하거나 다른 사용자로 합치기");
            default:
                // 단계·체크 항목·작업 템플릿·공휴일은 원래 '삭제'만 있다(ToggleAsync)
                await ToggleAsync(r with { Active = null });
                return;
        }
        await _db.SaveChangesAsync();
    }

    private static async Task NoChildrenAsync(Task<int> children)
    {
        var n = await children;
        if (n > 0) throw new RuleException($"하위 항목 {n}개가 있어 삭제할 수 없음. 하위 항목을 먼저 삭제하거나, 사용 중지");
    }

    // 진행·완료 과제와 휴지통 과제를 나눠 알린다 — 휴지통만 남았으면 영구 삭제로 풀 수 있다
    private static async Task NotUsedByProjectsAsync(IQueryable<Project> projects)
    {
        var live = await projects.CountAsync(p => p.DeletedAt == null);
        if (live > 0)
            throw new RuleException($"과제 {live}건이 쓰고 있어 삭제할 수 없음. 사용 중지하면 기존 과제는 그대로 두고 새 과제에서만 숨김");
        var trash = await projects.CountAsync(p => p.DeletedAt != null);
        if (trash > 0)
            throw new RuleException($"휴지통의 과제 {trash}건이 쓰고 있어 삭제할 수 없음. 휴지통에서 영구 삭제한 뒤 다시 시도하거나, 사용 중지");
    }
}
