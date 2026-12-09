namespace GanttScheduler.Domain;

// 화면(JSON)으로 내보내는 읽기 전용 모델
public record WorkView
{
    public int Id { get; init; }
    public int StageId { get; init; }
    public int Version { get; init; }
    public string Title { get; init; } = "";
    public string? Owner { get; init; }
    public string? CoOwner { get; init; }
    public int Progress { get; init; }
    public DateOnly PlanStart { get; init; }
    public DateOnly PlanEnd { get; init; }
    public int PlanWorkDays { get; init; }              // 목표 기간의 근무일 수
    public DateOnly? ActualStart { get; init; }
    public DateOnly? ActualEnd { get; init; }
    public DateOnly? BaselineStart { get; init; }
    public DateOnly? BaselineEnd { get; init; }
    public string Status { get; init; } = "";
    public bool Late { get; init; }
    public bool DoneLate { get; init; }
    public string? Note { get; init; }
    public List<int> Predecessors { get; init; } = new();
    public int? Float { get; init; }                    // 여유 근무일 (제약이 없으면 null)
    public bool Critical { get; init; }                 // 미완료이고 여유가 없음
    public bool DepViolation { get; init; }             // 선행 작업보다 먼저 시작하게 잡혀 있음
    public DateOnly? ClosedOn { get; init; }            // 실적 종료 없이 단계 완료로 함께 끝난 것으로 보는 날 (단계 완료일)
    // 화면·Excel·PDF 가 같은 값을 쓰도록 서버가 채운다 (Rules)
    public int? SlipDays { get; init; }                 // 목표 종료의 계획 일정 대비 (밀리면 양수)
    public int LateDays { get; init; }                  // 지연 일수 (지연이 아니면 0)
    public ChipView Chip { get; init; } = ChipView.None; // 상태 칩 (Views.WorkChip)
    // 오늘 기준 예측 일정(Rules.ForwardPass) — 작업을 읽는 화면(상세)에서만 채운다
    public DateOnly? ExpectedStart { get; init; }
    public DateOnly? ExpectedEnd { get; init; }
    public int ExpectedSlip { get; init; }              // 예상 종료가 목표 종료보다 늦은 근무일 (늦지 않으면 0)
    public bool StartLate { get; init; }                // 목표 시작일이 지났는데 아직 시작하지 않음
    public int BeyondStage { get; init; }               // 목표 종료가 단계 목표일을 넘는 일수 (Rules.BeyondStageDays, 넘지 않으면 0)
}

public record CheckView(int Id, string Text, bool Done, string? DoneBy, DateTime? DoneAt);

public record StageView
{
    public int Id { get; init; }
    public int Version { get; init; }
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    public int Sort { get; init; }
    public DateOnly? TargetDate { get; init; }
    public DateOnly? CompletedDate { get; init; }
    public DateOnly? BaselineDate { get; init; }
    public int? SlipDays { get; init; }                 // 계획 일정 대비 (밀리면 양수)
    public string Status { get; init; } = "";
    public int Progress { get; init; }
    public int LateDays { get; init; }
    public DateOnly? PlanFrom { get; init; }
    public DateOnly WorkMin { get; init; }          // 작업 목표 시작의 하한 = 단계 시작일(Rules.StageStart)
    public DateOnly? ActualFrom { get; init; }
    public DateOnly? ActualTo { get; init; }
    public DateOnly? Forecast { get; init; }
    public int ForecastOver { get; init; }
    public int BeyondWorks { get; init; }               // 목표 종료가 단계 목표일을 넘는 작업 수 (간트 경고)
    public DateOnly? InboundHint { get; init; }
    public List<CheckView> Checks { get; init; } = new();
    public int CheckDone { get; init; }
    public int CheckTotal { get; init; }
    public List<WorkView> Works { get; init; } = new();
    public int OpenWorks { get; init; }                 // 실적 종료가 없는 작업 수 (완료하면서 함께 닫을 수 있는 작업)
    public int LaterWorks { get; init; }                // 연쇄 이동 때 함께 옮길 수 있는 이후 단계의 미착수 작업 수
    public bool DoneLate { get; init; }                 // 목표일보다 늦게 완료 (Rules.IsDoneLate)
    public ChipView Chip { get; init; } = ChipView.None; // 상태 칩 (Views.StageChip)
    public ChipView? DueChip { get; init; }             // 목표일 임박 칩 (미완료·미지연이고 Rules.SoonDays 안일 때만)
    public int? GapWorkDays { get; init; }              // 앞 단계 목표일(첫 단계는 착수일)부터의 근무일 간격 (Rules.TargetGaps — 단계 일정 표)
    public List<CrossLinkView> CrossLinks { get; init; } = new(); // 다른 과제 단계와의 연결 (상세에서만 채운다)
    public bool Parallel { get; init; }                 // 앞 단계와 동시 진행 (규칙 23)
    public bool AutoTarget { get; init; }               // 목표일을 작업 일정에 맞춤 (서버가 저장할 때마다 맞춘다)
    public DateOnly? WorksFrom { get; init; }           // 작업들의 가장 이른 목표 시작 (작업이 있을 때)
    public DateOnly? WorksActualFrom { get; init; }     // 작업들의 가장 이른 실적 시작 (시작한 작업이 있을 때) — 단계 실행 막대가 작업보다 늦게 시작하지 않게
    public DateOnly? WorksTo { get; init; }             // 작업들의 가장 늦은 목표 종료 (작업이 있을 때)
}

