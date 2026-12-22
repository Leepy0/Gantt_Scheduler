using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 상세 '표 편집': 등록 화면과 같은 단계·작업 트리 표로 여러 단계·작업을 고치고 한 번에 저장한다.
// 화면은 표의 줄을 그대로 보낸다 — Key: 줄 이름(기존 단계 's12'·작업 'w34', 새 줄 'n…'), Changed: 화면이 연 때의 값과 다르게 고친 줄.
// 저장은 고친 줄만 단계·작업 시트와 같은 저장(SaveStageCoreAsync·SaveWorkCoreAsync)으로 하나씩 적용하고, 한 트랜잭션으로 묶어
// 중간에 규칙으로 거절되면 아무것도 바꾸지 않는다. 검사·활동 이력·알림·후행 밀기는 시트에서 하나씩 저장할 때와 같다
public record TableStageRow(string Key, int? Id, int? Version, string? Name, DateOnly? TargetDate, bool Parallel, bool Changed);

// 선행 하나: 선행 줄의 Key, 유형('fs'·'ss'·'ff'), 간격(근무일)
public record TableLink(string Key, string? Type = null, int LagDays = 0);

// Links: 선행 목록(비우면 선행 없음). Fit: 선행을 고른 뒤 사람이 날짜를 고치지 않은 줄 — 미리보기가 PlanStart~PlanEnd(고르기 전 일정)를
// 선행 뒤로 옮긴 일정을 돌려주고 화면이 그 줄에 채운다. 저장은 화면에 채워진 날짜 그대로 한다
public record TableWorkRow(string Key, int? Id, int? Version, string StageKey, string? Title, string? Owner,
                           DateOnly? PlanStart, DateOnly? PlanEnd, List<TableLink>? Links, bool Changed, bool Fit = false);

public record TableDelete(int Id, int? Version);

public record TableInput(int ProjectId, List<TableStageRow>? Stages, List<TableWorkRow>? Works,
                         List<TableDelete>? DeletedStages, List<TableDelete>? DeletedWorks, string? Reason = null, int? ReasonCode = null);

// 표 미리보기의 한 줄: 근무일(작업), 작업 기준 목표일·간격·단계 시작 기준일(단계), 저장하면 거절될 문제
// SuggestStart·SuggestEnd: 날짜를 비운 새 작업 줄에 넣을 일정(선행 다음 근무일 또는 단계 시작일부터 기본 기간), Fit 줄은 선행에 맞춘 일정 — 화면이 그 줄에 채운다
// Fitted: Fit 줄이 선행과 겹쳐 뒤로 옮겨짐. OverStage: 그 결과 단계 목표일을 넘는 달력 일수(안 넘으면 0)
public record TableRowCalc(string Key, int? WorkDays, DateOnly? Target, bool Auto, int? Gap, DateOnly? From, List<RowIssue> Issues,
                           DateOnly? SuggestStart = null, DateOnly? SuggestEnd = null, bool Fitted = false, int OverStage = 0);

// NeedsReason: 이미 정한 목표일·목표 일정을 바꾸는 줄이 있고 계획 일정이 확정돼 있어 사유가 필요함.
// Pushed: 저장하면 함께 밀리는(표에서 고치지 않은) 후행 작업 이름
public record TablePreview(List<TableRowCalc> Rows, int ErrorCount, bool NeedsReason, List<string> Pushed, List<string> NewOwners);

public partial class ProjectService
{
    // ── 미리보기 ─────────────────────────────────────────────────────────

    // 표의 값을 과제 복사본에 옮겨 담아 저장할 때와 같은 규칙으로 본다. 저장하지 않는다
    public async Task<TablePreview> PreviewTableAsync(TableInput input)
    {
        var p = await PlanGraphAsync(input.ProjectId);
        var baselineAt = await _db.LiveProjects.AsNoTracking().Where(x => x.Id == input.ProjectId).Select(x => x.BaselineAt).FirstOrDefaultAsync();
        var cal = await CalendarAsync();
        var users = (await _db.Users.AsNoTracking().Select(u => new { u.Name, u.IsActive }).ToListAsync())
            .GroupBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().IsActive, StringComparer.OrdinalIgnoreCase);

        var stageRows = input.Stages ?? new();
        var workRows = input.Works ?? new();
        var issues = new Dictionary<string, List<RowIssue>>();
        List<RowIssue> IssuesOf(string key) => issues.TryGetValue(key, out var l) ? l : issues[key] = new List<RowIssue>();

