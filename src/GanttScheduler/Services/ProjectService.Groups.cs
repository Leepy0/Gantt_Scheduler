using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 프로젝트(과제 묶음) 입력. Owner: 담당자 이름(과제 담당과 같은 방식으로 찾거나 만든다). State: active·hold·dropped·done
public record GroupInput(string? Name, string? Owner, DateOnly? TargetDate, string? Description, string? State = null, int? Version = null);

// 프로젝트 화면의 과제 한 줄. Expected: 과제 예상 종료(Rules.ExpectedEnd), Slack: 완료 목표까지의 여유 근무일(Rules.GroupSlack)
public record GroupStage(int Id, string Name, string Status, DateOnly? PlanFrom, DateOnly? TargetDate, DateOnly? ActualFrom, DateOnly? ActualTo,
    DateOnly? CompletedDate, int LateDays, bool DoneLate, DateOnly? WorksFrom, DateOnly? WorksActualFrom, DateOnly? Forecast);

public record GroupMember(int Id, int Version, string Title, string Corporation, string Category, string Owner, string State, string StateLabel,
    int Progress, int DelayDays, bool AtRisk, int RiskDays, string? CurrentStage, DateOnly StartDate, DateOnly? EndTarget,
    DateOnly? Expected, int? Slack, List<GroupStage> Stages);

// 묶인 과제끼리의 단계 연결(StageLink — 과제 상세의 '다른 과제 단계에 연결'). From = 선행 단계, To = 후행 단계
public record GroupLink(int Id, int FromStage, int ToStage, int FromProject, int ToProject, int Lag, bool Violated, string Text);

// 프로젝트 요약. Expected·ExpectedBy: 가장 늦은 과제 예상 종료와 그 과제, Slack: 완료 목표 대비 여유(근무일)
public record GroupSummary(int Total, int Active, int Hold, int Done, int Dropped, int Delayed, int AtRisk, int Progress,
    DateOnly? Start, DateOnly? Expected, string? ExpectedBy, int? Slack);

public record GroupView(int Id, int Version, string Name, string? Description, int OwnerId, string Owner, string State, string StateLabel,
    DateOnly? TargetDate, DateTime UpdatedAt, GroupSummary Summary, List<GroupMember> Members, List<GroupLink> Links, bool CanDelete);

// 프로젝트 목록 한 줄
public record GroupRow(int Id, string Name, string Owner, string State, string StateLabel, DateOnly? TargetDate, GroupSummary Summary, List<string> Titles);

// 프로젝트에 넣을 수 있는 과제(아직 어느 프로젝트에도 없는 과제)
public record GroupCandidate(int Id, string Title, string State, string Corporation);

// 프로젝트(과제 묶음, ProjectGroup). 과제를 넣고 빼는 것은 과제가 바뀌는 일이라 과제마다 활동을 남기고 과제 버전을 올린다.
// 프로젝트 자체의 이름·목표일 변경은 과제 이력에 남기지 않는다 — 과제의 '마지막 변경'(정체 판정)을 건드리지 않게
public partial class ProjectService
{
    public static readonly string[] GroupStates = { "active", "hold", "done", "dropped" };

    // 프로젝트 목록: 진행·보류 먼저, 그다음 완료 목표가 이른 순
    public async Task<List<GroupRow>> GroupsAsync()
    {
        var groups = await _db.ProjectGroups.AsNoTracking().Include(g => g.Owner).ToListAsync();
        if (groups.Count == 0) return new();
        var members = await MemberViewsAsync(q => q.Where(p => p.GroupId != null));
        var cal = await CalendarAsync();
        return groups
            .OrderBy(g => g.State is ProjectState.Active or ProjectState.Hold ? 0 : 1)
            .ThenBy(g => g.TargetDate ?? DateOnly.MaxValue).ThenBy(g => g.Id)
            .Select(g =>
            {
                var mine = members.Where(m => m.GroupId == g.Id).Select(m => m.View).ToList();
                return new GroupRow(g.Id, g.Name, g.Owner?.Name ?? "", Views.Key(g.State), Views.Label(g.State), g.TargetDate,
                    Summarize(mine, g.TargetDate, cal), mine.Select(m => m.Title).ToList());
            }).ToList();
    }