// 과제 간 단계 연결 하나를 이 단계에서 본 것. Role: 'pred' = 상대 단계가 이 단계의 선행, 'succ' = 상대 단계가 이 단계의 후행.
// Earliest: 후행 단계 목표일이 지켜야 할 가장 이른 날(Rules.StageLinkEarliest), Violated: 후행 목표일이 그보다 이름
public record CrossLinkView(int Id, string Role, int ProjectId, string ProjectTitle, int StageId, string StageName,
    DateOnly? StageDate, bool StageDone, int Lag, DateOnly? Earliest, bool Violated);

public record ActivityView(
    int Id, string Type, string Text, string? Reason, string User, DateTime At, int? StageId, int? WorkId)
{
    // 아래는 상세 활동 탭(ProjectService 가 지금 사용자 기준으로 채운다)
    public string Kind { get; init; } = "";             // 종류 칩 (Reporting.KindOf — 변경 이력 화면과 같은 분류)
    public int UserId { get; init; }
    public bool Mine { get; init; }                     // 내가 남긴 활동
    public bool New { get; init; }                      // 마지막으로 본 뒤 다른 사람이 남김 (Rules.IsNewActivity)
    public DateTime? EditedAt { get; init; }            // 댓글을 고친 시각 ('(수정됨)')
    public bool Deleted { get; init; }                  // 지운 댓글 (본문은 자리 표시)
    public bool CanEdit { get; init; }                  // 지금 사용자가 고치거나 지울 수 있음 (Rules.CanEditComment)
    public int? Ref { get; init; }                      // 댓글 수정·삭제 기록이 가리키는 댓글의 활동 Id
    public List<MentionView>? Mentions { get; init; }   // 댓글에서 알릴 사람으로 고른 사용자
}

public record MentionView(int Id, string Name);

public record ItemView(int TypeId, string Name, int Quantity, string? Note);

// Type: 'fs'·'ss'·'ff' (WorkLink.Type) — 간트 연결선의 시작·끝 쪽과 작업 시트의 유형 선택에 쓴다
public record LinkView(int Id, int From, int To, int Lag, string Type = "fs");

// CanDelete: 지금 사용자가 지울 수 있는지 (ProjectService.ViewAsync 가 Rules.CanDeleteAttachment 로 채운다)
public record AttachmentView(
    int Id, string FileName, string ContentType, long Size, string UploadedBy, DateTime UploadedAt, int? StageId, bool Previewable,
    bool CanDelete = false);

// 상태 칩 하나: 색 구분(cls: ''·accent·ok·warn·alarm), 아이콘(스프라이트 이름), 글자.
// Razor 는 _StatusChip 부분 뷰, JS 는 App.chip 이 같은 마크업으로 그린다 — 어떤 칩을 보일지는 서버(Views)가 정한다
public record ChipView(string Cls, string? Icon, string Text)
{
    public static readonly ChipView None = new("", null, "");
}

public record ProjectView
{
    public int Id { get; init; }
    public int Version { get; init; }
    public string Title { get; init; } = "";
    public string State { get; init; } = "";
    public int CategoryId { get; init; }
    public string Category { get; init; } = "";
    public string CategoryKind { get; init; } = "";
    public int CorporationId { get; init; }
    public string Corporation { get; init; } = "";
    public int LocationId { get; init; }
    public string LocationPath { get; init; } = "";
    public int OwnerId { get; init; }
    public string Owner { get; init; } = "";
    public string? OwnerOrg { get; init; }
    public DateOnly StartDate { get; init; }
    public DateOnly? EndTarget { get; init; }
    public int Progress { get; init; }
    public int DelayDays { get; init; }
    public string? DelayedStage { get; init; }
    public string? CurrentStage { get; init; }
    public DateOnly? CurrentTarget { get; init; }
    public int WorkCount { get; init; }
    public int OceanLeadDays { get; init; }
    public DateTime? BaselineAt { get; init; }
    public DateOnly? BaselineEnd { get; init; }
    public int? SlipDays { get; init; }                 // 목표 종료가 계획 일정보다 밀린 일수
    public int CriticalCount { get; init; }
    public List<StageView> Stages { get; init; } = new();
    public List<LinkView> Links { get; init; } = new();