        // 원래 값(바뀐 날짜만 범위를 본다 — 저장과 같다)
        var oldStages = p.Stages.ToDictionary(s => s.Id, s => (s.TargetDate, s.Name));
        var oldWorks = p.Stages.SelectMany(s => s.Works).ToDictionary(w => w.Id, w => (w.PlanStart, w.PlanEnd, w.StageId));
        var needsReason = false;

        // 단계: 표 순서대로 다시 세운다(지운 단계는 뺀다)
        var stages = new Dictionary<string, Stage>();
        var ordered = new List<Stage>();
        var order = 1;
        foreach (var r in stageRows)
        {
            var s = r.Id is { } id ? p.Stages.FirstOrDefault(x => x.Id == id) : null;
            if (s == null) { s = new Stage { Name = "" }; p.Stages.Add(s); }
            s.Name = (r.Name ?? "").Trim();
            s.SortOrder = order++;
            s.Parallel = r.Parallel && ordered.Count > 0;
            var hasWorks = workRows.Any(w => w.StageKey == r.Key);
            s.AutoTarget = r.TargetDate == null && hasWorks;
            s.TargetDate = r.TargetDate;
            stages[r.Key] = s;
            ordered.Add(s);

            var list = IssuesOf(r.Key);
            if (s.Name.Length == 0) list.Add(new("단계", "단계명 입력"));
            else if (s.Name.Length > Limits.StageName) list.Add(new("단계", $"단계명은 {Limits.StageName}자 이내로 입력"));
            var old = s.Id != 0 && oldStages.TryGetValue(s.Id, out var o) ? o.TargetDate : null;
            if (r.TargetDate != null && (s.Id == 0 || old != r.TargetDate)) Catch(list, "목표 종료", () => Rules.ValidateDate(r.TargetDate, p.StartDate, "목표일", "targetDate"));
            if (s.Id != 0 && old != null && !s.AutoTarget && old != r.TargetDate) needsReason = true;
        }
        // 미리보기 복사본의 작업(Id → 복사본) — 표의 작업 줄을 복사본에 다시 담는다
        var copies = p.Stages.SelectMany(s => s.Works).ToDictionary(w => w.Id);
        foreach (var gone in p.Stages.Where(s => !ordered.Contains(s)).ToList()) p.Stages.Remove(gone);
        foreach (var s in ordered) s.Works.Clear();

        // 작업: 단계에 다시 담는다. 새 작업에는 미리보기 안에서만 쓰는 음수 Id 를 준다(선행 연결을 잇기 위해)
        var works = new Dictionary<string, WorkItem>();
        var temp = -1;
        var existing = oldWorks.Keys.ToHashSet();
        foreach (var r in workRows)
        {
            if (!stages.TryGetValue(r.StageKey, out var stage)) continue;
            var w = r.Id is { } id && copies.TryGetValue(id, out var found) ? found : new WorkItem { Id = temp--, Title = "" };
            w.Title = (r.Title ?? "").Trim();
            w.PlanStart = r.PlanStart ?? r.PlanEnd ?? p.StartDate;
            w.PlanEnd = r.PlanEnd ?? w.PlanStart;
            w.StageId = stage.Id;
            stage.Works.Add(w);
            works[r.Key] = w;
        }
        var ids = works.Values.Select(w => w.Id).ToHashSet();
        p.Links.RemoveAll(l => !ids.Contains(l.PredecessorId) || !ids.Contains(l.SuccessorId));
        foreach (var r in workRows.Where(r => works.ContainsKey(r.Key)))
        {
            var w = works[r.Key];
            p.Links.RemoveAll(l => l.SuccessorId == w.Id);
            foreach (var l in LinksOf(r))
            {
                if (!works.TryGetValue(l.Key, out var pred) || pred == w) continue;
                Catch(IssuesOf(r.Key), WorkColumns.Predecessor, () =>
                {
                    Rules.ValidateLag(l.LagDays);
                    p.Links.Add(new WorkLink { PredecessorId = pred.Id, SuccessorId = w.Id, Type = Rules.ParseLinkType(l.Type), LagDays = l.LagDays });
                });
            }
        }