    public async Task<GroupView?> GroupViewAsync(int id)
    {
        var g = await _db.ProjectGroups.AsNoTracking().Include(x => x.Owner).FirstOrDefaultAsync(x => x.Id == id);
        if (g == null) return null;
        var rows = await MemberViewsAsync(q => q.Where(p => p.GroupId == id));
        var cal = await CalendarAsync();
        var today = _clock.Today;
        var views = rows.Select(r => r.View).ToList();
        var order = views
            .OrderBy(v => v.State == "dropped" ? 1 : 0)
            .ThenBy(v => v.StartDate).ThenBy(v => v.Id).ToList();
        var members = order.Select(v =>
        {
            var expected = Rules.ExpectedEnd(v, today);
            return new GroupMember(v.Id, v.Version, v.Title, v.Corporation, v.Category, v.Owner, v.State, v.StateLabel,
                v.Progress, v.DelayDays, v.AtRisk, v.RiskDays, v.CurrentStage, v.StartDate, v.EndTarget,
                expected, v.State is "done" or "dropped" ? null : Rules.GroupSlack(expected, g.TargetDate, cal),
                v.Stages.Select(s => new GroupStage(s.Id, s.Name, s.Status, s.PlanFrom, s.TargetDate, s.ActualFrom, s.ActualTo,
                    s.CompletedDate, s.LateDays, s.DoneLate, s.WorksFrom, s.WorksActualFrom, s.Forecast)).ToList());
        }).ToList();

        // 묶인 과제끼리의 단계 연결만 보인다(밖의 과제와의 연결은 과제 상세에서 본다)
        var ids = views.Select(v => v.Id).ToHashSet();
        var links = rows.SelectMany(r => r.Links).DistinctBy(l => l.Id)
            .Where(l => l.PredecessorStage != null && l.SuccessorStage != null
                        && ids.Contains(l.PredecessorStage.ProjectId) && ids.Contains(l.SuccessorStage.ProjectId))
            .Select(l => new GroupLink(l.Id, l.PredecessorStageId, l.SuccessorStageId, l.PredecessorStage!.ProjectId, l.SuccessorStage!.ProjectId,
                l.LagDays, Rules.StageLinkViolated(l, l.PredecessorStage, l.SuccessorStage, cal),
                $"{l.PredecessorStage.Project?.Title} · {l.PredecessorStage.Name} → {l.SuccessorStage.Project?.Title} · {l.SuccessorStage.Name}"
                + (l.LagDays != 0 ? $" (간격 {l.LagDays}일)" : "")))
            .ToList();

        return new GroupView(g.Id, g.Version, g.Name, g.Description, g.OwnerId, g.Owner?.Name ?? "", Views.Key(g.State), Views.Label(g.State),
            g.TargetDate, g.UpdatedAt, Summarize(views, g.TargetDate, cal), members, links, CanDeleteGroup(g));
    }

    // 넣을 수 있는 과제: 휴지통 밖이고 아직 어느 프로젝트에도 없는 과제(진행·보류 먼저, 최근 변경 순)
    public async Task<List<GroupCandidate>> GroupCandidatesAsync()
    {
        var locations = await LocationsAsync();
        var rows = await _db.LiveProjects.AsNoTracking().Where(p => p.GroupId == null)
            .Select(p => new { p.Id, p.Title, p.State, p.CorporationId, p.UpdatedAt }).ToListAsync();
        return rows.OrderBy(p => p.State is ProjectState.Active or ProjectState.Hold ? 0 : 1).ThenByDescending(p => p.UpdatedAt).ThenBy(p => p.Id)
            .Select(p => new GroupCandidate(p.Id, p.Title, Views.Label(p.State), locations.Get(p.CorporationId)?.Name ?? "")).ToList();
    }