    // 아래는 상세 화면에서만 채운다
    public string? Vendor { get; init; }
    public string? Description { get; init; }
    public List<ItemView>? Equipments { get; init; }
    public List<ItemView>? Containers { get; init; }
    public List<ActivityView>? Activities { get; init; }
    public List<AttachmentView>? Attachments { get; init; }
    public int TargetChanges { get; init; }             // 단계 목표일 변경 횟수 (결정 단위 — 연쇄 이동 묶음은 1회, Rules.DecisionCount)
    public int ActivityTotal { get; init; }             // 활동 전체 건수 (Activities 는 최근 일부만 — ProjectService.ViewAsync)
    public string? CreatedBy { get; init; }
    public DateTime? CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public int? GroupId { get; init; }                  // 묶인 프로젝트(과제 묶음)
    public string? GroupName { get; init; }             // 그 이름 (상세에서만 — ProjectService.ViewAsync 가 채운다)

    public ChipView Chip { get; init; } = ChipView.None; // 상태 칩 (지연이면 '지연 D+n')
    public string StateLabel { get; init; } = "";       // 표 글자 (지연이면 '지연', 아니면 진행·보류·중단·완료)
    public bool CanDelete { get; init; }                // 지금 사용자가 과제를 지울 수 있는지 (상세 화면에서만 채운다)
    public bool CanRebaseline { get; init; }            // 지금 사용자가 계획 일정을 다시 확정할 수 있는지 (담당자·관리자, 상세 화면에서만)
    public int ReplanCount { get; init; }               // 예측과 목표가 다른 미착수 작업 수 (Rules.ReplanMoves — 상세의 '재계획')
    // 위반한 과제 간 단계 연결 수. 연결을 읽은 경로(상세 — ProjectService.ViewAsync)에서만 센다. 대시보드·목록은 연결을 읽지 않으므로
    // null(모름)이다 — 0(위반 없음)과 구별해, 그 경로의 위험 판정에 쓰려면 연결을 읽어 Views.Project 에 넘겨야 함을 드러낸다
    public int? LinkViolations { get; init; }
    // 계획 일정 차수 이력(최신 순)과 지금 '계획 일정 대비'를 센 차수. CompareNo 가 null 이면 최신 차수 기준 (상세에서만 채운다)
    public List<BaselineView>? Baselines { get; init; }
    public int? CompareNo { get; init; }
    // 조기 경보(Rules.RiskReasons) — 진행 과제만. Risks: 위험 이유(화면에 그대로 쓰는 문구), RiskDays: 예상 지연 일수(단계 예상 종료의 목표 초과 최댓값),
    // AtRisk: 아직 지연은 아니지만 이유가 있음(목록 '위험' 탭·대시보드 '지연 위험' 카드), Stale: 마지막 변경이 Rules.StaleDays 일 넘게 지남
    public List<Rules.RiskReason> Risks { get; init; } = new();
    public int RiskDays { get; init; }
    public bool AtRisk { get; init; }
    public bool Stale { get; init; }
}

// 계획 일정 한 차수 (상세의 계획 일정 이력·비교 기준 고르기)
public record BaselineView(int No, DateTime At, string User, string? Reason);

// 대시보드 간트 한 행: 대시보드·간트(gantt.js)가 실제로 쓰는 값만 싣는다. 진행 과제가 수백 건이면 ProjectView 전체(빈 목록·null 포함)는
// 페이지가 수 MB 가 된다. 값은 Views.Project 가 계산한 것을 그대로 옮긴다(계산 규칙은 한 곳)
public record TimelineStageView(
    string Name, string Status, DateOnly? PlanFrom, DateOnly? TargetDate, DateOnly? ActualFrom, DateOnly? ActualTo,
    DateOnly? CompletedDate, int LateDays, bool DoneLate, DateOnly? WorksFrom = null, DateOnly? WorksActualFrom = null);