        var byId = works.Values.ToDictionary(w => w.Id);
        // 날짜를 비운 작업 줄: 선행이 끝난 다음 근무일(선행이 없으면 단계 시작일)부터 기본 기간으로 잡는다. 표 순서대로 하므로
        // 이어 붙인 새 작업들은 앞 줄의 제안 일정 뒤로 차례로 놓인다
        var suggested = new Dictionary<string, (DateOnly Start, DateOnly End)>();
        foreach (var r in workRows.Where(r => r.PlanStart == null && r.PlanEnd == null && works.ContainsKey(r.Key)))
        {
            var w = works[r.Key];
            var stage = stages[r.StageKey];
            var preds = p.Links.Where(l => l.SuccessorId == w.Id).Select(l => (l, byId[l.PredecessorId]));
            var (start, end) = SuggestDates(p, stage, preds, DefaultWorkDays, cal);
            w.PlanStart = start;
            w.PlanEnd = end;
            suggested[r.Key] = (start, end);
        }

        // 선행을 고른 줄: 겹치면 뒤로 옮긴다. 밀기와 같은 계산이라 이어진 줄(가 → 나 → 다)도 앞 줄이 옮겨진 일정에 맞춘다.
        // 이미 시작했거나 완료된 단계의 작업은 옮기지 않는다
        var fitRows = workRows.Where(r => r.Fit && r.PlanStart != null && r.PlanEnd != null && r.PlanStart <= r.PlanEnd && works.ContainsKey(r.Key)).ToList();
        var fitted = new HashSet<string>();
        if (fitRows.Count > 0)
        {
            var moves = Rules.Reschedule(p, cal, fitRows.Select(r => works[r.Key]).ToList()).ToDictionary(m => m.Work);
            foreach (var r in fitRows)
            {
                if (!moves.TryGetValue(works[r.Key], out var m)) continue;
                (m.Work.PlanStart, m.Work.PlanEnd) = (m.NewStart, m.NewEnd);
                fitted.Add(r.Key);
            }
        }

        // 작업 줄 검사
        foreach (var r in workRows)
        {
            if (!works.TryGetValue(r.Key, out var w)) { IssuesOf(r.Key).Add(new("단계", "단계를 다시 선택")); continue; }
            var list = IssuesOf(r.Key);
            var stage = stages[r.StageKey];
            if (w.Title.Length == 0) list.Add(new(WorkColumns.Title, "작업명 입력"));
            else if (w.Title.Length > Limits.WorkTitle) list.Add(new(WorkColumns.Title, $"작업명은 {Limits.WorkTitle}자 이내로 입력"));
            var owner = (r.Owner ?? "").Trim();
            if (owner.Length > Limits.UserName) list.Add(new(WorkColumns.Owner, $"담당자 이름은 {Limits.UserName}자 이내로 입력"));
            else if (owner.Length > 0 && users.TryGetValue(owner, out var active) && !active) list.Add(new(WorkColumns.Owner, $"'{owner}' 은(는) 사용이 중지된 사용자"));
            if (!suggested.ContainsKey(r.Key))
            {
                if (r.PlanStart == null || r.PlanEnd == null) { list.Add(new(WorkColumns.Start, "목표 시작일과 종료일 입력")); continue; }
                if (r.PlanStart > r.PlanEnd) { list.Add(new(WorkColumns.End, "목표 시작일이 종료일보다 늦음")); continue; }
            }

            var isNew = !existing.Contains(w.Id);
            var old = isNew ? default : oldWorks[w.Id];
            var startChanged = isNew || old.PlanStart != w.PlanStart || old.StageId != stage.Id;
            if (!isNew && (old.PlanStart != w.PlanStart || old.PlanEnd != w.PlanEnd)) needsReason = true;
            if (!r.Changed && !isNew) continue;
            if (startChanged) Catch(list, WorkColumns.Start, () => Rules.ValidateWorkStart(p, stage, w.PlanStart));
            if (isNew || old.PlanStart != w.PlanStart) Catch(list, WorkColumns.Start, () => Rules.ValidateDate(w.PlanStart, p.StartDate, "목표 시작일", "planStart"));
            if (isNew || old.PlanEnd != w.PlanEnd) Catch(list, WorkColumns.End, () => Rules.ValidateDate(w.PlanEnd, p.StartDate, "목표 종료일", "planEnd"));

            // 선행: 순환과 선행 일정(밀기 대상인 작업만 — 저장과 같은 기준)
            var days = Math.Max(1, cal.WorkingDays(w.PlanStart, w.PlanEnd));
            var edges = p.Links.Where(l => l.SuccessorId != w.Id).Select(l => (l.PredecessorId, l.SuccessorId)).ToList();
            foreach (var link in p.Links.Where(l => l.SuccessorId == w.Id).ToList())
            {
                if (!byId.TryGetValue(link.PredecessorId, out var pred)) continue;
                if (Rules.Reaches(edges, w.Id, pred.Id)) { list.Add(new(WorkColumns.Predecessor, $"'{pred.Title}' 을(를) 선행으로 두면 의존 관계가 순환함")); continue; }
                edges.Add((pred.Id, w.Id));
                if (!Rules.IsMovable(w.ActualStart, stage)) continue;
                var earliest = Rules.EarliestStart(link, pred.PlanStart, pred.PlanEnd, days, cal);
                if (Rules.StartsBefore(w.PlanStart, earliest, cal))
                    list.Add(new(WorkColumns.Start, PredecessorError(link, pred, earliest, cal).Message));
            }
        }