    public async Task<int> CreateGroupAsync(GroupInput input)
    {
        var name = Text(input.Name, Limits.GroupName, "프로젝트 이름", "name", required: true)!;
        var owner = await _users.ResolveAsync(input.Owner) ?? _me.User!;
        if (input.TargetDate != null) Rules.ValidateGroupTarget(input.TargetDate.Value, _clock.Today);
        var now = _clock.UtcNow;
        var g = new ProjectGroup
        {
            Name = name,
            Description = Text(input.Description, Limits.Description, "설명", "description"),
            OwnerId = owner.Id,
            TargetDate = input.TargetDate,
            State = ProjectState.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (owner.Id == 0) g.Owner = owner;
        _db.ProjectGroups.Add(g);
        await _db.SaveChangesAsync();
        return g.Id;
    }

    public async Task UpdateGroupAsync(int id, GroupInput input)
    {
        var g = await RequireGroupAsync(id);
        CheckGroupVersion(input.Version, g);
        var name = Text(input.Name, Limits.GroupName, "프로젝트 이름", "name", required: true)!;
        if (string.IsNullOrWhiteSpace(input.Owner)) throw new RuleException("담당자 입력", "owner");
        var owner = await _users.ResolveAsync(input.Owner, keepId: g.OwnerId);
        if (input.TargetDate != null && input.TargetDate != g.TargetDate) Rules.ValidateGroupTarget(input.TargetDate.Value, _clock.Today);
        g.Name = name;
        g.Description = Text(input.Description, Limits.Description, "설명", "description");
        g.TargetDate = input.TargetDate;
        if (input.State != null)
            g.State = Enum.TryParse<ProjectState>(input.State, ignoreCase: true, out var st) && GroupStates.Contains(input.State.ToLowerInvariant())
                ? st : throw new RuleException("상태를 다시 선택", "state");
        if (owner != null && owner.Id != g.OwnerId) { g.Owner = owner; if (owner.Id != 0) g.OwnerId = owner.Id; }
        g.Version++;
        g.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync();
    }

    // 프로젝트 삭제: 과제는 그대로 두고 묶음만 푼다(과제마다 활동). 담당자·관리자만
    public async Task DeleteGroupAsync(int id, int? version = null)
    {
        var g = await RequireGroupAsync(id);
        CheckGroupVersion(version, g);
        if (!CanDeleteGroup(g)) throw new RuleException("프로젝트는 담당자나 관리자만 지울 수 있음");
        // 휴지통 과제도 함께 푼다 — 복원했을 때 없는 프로젝트를 가리키지 않게(FK 의 SetNull 과 같은 결과를 활동과 함께)
        foreach (var p in await _db.Projects.Where(p => p.GroupId == id).ToListAsync())
            Ungroup(p, $"프로젝트 삭제로 '{g.Name}'에서 빠짐");
        _db.ProjectGroups.Remove(g);
        await _db.SaveChangesAsync();
    }

    // 과제를 프로젝트에 넣는다. 다른 프로젝트에 있는 과제는 거절한다(과제는 한 프로젝트에만) — 옮기려면 먼저 빼야 한다
    public async Task AddToGroupAsync(int groupId, int projectId, int? version = null)
    {
        var g = await RequireGroupAsync(groupId);
        var p = await _db.LiveProjects.FirstOrDefaultAsync(x => x.Id == projectId)
            ?? throw new RuleException("과제를 찾을 수 없음. 삭제되었을 수 있음");
        CheckVersion(version, p.Version, p.Id);
        if (p.GroupId == groupId) return;
        if (p.GroupId != null) throw new RuleException("이미 다른 프로젝트에 들어 있는 과제. 그 프로젝트에서 먼저 빼기");
        p.GroupId = groupId;
        p.Activities.Add(NewActivity(ActivityType.Edited, $"과제 정보 수정: 프로젝트 → {g.Name}"));
        p.Version++;
        p.UpdatedAt = _clock.UtcNow;
        g.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync();
    }

    // 과제 넣기·빼기 한 번에: keep 에 없는 묶인 과제는 빼고 add 의 과제는 넣는다. 하나라도 거절되면 아무것도 저장하지 않는다(한 번의 SaveChanges)
    public async Task SetGroupMembersAsync(int groupId, IReadOnlyCollection<int> keep, IReadOnlyCollection<int> add)
    {
        var g = await RequireGroupAsync(groupId);
        var now = _clock.UtcNow;
        var members = await _db.LiveProjects.Where(p => p.GroupId == groupId).ToListAsync();
        var keepSet = keep.ToHashSet();
        var changed = 0;
        foreach (var p in members.Where(p => !keepSet.Contains(p.Id)))
        {
            Ungroup(p, $"프로젝트 '{g.Name}'에서 뺌");
            changed++;
        }
        var addIds = add.Distinct().Where(id => members.All(m => m.Id != id)).ToList();
        if (addIds.Count > 0)
        {
            var adding = await _db.LiveProjects.Where(p => addIds.Contains(p.Id)).ToListAsync();
            if (adding.Count != addIds.Count) throw new RuleException("고른 과제 중 찾을 수 없는 과제가 있음. 새로고침");
            foreach (var p in adding)
            {
                if (p.GroupId != null) throw new RuleException($"'{p.Title}'은(는) 이미 다른 프로젝트에 있음. 그 프로젝트에서 먼저 빼기");
                p.GroupId = groupId;
                p.Activities.Add(NewActivity(ActivityType.Edited, $"과제 정보 수정: 프로젝트 → {g.Name}"));
                p.Version++;
                p.UpdatedAt = now;
                changed++;
            }
        }
        if (changed == 0) return;
        g.UpdatedAt = now;
        await _db.SaveChangesAsync();
    }

    public async Task RemoveFromGroupAsync(int groupId, int projectId, int? version = null)
    {
        var g = await RequireGroupAsync(groupId);
        var p = await _db.LiveProjects.FirstOrDefaultAsync(x => x.Id == projectId && x.GroupId == groupId)
            ?? throw new RuleException("이 프로젝트에 든 과제가 아님. 새로고침");
        CheckVersion(version, p.Version, p.Id);
        Ungroup(p, $"프로젝트 '{g.Name}'에서 뺌");
        g.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync();
    }

    private void Ungroup(Project p, string text)
    {
        p.GroupId = null;
        p.Activities.Add(NewActivity(ActivityType.Edited, "과제 정보 수정: " + text));
        p.Version++;
        p.UpdatedAt = _clock.UtcNow;
    }

    private bool CanDeleteGroup(ProjectGroup g) => _me.IsAdmin || (_me.User != null && g.OwnerId == _me.User.Id);

    private async Task<ProjectGroup> RequireGroupAsync(int id) =>
        await _db.ProjectGroups.FirstOrDefaultAsync(g => g.Id == id) ?? throw new RuleException("프로젝트를 찾을 수 없음. 삭제되었을 수 있음");

    // 프로젝트는 과제가 아니라 ConflictException(과제 Id)을 쓰지 않는다 — 같은 409 안내를 쓰되 Id 는 0
    private static void CheckGroupVersion(int? sent, ProjectGroup g)
    {
        if (sent != null && sent.Value != g.Version) throw new ConflictException(0);
    }

    private sealed record MemberRow(int GroupId, ProjectView View, List<StageLink> Links);

    // 묶인 과제의 화면 모델(목록·대시보드와 같은 판정 — 전진 계산·과제 간 연결·정체). 연결은 그 과제들의 단계 것만 읽는다
    private async Task<List<MemberRow>> MemberViewsAsync(Func<IQueryable<Project>, IQueryable<Project>> filter)
    {
        var all = await AllAsync(filter, withLinks: true);
        if (all.Count == 0) return new();
        var cross = await CrossLinksAsync(all.SelectMany(p => p.Stages).Select(s => s.Id).ToList());
        // CrossLinksAsync 는 단계에 과제 제목까지 싣는다. 위반 계산·문구가 쓴다
        var risk = new RiskContext(await CalendarAsync(), cross, _clock.UtcNow);
        var locations = await LocationsAsync();
        return all.Select(p =>
        {
            var stageIds = p.Stages.Select(s => s.Id).ToHashSet();
            return new MemberRow(p.GroupId!.Value, Dashboard.ViewOf(p, locations, _clock.Today, risk),
                cross.Where(l => stageIds.Contains(l.PredecessorStageId) || stageIds.Contains(l.SuccessorStageId)).ToList());
        }).ToList();
    }

    private GroupSummary Summarize(List<ProjectView> views, DateOnly? target, WorkCalendar cal)
    {
        var today = _clock.Today;
        var ends = views.Select(v => (v, End: Rules.ExpectedEnd(v, today))).Where(x => x.End != null).ToList();
        var last = ends.OrderByDescending(x => x.End).FirstOrDefault();
        var expected = last.End;
        return new GroupSummary(views.Count,
            views.Count(v => v.State == "active"), views.Count(v => v.State == "hold"),
            views.Count(v => v.State == "done"), views.Count(v => v.State == "dropped"),
            views.Count(v => v.DelayDays > 0), views.Count(v => v.AtRisk),
            Rules.GroupProgress(views),
            views.Count == 0 ? null : views.Min(v => v.StartDate),
            expected, last.v?.Title, Rules.GroupSlack(expected, target, cal));
    }
}