// RiskDays·AtRisk·Stale·Risk(첫 위험 이유): 조기 경보 — 간트 이름 칸에 '예상 +n일'·정체 표시
public record TimelineView(int Id, string Title, string Corporation, string? CurrentStage, int DelayDays, int Progress, List<TimelineStageView> Stages,
    int RiskDays = 0, bool AtRisk = false, bool Stale = false, string? Risk = null)
{
    public static TimelineView From(ProjectView p) => new(p.Id, p.Title, p.Corporation, p.CurrentStage, p.DelayDays, p.Progress,
        p.Stages.Select(s => new TimelineStageView(s.Name, s.Status, s.PlanFrom, s.TargetDate, s.ActualFrom, s.ActualTo,
            s.CompletedDate, s.LateDays, s.DoneLate, s.WorksFrom, s.WorksActualFrom)).ToList(),
        p.RiskDays, p.AtRisk, p.Stale, p.Risks.FirstOrDefault()?.Text);
}

// 위치 트리 조회용 색인
public class LocationIndex
{
    private readonly Dictionary<int, Location> _byId;
    public LocationIndex(IEnumerable<Location> all) => _byId = all.ToDictionary(l => l.Id);

    public Location? Get(int id) => _byId.TryGetValue(id, out var l) ? l : null;

    public IEnumerable<Location> All => _byId.Values;

    // 루트(법인)부터 해당 노드까지
    public List<Location> Chain(int id)
    {
        var chain = new List<Location>();
        var guard = 0;
        var cur = Get(id);
        while (cur != null && guard++ < 10)
        {
            chain.Insert(0, cur);
            cur = cur.ParentId == null ? null : Get(cur.ParentId.Value);
        }
        return chain;
    }

    // 법인을 뺀 하위 경로 표시 ("TV · 3라인 · 2F")
    public string PathBelowCorporation(int id) =>
        string.Join(" · ", Chain(id).Where(l => l.Level > 1).Select(l => l.Name));

    public Location? CorporationOf(int id) => Chain(id).FirstOrDefault();
}