        // 함께 밀리는 후행(표에서 고치지 않은 작업)
        var changedWorks = workRows.Where(r => r.Changed && works.ContainsKey(r.Key)).Select(r => works[r.Key]).ToList();
        var pushed = new List<string>();
        try
        {
            var untouched = workRows.Where(r => !r.Changed && works.ContainsKey(r.Key)).Select(r => works[r.Key]).ToHashSet();
            pushed = Rules.Reschedule(p, cal, changedWorks).Where(m => untouched.Contains(m.Work)).Select(m => m.Work.Title).Distinct().ToList();
        }
        catch (RuleException) { /* 순환 등은 줄 문제로 이미 알린다 */ }

        // 단계 계산: 작업 기준 목표일·간격·단계 시작 기준일
        foreach (var s in ordered) if (Rules.AutoTargetOf(s) is { } auto) s.TargetDate = auto;
        var targets = ordered.Select(s => s.TargetDate).ToList();
        var flags = Rules.ParallelFlags(ordered);
        var gaps = Rules.TargetGaps(p.StartDate, targets, cal, flags);
        var starts = Rules.StageStarts(p.StartDate, targets, cal, flags);

        var rows = new List<TableRowCalc>();
        for (var i = 0; i < stageRows.Count; i++)
        {
            var s = ordered[i];
            rows.Add(new TableRowCalc(stageRows[i].Key, null, s.TargetDate, s.AutoTarget, gaps[i], starts[i], IssuesOf(stageRows[i].Key)));
        }
        foreach (var r in workRows)
        {
            int? days = works.TryGetValue(r.Key, out var w) && w.PlanStart <= w.PlanEnd && (suggested.ContainsKey(r.Key) || (r.PlanStart != null && r.PlanEnd != null))
                ? cal.WorkingDays(w.PlanStart, w.PlanEnd) : null;
            var sug = suggested.TryGetValue(r.Key, out var x) ? x : r.Fit && w != null ? (w.PlanStart, w.PlanEnd) : ((DateOnly, DateOnly)?)null;
            var target = stages.TryGetValue(r.StageKey, out var home) && !home.AutoTarget ? home.TargetDate : null;
            var over = fitted.Contains(r.Key) && target is { } t ? Math.Max(0, w!.PlanEnd.DayNumber - t.DayNumber) : 0;
            rows.Add(new TableRowCalc(r.Key, days, null, false, null, null, IssuesOf(r.Key), sug?.Item1, sug?.Item2, fitted.Contains(r.Key), over));
        }
        var newOwners = workRows.Select(r => (r.Owner ?? "").Trim()).Where(n => n.Length > 0 && n.Length <= Limits.UserName && !users.ContainsKey(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();
        return new TablePreview(rows, rows.Count(r => r.Issues.Count > 0), needsReason && baselineAt != null, pushed, newOwners);

        static void Catch(List<RowIssue> list, string column, Action check)
        {
            try { check(); } catch (RuleException e) { list.Add(new(column, e.Message)); }
        }
    }

    // ── 새 작업 일정 제안 ────────────────────────────────────────────────

    // 새 작업의 기본 기간(근무일) — 표에서 이름만 적은 줄, 새 작업 팝업의 처음 값
    public const int DefaultWorkDays = 5;

    // 단계 시작일(작업 시작 하한)부터 days 근무일. 선행이 있으면 선행들이 허용하는 날(끝나면 시작이면 종료 다음 근무일)부터
    private static (DateOnly Start, DateOnly End) SuggestDates(Project p, Stage stage, IEnumerable<(WorkLink Link, WorkItem Pred)> preds, int days, WorkCalendar cal)
    {
        var (start, end) = Rules.Place(cal.NextWorkingDay(Rules.StageStart(p, stage)), Math.Clamp(days, 1, 999), cal);
        return Rules.FitAfter(preds, start, end, cal) ?? (start, end);
    }

    private static List<TableLink> LinksOf(TableWorkRow r) => (r.Links ?? new()).DistinctBy(l => l.Key).ToList();

    // 새 작업 팝업의 처음 일정: 고른 선행·기간으로 서버가 정한다(화면은 근무일을 계산하지 않는다)
    public async Task<(DateOnly Start, DateOnly End)> SuggestWorkAsync(int stageId, List<LinkInput>? links, int? days)
    {
        var p = await PlanGraphAsync(await ProjectOfStageAsync(stageId));
        var stage = p.Stages.First(s => s.Id == stageId);
        var all = Rules.AllWorks(p).ToDictionary(w => w.Id);
        var preds = WantedLinks(p, null, links ?? new(), null).Where(x => all.ContainsKey(x.PredecessorId))
            .Select(x => (new WorkLink { Type = x.Type, LagDays = x.LagDays }, all[x.PredecessorId]));
        return SuggestDates(p, stage, preds, days ?? DefaultWorkDays, await CalendarAsync());
    }

    // ── 저장 ─────────────────────────────────────────────────────────────

    public async Task<int> SaveTableAsync(TableInput input)
    {
        // SQL Server 는 연결 재시도 정책을 쓰므로 직접 연 트랜잭션은 실행 전략 안에서 연다. 다시 시도할 때는 읽은 엔티티를 버리고 처음부터 한다
        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync();
            try
            {
                await ApplyTableAsync(input);
                await tx.CommitAsync();
            }
            catch
            {
                // 앞 줄에서 저장한 내용은 트랜잭션과 함께 되돌린다. 추적 중인 엔티티도 버려 같은 요청에서 옛 값을 쓰지 않게 한다
                await tx.RollbackAsync();
                _db.ChangeTracker.Clear();
                throw;
            }
            return input.ProjectId;
        });
    }

    private async Task ApplyTableAsync(TableInput input)
    {
        var stageRows = input.Stages ?? new();
        var workRows = input.Works ?? new();
        var deletedStages = input.DeletedStages ?? new();
        var deletedWorks = input.DeletedWorks ?? new();
        if (stageRows.Count == 0) throw new RuleException("단계를 하나 이상 넣기");
        if (stageRows.Count > MaxPasteStages) throw new RuleException($"단계는 {MaxPasteStages}개까지");
        var reason = Text(input.Reason, Limits.Reason, "사유", "reason");

        // 1. 화면이 본 표가 지금과 같은지: 단계·작업 목록이 같고, 고친 줄·지울 줄의 버전이 같아야 한다.
        //    그 사이 다른 사람이 더하거나 고친 것을 모르고 덮어쓰지 않게 409 로 알린다(화면은 최신으로 다시 연다)
        var p = await RequireAsync(input.ProjectId);
        var dbStages = p.Stages.ToDictionary(s => s.Id);
        var dbWorks = p.Stages.SelectMany(s => s.Works).ToDictionary(w => w.Id);
        var seenStages = stageRows.Where(r => r.Id != null).Select(r => r.Id!.Value).Concat(deletedStages.Select(d => d.Id)).ToList();
        var stagesGone = deletedStages.Select(d => d.Id).ToHashSet();
        var seenWorks = workRows.Where(r => r.Id != null).Select(r => r.Id!.Value).Concat(deletedWorks.Select(d => d.Id)).ToHashSet();
        if (seenStages.Count != dbStages.Count || seenStages.Distinct().Count() != seenStages.Count || seenStages.Any(id => !dbStages.ContainsKey(id)))
            throw new ConflictException(p.Id);
        // 지울 단계의 작업은 표에 없어도 된다(단계와 함께 지운다)
        if (seenWorks.Any(id => !dbWorks.ContainsKey(id))
            || dbWorks.Values.Any(w => !seenWorks.Contains(w.Id) && !stagesGone.Contains(w.StageId)))
            throw new ConflictException(p.Id);
        foreach (var r in stageRows.Where(r => r.Id != null && r.Changed)) CheckVersion(r.Version, dbStages[r.Id!.Value].Version, p.Id);
        foreach (var r in workRows.Where(r => r.Id != null && r.Changed)) CheckVersion(r.Version, dbWorks[r.Id!.Value].Version, p.Id);
        foreach (var d in deletedStages) CheckVersion(d.Version, dbStages[d.Id].Version, p.Id);
        foreach (var d in deletedWorks) CheckVersion(d.Version, dbWorks[d.Id].Version, p.Id);
        var keyOfStage = stageRows.ToDictionary(r => r.Key);

        // 2. 지울 작업
        foreach (var d in deletedWorks) await DeleteWorkAsync(d.Id, null);

        // 3. 단계: 새 단계를 만들고 고친 단계를 저장한다(목표일·이름·동시). 표가 비운 목표일은 작업 일정에 맞춘다(작업이 있을 때)
        var stageIds = new Dictionary<string, int>();
        foreach (var r in stageRows)
        {
            var hasWorks = workRows.Any(w => w.StageKey == r.Key);
            var auto = r.TargetDate == null && hasWorks;
            if (r.Id == null)
            {
                var created = await SaveStageCoreAsync(new StageInput(p.Id, null, r.Name, auto ? null : r.TargetDate, null, null, false,
                    Parallel: r.Parallel, AutoTarget: auto));
                stageIds[r.Key] = created.Id;
                continue;
            }
            stageIds[r.Key] = r.Id.Value;
            if (!r.Changed) continue;
            var s = dbStages[r.Id.Value];
            await SaveStageCoreAsync(new StageInput(p.Id, s.Id, r.Name, auto ? s.TargetDate : r.TargetDate, s.CompletedDate, reason, false,
                s.Version, ReasonCode: input.ReasonCode, Parallel: r.Parallel, AutoTarget: auto));
        }

        // 4. 단계 순서: 표 순서대로(지울 단계는 뒤로 — 곧 지운다). 작업 시작 하한(단계 시작일)이 순서로 정해지므로 작업보다 먼저 한다
        p = await RequireAsync(input.ProjectId);
        var current = Rules.Ordered(p).ToList();
        var wanted = stageRows.Select(r => p.Stages.First(s => s.Id == stageIds[r.Key]))
            .Concat(current.Where(s => stagesGone.Contains(s.Id))).ToList();
        if (wanted.Count == current.Count)
        {
            ApplyStageOrder(p, current, wanted, null, "단계 순서 변경");
            await _db.SaveChangesAsync();
        }

        // 5. 작업: 새 작업과 고친 작업을 표 순서대로 저장하되 이번에 함께 저장할 선행 줄을 먼저 한다 —
        //    선행의 바뀐 일정·연결이 들어간 뒤라야 그 일정에 맞춘 후행이 거절되지 않는다(앞뒤를 바꿔 이은 줄 포함)
        var workIds = workRows.Where(r => r.Id != null).ToDictionary(r => r.Key, r => r.Id!.Value);
        var pending = workRows.Where(r => r.Id == null || r.Changed).ToList();
        while (pending.Count > 0)
        {
            var waiting = pending.Select(r => r.Key).ToHashSet();
            var next = pending.FirstOrDefault(r => LinksOf(r).All(l => l.Key == r.Key || !waiting.Contains(l.Key)));
            if (next == null) throw new RuleException("선행이 순환함. 선행 다시 선택", "predecessors");
            pending.Remove(next);
            if (!keyOfStage.ContainsKey(next.StageKey) || !stageIds.TryGetValue(next.StageKey, out var stageId))
                throw new RuleException($"'{next.Title}' 의 단계를 다시 선택");

            var now = next.Id is { } id ? (await RequireAsync(input.ProjectId)).Stages.SelectMany(s => s.Works).First(w => w.Id == id) : null;
            // 표에 없는 칸(부담당·실적·진행률·메모)은 지금 값 그대로 보낸다
            var coOwner = now?.CoOwnerId is { } co ? await _db.Users.Where(u => u.Id == co).Select(u => u.Name).FirstOrDefaultAsync() : null;
            var links = LinksOf(next).Where(l => l.Key != next.Key && workIds.ContainsKey(l.Key))
                .Select(l => new LinkInput(workIds[l.Key], l.LagDays, l.Type)).ToList();
            var (_, saved) = await SaveWorkCoreAsync(new WorkInput(
                next.Id, stageId, next.Title, next.Owner, coOwner,
                next.PlanStart, next.PlanEnd, now?.ActualStart, now?.ActualEnd, now?.Progress ?? 0, now?.Note,
                now == null ? null : reason, now?.Version, null, null, links, input.ReasonCode));
            workIds[next.Key] = saved.Id;
        }

        // 6. 지울 단계(남은 작업과 함께)
        foreach (var d in deletedStages) await DeleteStageAsync(d.Id, null);
    }
}