public static class Views
{
    // 브라우저에서 바로 보여 줄 수 있는 첨부 형식
    public static readonly HashSet<string> PreviewTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "application/pdf",
    };

    public static string Key(StageStatus s) => s.ToString().ToLowerInvariant();
    public static string Key(WorkStatus s) => s.ToString().ToLowerInvariant();
    public static string Key(ProjectState s) => s.ToString().ToLowerInvariant();
    public static string Key(StageKind s) => s.ToString().ToLowerInvariant();
    public static string Key(CategoryKind s) => s.ToString().ToLowerInvariant();
    public static string Key(ActivityType s) => char.ToLowerInvariant(s.ToString()[0]) + s.ToString()[1..];
    public static string Key(LinkType s) => s.ToString().ToLowerInvariant();

    public static string Label(ProjectState s) => s switch
    {
        ProjectState.Active => "진행",
        ProjectState.Hold => "보류",
        ProjectState.Dropped => "중단",
        ProjectState.Done => "완료",
        _ => s.ToString(),
    };

    // "그룹 · 파트" 표시
    public static string? OrgName(OrgUnit? unit)
    {
        if (unit == null) return null;
        return unit.Parent == null ? unit.Name : $"{unit.Parent.Name} · {unit.Name}";
    }

    public static WorkView Work(WorkItem w, DateOnly today, WorkCalendar cal,
        IReadOnlyDictionary<int, int>? floats = null, List<int>? predecessors = null, bool violation = false, Stage? stage = null,
        Rules.Expected? expected = null)
    {
        int? slack = floats != null && floats.TryGetValue(w.Id, out var f) ? f : null;
        // 완료된 단계의 작업은 지연·임계로 보지 않는다 (Rules.IsOpen)
        var open = stage == null ? w.ActualEnd == null : Rules.IsOpen(w, stage);
        var late = open && Rules.IsLate(w, today);
        var closed = stage != null && Rules.IsClosedByStage(w, stage);
        var startLate = open && expected != null && expected.StartLate && w.ActualStart == null;
        return new WorkView
        {
            Id = w.Id, StageId = w.StageId, Version = w.Version, Title = w.Title,
            Owner = w.Owner?.Name, CoOwner = w.CoOwner?.Name, Progress = w.Progress,
            PlanStart = w.PlanStart, PlanEnd = w.PlanEnd, PlanWorkDays = cal.WorkingDays(w.PlanStart, w.PlanEnd),
            ActualStart = w.ActualStart, ActualEnd = w.ActualEnd,
            BaselineStart = w.BaselineStart, BaselineEnd = w.BaselineEnd,
            Status = Key(Rules.StatusOf(w)), Late = late, DoneLate = Rules.IsDoneLate(w), Note = w.Note,
            Predecessors = predecessors ?? new List<int>(),
            Float = slack,
            Critical = open && slack != null && slack.Value <= 0,
            DepViolation = violation,
            ClosedOn = closed ? stage!.CompletedDate : null,
            SlipDays = Rules.SlipDays(w),
            LateDays = Rules.LateDays(w, stage, today),
            Chip = WorkChip(late, Rules.StatusOf(w), Rules.IsDoneLate(w), closed, startLate),
            ExpectedStart = expected?.Start,
            ExpectedEnd = expected?.End,
            ExpectedSlip = open && expected != null ? Math.Max(0, cal.Distance(w.PlanEnd, expected.End)) : 0,
            StartLate = startLate,
            BeyondStage = stage == null ? 0 : Rules.BeyondStageDays(w, stage),
        };
    }

    // expected: 이미 계산한 예상 일정(Rules.ForwardPass)이 있으면 다시 계산하지 않는다 (Project 가 재계획 수와 함께 쓴다)
    public static List<StageView> Stages(Project p, DateOnly today, int oceanLeadDays, bool withWorks, WorkCalendar? calendar = null,
        IReadOnlyList<StageLink>? crossLinks = null, IReadOnlyDictionary<WorkItem, Rules.Expected>? expected = null)
    {
        var cal = calendar ?? WorkCalendar.WeekendsOnly;
        var list = new List<StageView>();
        DateOnly? prevTarget = p.StartDate;       // 목표 막대의 시작: 직전 단계 목표일(없으면 착수일)
        DateOnly? prevCompleted = p.StartDate;    // 실행 막대의 시작: 직전 단계 완료일(첫 단계는 착수일)
        // 동시 진행 묶음(규칙 23): 묶음의 단계는 모두 묶음 첫 단계와 같은 시작을 쓰고, 묶음 뒤의 단계는 묶음에서 가장 늦은 목표일·완료일(하나라도 미완료면 없음)부터
        DateOnly? groupTarget = prevTarget, groupCompleted = prevCompleted;
        var inbound = Rules.InboundRecommendation(p, oceanLeadDays);

        // 의존 관계에서 나오는 값은 작업을 내보낼 때만 계산한다
        IReadOnlyDictionary<int, int>? floats = null;
        var preds = new Dictionary<int, List<int>>();
        var violated = new HashSet<int>();
        if (withWorks)
        {
            floats = Rules.Floats(p, cal);
            expected ??= Rules.ForwardPass(p, cal, today);
            var byId = new Dictionary<int, (WorkItem Work, Stage Stage)>();
            foreach (var st in p.Stages)
                foreach (var w in st.Works) byId[w.Id] = (w, st);
            foreach (var l in p.Links)
            {
                if (!byId.TryGetValue(l.PredecessorId, out var from) || !byId.TryGetValue(l.SuccessorId, out var to)) continue;
                if (!preds.TryGetValue(to.Work.Id, out var ids)) preds[to.Work.Id] = ids = new List<int>();
                ids.Add(from.Work.Id);
                // 밀기 대상(미착수·단계 미완료)만 위반으로 표시한다 — 나머지는 자동으로 옮기지 않으므로 경고할 일이 아니다
                if (Rules.IsMovable(to.Work, to.Stage) && Rules.Violates(l, from.Work, to.Work, cal)) violated.Add(to.Work.Id);
            }
        }

        // 단계 일정 표의 근무일 간격 (목표일 초안·기본 기간과 같은 기준)
        var orderedStages = Rules.Ordered(p).ToList();
        var flags = Rules.ParallelFlags(orderedStages);
        var gaps = Rules.TargetGaps(p.StartDate, orderedStages.Select(x => x.TargetDate).ToList(), cal, flags);

        foreach (var (s, index) in orderedStages.Select((x, i) => (x, i)))
        {
            var status = Rules.StatusOf(s, p, today);
            var parallel = index > 0 && s.Parallel;
            if (!parallel)
            {
                groupTarget = prevTarget;
                groupCompleted = prevCompleted;
            }

            DateOnly? planFrom = s.TargetDate == null ? null : groupTarget;
            // 목표일을 작업에 맞추는 단계의 목표 막대는 작업 일정 그대로(가장 이른 목표 시작부터)
            if (s.AutoTarget && s.TargetDate != null && Rules.WorksStart(s) is { } worksStart && worksStart <= s.TargetDate.Value) planFrom = worksStart;
            if (planFrom != null && planFrom.Value > s.TargetDate!.Value) planFrom = s.TargetDate;

            // 실행 막대: 직전 단계가 끝났으면 그 완료일부터, 본 단계 완료일(진행 중이면 오늘)까지
            DateOnly? actualFrom = groupCompleted;
            DateOnly? actualTo = s.CompletedDate ?? (actualFrom != null && p.State == ProjectState.Active ? today : null);
            if (s.CompletedDate != null && actualFrom == null) actualFrom = planFrom ?? s.CompletedDate;
            if (actualTo == null) actualFrom = null;
            if (actualFrom != null && actualTo != null && actualFrom.Value > actualTo.Value) actualFrom = actualTo;

            var lateDays = status == StageStatus.Late ? today.DayNumber - s.TargetDate!.Value.DayNumber : 0;

            var works = withWorks
                ? s.Works.OrderBy(w => w.PlanStart).ThenBy(w => w.Id)
                    .Select(w => Work(w, today, cal, floats, preds.TryGetValue(w.Id, out var ids) ? ids : null, violated.Contains(w.Id), s,
                        expected!.GetValueOrDefault(w)))
                    .ToList()
                : new List<WorkView>();

            var checks = s.Checks.OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .Select(c => new CheckView(c.Id, c.Text, c.IsDone, c.DoneBy?.Name, c.DoneAt)).ToList();

            list.Add(new StageView
            {
                Id = s.Id, Version = s.Version, Name = s.Name, Kind = Key(s.Kind), Sort = s.SortOrder,
                TargetDate = s.TargetDate, CompletedDate = s.CompletedDate,
                BaselineDate = s.BaselineDate, SlipDays = Rules.SlipDays(s),
                Status = Key(status), Progress = Rules.StageProgress(s), LateDays = lateDays,
                PlanFrom = planFrom, WorkMin = Rules.StageStart(p, s), ActualFrom = actualFrom, ActualTo = actualTo,
                Forecast = Rules.Forecast(s, today, expected), ForecastOver = Rules.ForecastOverDays(s, today, expected),
                InboundHint = s.Kind == StageKind.Inbound && s.CompletedDate == null ? inbound : null,
                Checks = checks, CheckDone = checks.Count(c => c.Done), CheckTotal = checks.Count,
                Works = works,
                OpenWorks = withWorks && s.CompletedDate == null ? s.Works.Count(w => w.ActualEnd == null) : 0,
                LaterWorks = withWorks ? Rules.CascadeWorks(p, s).Count() : 0,
                BeyondWorks = withWorks ? s.Works.Count(w => Rules.BeyondStageDays(w, s) > 0) : 0,
                DoneLate = Rules.IsDoneLate(s),
                Chip = StageChip(status, lateDays),
                DueChip = (status is StageStatus.Current or StageStatus.Planned) && s.TargetDate != null
                          && Rules.IsSoon(Rules.DaysLeft(s.TargetDate.Value, today))
                    ? DueChip(Rules.DaysLeft(s.TargetDate.Value, today), late: false) : null,
                GapWorkDays = gaps[index],
                CrossLinks = CrossLinks(s, crossLinks, cal),
                Parallel = parallel,
                AutoTarget = s.AutoTarget,
                WorksFrom = Rules.WorksStart(s),
                WorksActualFrom = s.Works.Where(w => w.ActualStart != null).Min(w => w.ActualStart),
                WorksTo = s.Works.Count > 0 ? s.Works.Max(w => w.PlanEnd) : null,
            });

            if (parallel)
            {
                // 묶음 안: 다음 순차 단계는 묶음에서 가장 늦은 목표일 뒤, 묶음이 모두 끝났을 때의 가장 늦은 완료일 뒤에 온다
                if (s.TargetDate != null && (prevTarget == null || s.TargetDate.Value > prevTarget.Value)) prevTarget = s.TargetDate;
                prevCompleted = prevCompleted == null || s.CompletedDate == null ? null
                    : s.CompletedDate.Value > prevCompleted.Value ? s.CompletedDate : prevCompleted;
            }
            else
            {
                if (s.TargetDate != null) prevTarget = s.TargetDate;
                prevCompleted = s.CompletedDate;   // 미완료면 null → 다음 단계 실행 막대 없음
            }
        }
        return list;
    }

    // forecast: 작업 목록은 내보내지 않아도(withWorks=false) 전진 계산으로 단계 예상 종료를 구한다 — 대시보드·목록의 위험 판정용(작업 의존 Links 가 읽혀 있어야 한다).
    // utcNow: 정체 판정 기준 시각(없으면 정체로 보지 않는다)
    public static ProjectView Project(Project p, DateOnly today, LocationIndex locations, bool detail,
        bool withWorks = true, WorkCalendar? calendar = null, IReadOnlyList<StageLink>? crossLinks = null,
        bool forecast = false, DateTime? utcNow = null)
    {
        var corp = locations.Get(p.CorporationId);
        var lead = corp?.OceanLeadDays ?? 0;
        var current = Rules.CurrentStage(p);
        var currents = Rules.CurrentStages(p);
        var delayed = Rules.MostDelayedStage(p, today);
        var delayDays = Rules.DelayDays(p, today);
        var cal = calendar ?? WorkCalendar.WeekendsOnly;
        // 오늘 기준 예상 일정은 한 번만 계산해 단계·작업 표시와 재계획 수에 같이 쓴다
        var expected = withWorks || forecast ? Rules.ForwardPass(p, cal, today) : null;
        var stages = Stages(p, today, lead, withWorks, cal, crossLinks, expected);
        var endTarget = Rules.EndTarget(p);
        var baselineEnd = Rules.BaselineEnd(p);
        int? linkViolations = crossLinks == null ? null : stages.Sum(s => s.CrossLinks.Count(x => x.Violated));
        var risks = Rules.RiskReasons(p, today, expected, linkViolations);

        return new ProjectView
        {
            Id = p.Id, Version = p.Version, Title = p.Title, State = Key(p.State),
            CategoryId = p.CategoryId, Category = p.Category?.Name ?? "", CategoryKind = Key(p.Category?.Kind ?? Domain.CategoryKind.General),
            CorporationId = p.CorporationId, Corporation = corp?.Name ?? "",
            LocationId = p.LocationId, LocationPath = locations.PathBelowCorporation(p.LocationId),
            OwnerId = p.OwnerId, Owner = p.Owner?.Name ?? "", OwnerOrg = OrgName(p.Owner?.OrgUnit),
            StartDate = p.StartDate, EndTarget = endTarget,
            Progress = Rules.ProjectProgress(p), DelayDays = delayDays, DelayedStage = delayDays > 0 ? delayed?.Name : null,
            // 동시 진행 묶음(규칙 23)이면 진행 중인 단계 이름을 함께 적고, 목표일은 그중 가장 늦은 날
            CurrentStage = current == null ? null : string.Join(" · ", currents.Select(x => x.Name)),
            CurrentTarget = currents.Count > 1 ? currents.Where(x => x.TargetDate != null).Select(x => x.TargetDate).DefaultIfEmpty(null).Max() : current?.TargetDate,
            WorkCount = p.Stages.Sum(s => s.Works.Count), OceanLeadDays = lead,
            BaselineAt = p.BaselineAt, BaselineEnd = baselineEnd,
            SlipDays = Rules.SlipDays(endTarget, baselineEnd),
            CriticalCount = stages.Sum(s => s.Works.Count(w => w.Critical)),
            Stages = stages,
            Links = withWorks ? p.Links.OrderBy(l => l.Id).Select(l => new LinkView(l.Id, l.PredecessorId, l.SuccessorId, l.LagDays, Key(l.Type))).ToList() : new List<LinkView>(),

            Vendor = detail ? p.Vendor : null,
            Description = detail ? p.Description : null,
            Equipments = detail ? p.Equipments.OrderBy(e => e.Id).Select(e => new ItemView(e.EquipmentTypeId, EquipmentName(e.EquipmentType), e.Quantity, e.Note)).ToList() : null,
            Containers = detail ? p.Containers.OrderBy(e => e.Id).Select(e => new ItemView(e.ContainerTypeId, e.ContainerType?.Name ?? "", e.Quantity, e.Note)).ToList() : null,
            Activities = detail ? p.Activities.OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
                .Select(a => new ActivityView(a.Id, Key(a.Type), a.Text, a.Reason, a.User?.Name ?? "", a.At, a.StageId, a.WorkItemId)).ToList() : null,
            Attachments = detail ? p.Attachments.OrderByDescending(a => a.UploadedAt).ThenByDescending(a => a.Id)
                .Select(a => new AttachmentView(a.Id, a.FileName, a.ContentType, a.Size, a.UploadedBy?.Name ?? "", a.UploadedAt, a.StageId,
                    PreviewTypes.Contains(a.ContentType))).ToList() : null,
            TargetChanges = detail ? Rules.DecisionCount(p.Activities.Where(a => a.Type == ActivityType.TargetChanged).Select(a => a.BatchId)) : 0,
            CreatedBy = detail ? p.CreatedBy?.Name : null,
            CreatedAt = detail ? p.CreatedAt : null,
            UpdatedAt = p.UpdatedAt,      // 목록·대시보드의 '최근 변경' 정렬에도 쓴다
            GroupId = p.GroupId,
            Chip = ProjectChip(p.State, delayDays),
            StateLabel = StateLabel(p.State, delayDays),
            ReplanCount = withWorks && expected != null ? Rules.ReplanMoves(p, cal, today, expected).Count : 0,
            LinkViolations = linkViolations,
            Risks = risks,
            RiskDays = Rules.RiskDays(risks),
            AtRisk = Rules.AtRisk(delayDays, risks),
            Stale = utcNow != null && Rules.IsStale(p.State, p.UpdatedAt, utcNow.Value),
        };
    }

    // 이 단계에 걸린 과제 간 연결 (상대 단계 기준으로 보인다). 연결의 두 단계와 그 과제(제목)가 읽혀 있어야 한다
    private static List<CrossLinkView> CrossLinks(Stage s, IReadOnlyList<StageLink>? links, WorkCalendar cal)
    {
        var list = new List<CrossLinkView>();
        if (links == null || s.Id == 0) return list;
        foreach (var l in links.OrderBy(l => l.Id))
        {
            if (l.PredecessorStage == null || l.SuccessorStage == null) continue;
            var mine = l.PredecessorStageId == s.Id ? "succ" : l.SuccessorStageId == s.Id ? "pred" : null;
            if (mine == null) continue;
            var other = mine == "succ" ? l.SuccessorStage : l.PredecessorStage;
            list.Add(new CrossLinkView(l.Id, mine, other.ProjectId, other.Project?.Title ?? "", other.Id, other.Name,
                other.CompletedDate ?? other.TargetDate, other.CompletedDate != null, l.LagDays,
                Rules.StageLinkEarliest(l, l.PredecessorStage, cal),
                Rules.StageLinkViolated(l, l.PredecessorStage, l.SuccessorStage, cal)));
        }
        return list;
    }

    // "AGV · Belt" 처럼 대분류와 함께 표시
    public static string EquipmentName(EquipmentType? t)
    {
        if (t == null) return "";
        return t.Parent == null ? t.Name : $"{t.Parent.Name} · {t.Name}";
    }

    // ── 상태 칩·라벨 (화면·Excel·PDF 공용) ─────────────────────────────────
    // 같은 상태를 화면마다 따로 적으면 글자·색이 어긋난다. 칩과 표 글자를 여기서만 정한다

    // 과제 표 글자: 지연이면 '지연', 아니면 상태 이름
    public static string StateLabel(ProjectState state, int delayDays) => delayDays > 0 ? "지연" : Label(state);

    public static ChipView ProjectChip(ProjectState state, int delayDays) =>
        delayDays > 0 ? new("alarm", "alert", $"지연 D+{delayDays}")
        : state switch
        {
            ProjectState.Active => new("accent", null, "진행"),
            ProjectState.Done => new("ok", "check", "완료"),
            ProjectState.Hold => new("", "pause", "보류"),
            _ => new("", "ban", "중단"),
        };

    public static ChipView StageChip(StageStatus status, int lateDays) => status switch
    {
        StageStatus.Done => new("ok", "check", "완료"),
        StageStatus.Late => new("alarm", "alert", $"지연 D+{lateDays}"),
        StageStatus.Current => new("accent", null, "진행 중"),
        _ => new("", null, "예정"),
    };

    // 작업: 지연 → 완료(초과 완료) → 단계 완료로 끝남 → 시작 지연 → 진행 중 → 예정 순으로 본다.
    // 시작 지연(목표 시작일이 지났는데 시작하지 않음)은 아직 목표 종료 전이라 '지연'(빨강)이 아닌 위험(노랑)이다
    public static ChipView WorkChip(bool late, WorkStatus status, bool doneLate, bool closedByStage, bool startLate = false) =>
        late ? new("alarm", "alert", "지연")
        : status == WorkStatus.Done ? (doneLate ? new("warn", "clock", "초과 완료") : new("ok", "check", "완료"))
        : closedByStage ? new("ok", "check", "완료(단계)")      // '완료'로 시작해 표의 색도 완료와 같다
        : startLate && status == WorkStatus.Planned ? new("warn", "clock", "시작 지연")
        : status == WorkStatus.InProgress ? new("accent", null, "진행 중")
        : new("", null, "예정");

    // 목표일까지 남은 날: 지났으면 '지연 D+n'(빨강), 임박(Rules.SoonDays 안)이면 노랑, 그 밖은 회색 'D-n'
    public static ChipView DueChip(int daysLeft, bool late) =>
        late || daysLeft < 0 ? new("alarm", "alert", $"지연 D+{-daysLeft}")
        : Rules.IsSoon(daysLeft) ? new("warn", "clock", daysLeft == 0 ? "오늘" : $"D-{daysLeft}")
        : new("", null, $"D-{daysLeft}");
}
