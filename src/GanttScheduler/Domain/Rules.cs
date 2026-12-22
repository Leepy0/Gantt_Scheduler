namespace GanttScheduler.Domain;

public enum StageStatus { Planned, Current, Late, Done }
public enum WorkStatus { Planned, InProgress, Done }

// 규칙 위반 — 화면에는 400 응답의 메시지로 그대로 전달된다
public class RuleException : Exception
{
    public string? Field { get; }
    public RuleException(string message, string? field = null) : base(message) => Field = field;
}

// 상태·진행률·예상 종료 계산. DB 접근 없는 순수 함수만 둔다
public static class Rules
{
    public const int ProgressStep = 5;

    public static IEnumerable<Stage> Ordered(Project p) => p.Stages.OrderBy(s => s.SortOrder).ThenBy(s => s.Id);

    // ── 동시 진행 단계 (규칙 23) ─────────────────────────────────────────
    // '앞 단계와 동시 진행'(Stage.Parallel) 표시가 있는 단계는 바로 앞 단계와 한 묶음이다 — 묶음 안의 단계는 서로 선후 관계가 없다.
    // 초안·간격·템플릿 작업 시작·연쇄 이동·현재 단계 판정이 모두 이 묶음을 본다. 첫 단계의 표시는 뜻이 없다(앞 단계가 없다)

    public static List<bool> ParallelFlags(IEnumerable<Stage> ordered) => ordered.Select(s => s.Parallel).ToList();

    // 순서 위치 i 의 단계가 속한 묶음의 첫 단계 위치
    public static int GroupStart(IReadOnlyList<bool> parallel, int i)
    {
        while (i > 0 && i < parallel.Count && parallel[i]) i--;
        return Math.Max(0, i);
    }

    // 단계 시작일: 첫 묶음은 과제 착수일, 그 뒤는 앞 단계들의 가장 늦은 목표일 다음 날(동시 진행 묶음 안의 단계는 보지 않는다).
    // 앞 단계에 목표일이 하나도 없으면 착수일. 작업의 목표 시작은 이보다 앞설 수 없다(사용자 요청 0.10.3)
    public static DateOnly StageStart(Project p, Stage stage)
    {
        var ordered = Ordered(p).ToList();
        var at = ordered.FindIndex(x => ReferenceEquals(x, stage) || (stage.Id != 0 && x.Id == stage.Id));
        if (at < 0) return p.StartDate;
        var first = GroupStart(ParallelFlags(ordered), at);
        var prev = ordered.Take(first).Where(x => x.TargetDate != null).Select(x => x.TargetDate!.Value).ToList();
        return prev.Count == 0 ? p.StartDate : prev.Max().AddDays(1);
    }

    public static void ValidateWorkStart(Project p, Stage stage, DateOnly planStart, string field = "planStart")
    {
        var min = StageStart(p, stage);
        if (planStart < min)
            throw new RuleException($"작업 시작은 단계 '{stage.Name}' 시작일({min:yyyy-MM-dd}) 이후로 입력", field);
    }

    // 순서 위치 i 의 단계가 속한 묶음의 마지막 단계 위치
    public static int GroupEnd(IReadOnlyList<bool> parallel, int i)
    {
        while (i + 1 < parallel.Count && parallel[i + 1]) i++;
        return i;
    }

    // 이 단계보다 뒤에 오는 단계 — 같은 묶음(동시 진행)의 단계는 뒤가 아니다. 연쇄 이동·이후 단계 작업 이동의 범위
    public static IEnumerable<Stage> LaterStages(Project p, Stage stage)
    {
        var ordered = Ordered(p).ToList();
        var i = ordered.FindIndex(x => ReferenceEquals(x, stage) || (stage.Id != 0 && x.Id == stage.Id));
        if (i < 0) return ordered.Where(x => x.SortOrder > stage.SortOrder);
        return ordered.Skip(GroupEnd(ParallelFlags(ordered), i) + 1);
    }

    // 지금 진행 중인 단계들: 순서상 첫 미완료 단계와 같은 묶음의 미완료 단계 (동시 진행이 없으면 하나)
    public static List<Stage> CurrentStages(Project p)
    {
        var ordered = Ordered(p).ToList();
        var first = ordered.FindIndex(s => s.CompletedDate == null);
        if (first < 0) return new List<Stage>();
        var flags = ParallelFlags(ordered);
        var start = GroupStart(flags, first);
        var end = GroupEnd(flags, first);
        return ordered.Skip(start).Take(end - start + 1).Where(s => s.CompletedDate == null).ToList();
    }

    // 목표일을 작업 일정에 맞추는 단계(Stage.AutoTarget)의 목표일: 작업들의 가장 늦은 목표 종료일. 작업이 없으면 null(그대로 둔다)
    public static DateOnly? AutoTargetOf(Stage s) => s.AutoTarget && s.Works.Count > 0 ? s.Works.Max(w => w.PlanEnd) : null;

    // 작업이 있는 단계의 작업 기준 시작(가장 이른 목표 시작일) — 목표일을 작업에 맞추는 단계의 목표 막대 시작
    public static DateOnly? WorksStart(Stage s) => s.Works.Count > 0 ? s.Works.Min(w => w.PlanStart) : null;

    public static WorkStatus StatusOf(WorkItem w) =>
        w.ActualEnd != null ? WorkStatus.Done
        : w.ActualStart != null ? WorkStatus.InProgress
        : WorkStatus.Planned;

    // 미완료인데 목표 종료일이 지남
    public static bool IsLate(WorkItem w, DateOnly today) => w.ActualEnd == null && w.PlanEnd < today;

    // 완료된 단계의 작업은 단계와 함께 끝난 것으로 본다. 단계만 완료하는 운영(규칙 2)을 허용하므로
    // 실적 종료가 비어 있어도 지연·임계·내 할 일에 남기지 않는다 (상세·내 할 일·주간 보고가 이 판정을 함께 쓴다)
    public static bool IsOpen(WorkItem w, Stage stage) => w.ActualEnd == null && stage.CompletedDate == null;

    public static bool IsLate(WorkItem w, Stage stage, DateOnly today) => IsOpen(w, stage) && w.PlanEnd < today;

    // 의존 관계에 따라 일정을 옮길 수 있는 작업: 아직 시작하지 않았고 단계도 끝나지 않았다.
    // 밀기·위반 표시·저장할 때의 선행 검사가 모두 이 판정을 쓴다 — 서로 다르게 보면 '표시는 없는데 저장이 막히는' 일이 생긴다
    public static bool IsMovable(WorkItem w, Stage stage) => IsMovable(w.ActualStart, stage);

    // 저장하려는 값(실적 시작, 옮겨 갈 단계)으로 판정할 때
    public static bool IsMovable(DateOnly? actualStart, Stage stage) => actualStart == null && stage.CompletedDate == null;

    // 실적 종료 없이 단계 완료로 함께 끝난 것으로 보는 작업 (화면은 '진행 중'·'시작 전' 대신 단계 완료일에 끝난 것으로 그린다)
    public static bool IsClosedByStage(WorkItem w, Stage stage) => w.ActualEnd == null && stage.CompletedDate != null;

    // 완료했지만 목표 종료일보다 늦게 끝남
    public static bool IsDoneLate(WorkItem w) => w.ActualEnd != null && w.ActualEnd.Value > w.PlanEnd;

    // 단계 진행률: 완료 100, 작업이 있으면 작업 진행률 평균, 없으면 0
    public static int StageProgress(Stage s) => s.CompletedDate != null ? 100 : WorksProgress(s);

    // 완료 여부를 보지 않은 작업 진행률 평균(작업이 없으면 0) — 완료를 취소하면 단계 진행률이 이 값으로 돌아간다
    public static int WorksProgress(Stage s)
    {
        if (s.Works.Count == 0) return 0;
        return (int)Math.Round(s.Works.Average(w => (double)w.Progress), MidpointRounding.AwayFromZero);
    }

    // 과제 진행률: 단계 진행률의 평균 (단계마다 같은 비중)
    public static int ProjectProgress(Project p)
    {
        if (p.Stages.Count == 0) return 0;
        return (int)Math.Round(p.Stages.Average(s => (double)StageProgress(s)), MidpointRounding.AwayFromZero);
    }

    public static Stage? CurrentStage(Project p) => Ordered(p).FirstOrDefault(s => s.CompletedDate == null);

    public static StageStatus StatusOf(Stage s, Project p, DateOnly today)
    {
        if (s.CompletedDate != null) return StageStatus.Done;
        if (IsLate(s, today)) return StageStatus.Late;
        // 순서상 첫 미완료 단계(와 그 동시 진행 묶음의 미완료 단계)가 '진행 중'
        return CurrentStages(p).Any(x => ReferenceEquals(x, s)) ? StageStatus.Current : StageStatus.Planned;
    }

    // 작업 일정에서 올려 계산한 단계 예상 종료일. 작업이 없거나 단계가 완료됐으면 null
    public static DateOnly? Forecast(Stage s, DateOnly today)
    {
        if (s.CompletedDate != null || s.Works.Count == 0) return null;
        DateOnly max = DateOnly.MinValue;
        foreach (var w in s.Works)
        {
            // 미완료 작업이 목표일을 넘겼으면 최소 오늘까지는 걸린다
            var end = w.ActualEnd ?? (w.PlanEnd < today ? today : w.PlanEnd);
            if (end > max) max = end;
        }
        return max;
    }

    // 예상 종료일이 단계 목표일을 넘는 일수 (넘지 않으면 0)
    public static int ForecastOverDays(Stage s, DateOnly today) => OverDays(Forecast(s, today), s.TargetDate);

    // 전진 계산(ForwardPass)의 예상 종료로 올린 단계 예상 종료 — 선행 작업의 지연이 후행으로 전파된 값.
    // 작업을 읽는 화면(상세)에서 쓰고, 작업 의존을 다루지 않는 대시보드·목록은 위의 간단한 계산을 쓴다
    public static DateOnly? Forecast(Stage s, DateOnly today, IReadOnlyDictionary<WorkItem, Expected>? expected)
    {
        if (expected == null) return Forecast(s, today);
        if (s.CompletedDate != null || s.Works.Count == 0) return null;
        DateOnly max = DateOnly.MinValue;
        foreach (var w in s.Works)
        {
            var end = expected.TryGetValue(w, out var e) ? e.End : w.ActualEnd ?? (w.PlanEnd < today ? today : w.PlanEnd);
            if (end > max) max = end;
        }
        return max;
    }

    public static int ForecastOverDays(Stage s, DateOnly today, IReadOnlyDictionary<WorkItem, Expected>? expected) =>
        OverDays(Forecast(s, today, expected), s.TargetDate);

    // 작업 목표 종료가 단계 목표일을 넘는 달력 일수 — 간트의 유일한 일정 경고(사용자 요청: 예상 종료 표시·임계 표시 대신).
    // 끝난 단계는 지난 일이라 보지 않는다(0)
    public static int BeyondStageDays(WorkItem w, Stage s) =>
        s.CompletedDate != null ? 0 : OverDays(w.PlanEnd, s.TargetDate);

    // 예상 종료가 목표일을 넘는 달력 일수 (넘지 않거나 어느 하나가 없으면 0)
    public static int OverDays(DateOnly? forecast, DateOnly? target)
    {
        if (forecast == null || target == null) return 0;
        var d = forecast.Value.DayNumber - target.Value.DayNumber;
        return d > 0 ? d : 0;
    }

    // 과제 지연 일수: 진행 중 과제에서 목표일이 지난 미완료 단계 중 가장 오래 밀린 것 기준
    public static int DelayDays(Project p, DateOnly today)
    {
        if (p.State != ProjectState.Active) return 0;
        int max = 0;
        foreach (var s in p.Stages)
        {
            if (s.CompletedDate != null || s.TargetDate == null) continue;
            var d = today.DayNumber - s.TargetDate.Value.DayNumber;
            if (d > max) max = d;
        }
        return max;
    }

    // 지연 기준이 된 단계 (가장 오래 밀린 미완료 단계)
    public static Stage? MostDelayedStage(Project p, DateOnly today) =>
        p.Stages.Where(s => s.CompletedDate == null && s.TargetDate != null && s.TargetDate.Value < today)
                .OrderBy(s => s.TargetDate).FirstOrDefault();

    // 마지막 단계 목표일 = 과제 목표 종료일
    public static DateOnly? EndTarget(Project p)
    {
        DateOnly? max = null;
        foreach (var s in p.Stages)
            if (s.TargetDate != null && (max == null || s.TargetDate.Value > max.Value)) max = s.TargetDate;
        return max;
    }

    // 모든 단계가 끝났는가 (단계가 하나도 없으면 false)
    public static bool AllStagesDone(Project p) => p.Stages.Count > 0 && p.Stages.All(s => s.CompletedDate != null);

    // 입고 추천일 = 검수 단계 일자(완료일 우선, 없으면 목표일) + 법인 해상 운송 소요일
    public static DateOnly? InboundRecommendation(Project p, int oceanLeadDays) => InboundRecommendation(Ordered(p), oceanLeadDays);

    // 순서대로 놓인 단계로 계산한다 — 단계 일정 표·등록 초안처럼 아직 저장하지 않은 날짜로 추천일을 다시 볼 때
    public static DateOnly? InboundRecommendation(IEnumerable<Stage> ordered, int oceanLeadDays)
    {
        var inspection = ordered.LastOrDefault(s => s.Kind == StageKind.Inspection);
        var baseDate = inspection?.CompletedDate ?? inspection?.TargetDate;
        if (baseDate == null) return null;
        // 아직 검증하지 않은 날짜(초안·미리보기의 9999-12-31 같은 오타)로도 부르므로 DateOnly 범위를 넘으면 추천하지 않는다
        var day = (long)baseDate.Value.DayNumber + oceanLeadDays;
        return day < DateOnly.MinValue.DayNumber || day > DateOnly.MaxValue.DayNumber ? null : DateOnly.FromDayNumber((int)day);
    }

    // 일정 변경 사유는 계획 일정을 확정한 뒤에만 받는다 — 확정 전은 계획을 짜는 중이라 바꿀 때마다 사유를 묻으면 초안 작업이 막힌다(사용자 요청).
    // 확정 전 변경도 활동 이력(이전 → 새 값)은 그대로 남는다
    public static bool NeedsChangeReason(Project p) => p.BaselineAt != null;

    // 등록할 때 완료로 볼 지난 단계: 순서상 앞에서부터, 목표일이 오늘보다 앞선 미완료 단계(사용자 요청 — 진행 중인 과제를 늦게 등록할 때
    // 이미 끝난 단계를 하나씩 완료하지 않게). 목표일이 없거나 오늘 이후인 단계에서 멈춘다 — 순서를 건너뛰어 완료하지 않는다(진행 단계 판정이 순서를 본다)
    public static List<Stage> PastStages(Project p, DateOnly today) =>
        Ordered(p).Where(s => s.CompletedDate == null).TakeWhile(s => s.TargetDate is { } t && t < today).ToList();

    // ── 계획 일정 ───────────────────────────────────────────────────────────

    // 계획 일정 대비 밀린 일수 (당겨졌으면 음수). 계획 일정이나 목표일이 없으면 null
    public static int? SlipDays(Stage s) => SlipDays(s.TargetDate, s.BaselineDate);

    // 지금 값이 기준값보다 밀린 달력 일수. 단계·작업·과제의 '계획 일정 대비 +n일'이 모두 이것을 거친다 —
    // 비교 기준(최신·1차·직전 차수)을 바꿔도 같은 식으로 센다(UseBaseline 이 기준값만 바꿔 넣는다)
    public static int? SlipDays(DateOnly? current, DateOnly? baseline) =>
        current == null || baseline == null ? null : current.Value.DayNumber - baseline.Value.DayNumber;

    // 계획 일정 차수 하나를 만든다: 지금 단계 목표일과 작업 목표 일정을 그대로 고정한다(규칙 12). 단계·작업 Id 는 느슨한 참조 —
    // 나중에 지워도 그 차수의 기록은 남는다. 저장 전 새 단계·작업(Id 0)은 없다고 보고 넣지 않는다
    public static List<BaselineItem> BaselineItems(Project p)
    {
        var items = new List<BaselineItem>();
        foreach (var s in p.Stages.Where(s => s.Id != 0))
        {
            items.Add(new BaselineItem { StageId = s.Id, End = s.TargetDate });
            foreach (var w in s.Works.Where(w => w.Id != 0))
                items.Add(new BaselineItem { WorkItemId = w.Id, Start = w.PlanStart, End = w.PlanEnd });
        }
        return items;
    }

    // 비교 기준을 고른 차수로 바꾼다 — 읽기 전용 그래프(추적하지 않는 상세 화면용)의 계획 일정 열에 그 차수의 값을 넣는다.
    // 그 차수 뒤에 생긴 단계·작업은 기준값이 없다(null → '+n일' 없음). 이후 계산(SlipDays·BaselineEnd·간트 계획 일정 막대)은 그대로 따라온다
    public static void UseBaseline(Project p, IEnumerable<BaselineItem> items, DateTime at)
    {
        var stages = new Dictionary<int, BaselineItem>();
        var works = new Dictionary<int, BaselineItem>();
        foreach (var i in items)
        {
            if (i.StageId is int sid) stages[sid] = i;
            else if (i.WorkItemId is int wid) works[wid] = i;
        }
        p.BaselineAt = at;
        foreach (var s in p.Stages)
        {
            s.BaselineDate = stages.TryGetValue(s.Id, out var si) ? si.End : null;
            foreach (var w in s.Works)
            {
                var found = works.TryGetValue(w.Id, out var wi);
                w.BaselineStart = found ? wi!.Start : null;
                w.BaselineEnd = found ? wi!.End : null;
            }
        }
    }

    public static DateOnly? BaselineEnd(Project p)
    {
        DateOnly? max = null;
        foreach (var s in p.Stages)
            if (s.BaselineDate != null && (max == null || s.BaselineDate.Value > max.Value)) max = s.BaselineDate;
        return max;
    }

    // ── 의존 관계 ────────────────────────────────────────────────────────

    public static IEnumerable<WorkItem> AllWorks(Project p) => p.Stages.SelectMany(s => s.Works);

    // 의존 간격(근무일)의 범위. 음수(앞당김)는 받지 않는다
    public const int MaxLagDays = 250;

    public static void ValidateLag(int lagDays, string field = "predecessors")
    {
        if (lagDays < 0 || lagDays > MaxLagDays)
            throw new RuleException($"의존 간격은 0~{MaxLagDays} 근무일로 입력", field);
    }

    // 의존 관계 하나가 후행 작업에 거는 가장 이른 시작일 (결과는 근무일). 의존 판정은 모두 이 함수를 거친다 —
    // 밀기(Reschedule)·저장 검사·여유(Floats)·위반 표시·전진 계산(ForwardPass)이 같은 답을 쓴다.
    //  FS(끝나면 시작): 선행 종료 다음 근무일 + 간격
    //  SS(같이 시작): 선행 시작일(휴일이면 다음 근무일) + 간격 — 같은 날 시작해도 된다
    //  FF(같이 끝): 후행 종료가 선행 종료일 + 간격(EarliestEnd) 이후가 되는 시작일 — 후행의 근무일 기간만큼 거꾸로 센다
    public static DateOnly EarliestStart(WorkLink link, DateOnly predecessorStart, DateOnly predecessorEnd, int successorWorkDays, WorkCalendar cal)
    {
        var lag = Math.Max(0, link.LagDays);
        return link.Type switch
        {
            LinkType.SS => cal.AddWorkingDays(cal.NextWorkingDay(predecessorStart), lag),
            LinkType.FF => cal.AddWorkingDays(EarliestEnd(link, predecessorEnd, cal), -(Math.Max(1, successorWorkDays) - 1)),
            _ => cal.EarliestStartAfter(predecessorEnd, lag),
        };
    }

    public static DateOnly EarliestStart(WorkLink link, WorkItem predecessor, WorkItem successor, WorkCalendar cal) =>
        EarliestStart(link, predecessor.PlanStart, predecessor.PlanEnd, WorkDays(successor, cal), cal);

    // FF 연결에서 후행이 끝날 수 있는 가장 이른 날 (선행 종료일 + 간격 근무일).
    // 휴일 종료는 FS 처럼 직전 근무일에 끝난 것으로 본다 — 토요일 종료로 적힌 선행은 금요일에 일을 마치므로, 간격 0 이면 후행도
    // 금요일(또는 같은 토요일)에 끝나도 된다. 다음 근무일로 올리면 간격 0 이 간격 1 처럼 한 근무일 더 민다
    public static DateOnly EarliestEnd(WorkLink link, DateOnly predecessorEnd, WorkCalendar cal) =>
        cal.AddWorkingDays(cal.EarliestStartAfter(predecessorEnd, link.LagDays), -1);

    // start 로 잡은 일정이 가장 이른 날보다 먼저 시작하는가. 휴일 시작은 다음 근무일에 시작하는 것으로 본다
    // (Place 와 같은 기준 — 토요일 시작으로 적힌 작업은 월요일부터 일하므로 금요일에 끝난 선행과 어긋나지 않는다)
    public static bool StartsBefore(DateOnly start, DateOnly earliest, WorkCalendar cal) => cal.NextWorkingDay(start) < earliest;

    // 선행을 지정한 작업의 일정 맞춤(사용자 요청 — 겹치면 저장을 거절하지 않고 옮긴다): 선행들이 허용하는 날보다 이르면
    // 근무일 기간을 지킨 채 그날로 미룬 일정, 어긋나지 않으면 null. 밀기(Reschedule)와 같이 앞으로 당기지는 않는다
    public static (DateOnly Start, DateOnly End)? FitAfter(IEnumerable<(WorkLink Link, WorkItem Pred)> preds, DateOnly start, DateOnly end, WorkCalendar cal)
    {
        var days = Math.Max(1, cal.WorkingDays(start, end));
        DateOnly? earliest = null;
        foreach (var (link, pred) in preds)
        {
            var e = EarliestStart(link, pred.PlanStart, pred.PlanEnd, days, cal);
            if (earliest == null || e > earliest.Value) earliest = e;
        }
        return earliest != null && StartsBefore(start, earliest.Value, cal) ? Place(earliest.Value, days, cal) : null;
    }

    // 후행 작업이 선행 작업이 허용하는 날보다 먼저 시작하는가
    public static bool Violates(WorkLink link, WorkItem predecessor, WorkItem successor, WorkCalendar cal) =>
        StartsBefore(successor.PlanStart, EarliestStart(link, predecessor, successor, cal), cal);

    public static bool Violates(WorkItem predecessor, WorkItem successor, int lagDays, WorkCalendar cal) =>
        Violates(new WorkLink { LagDays = lagDays }, predecessor, successor, cal);

    // 화면·이력에 쓰는 유형 이름
    public static string LinkLabel(LinkType type) => type switch
    {
        LinkType.SS => "같이 시작",
        LinkType.FF => "같이 끝",
        _ => "끝나면 시작",
    };

    // 연결 하나의 설명: "끝나면 시작" / "같이 시작 +2근무일"
    public static string LinkText(LinkType type, int lagDays) => LinkLabel(type) + (lagDays > 0 ? $" +{lagDays}근무일" : "");

    // 입력 문자열('fs'·'SS'·빈 값) → 유형. 빈 값은 FS
    public static LinkType ParseLinkType(string? value, string field = "predecessors") =>
        string.IsNullOrWhiteSpace(value) ? LinkType.FS
        : Enum.TryParse<LinkType>(value.Trim(), ignoreCase: true, out var t) && Enum.IsDefined(t) ? t
        : throw new RuleException("의존 유형을 다시 선택", field);

    // 작업의 근무일 기간. 주말에만 걸친 작업도 1일로 본다(옮긴 뒤 기간이 0 이 되지 않게)
    public static int WorkDays(WorkItem w, WorkCalendar cal) => Math.Max(1, cal.WorkingDays(w.PlanStart, w.PlanEnd));

    // 시작일(휴일이면 다음 근무일)부터 근무일 days 일을 차지하는 일정
    public static (DateOnly Start, DateOnly End) Place(DateOnly start, int days, WorkCalendar cal)
    {
        var s = cal.NextWorkingDay(start);
        return (s, cal.AddWorkingDays(s, Math.Max(1, days) - 1));
    }

    // 작업을 근무일 n 일만큼 옮긴다(연쇄 이동). 근무일 기간은 그대로
    public static (DateOnly Start, DateOnly End) ShiftWork(WorkItem w, int workingDays, WorkCalendar cal)
    {
        var days = WorkDays(w, cal);
        var start = cal.AddWorkingDays(cal.NextWorkingDay(w.PlanStart), workingDays);
        return Place(start, days, cal);
    }

    // 작업별 여유(근무일): 이 작업이 며칠 밀려도 단계 목표일과 후행 작업이 지켜지는가.
    // 자기 단계 목표일까지 남은 근무일과, 후행 작업 시작까지의 틈 + 후행 작업의 여유 중 가장 작은 값.
    // 근무일로 세므로 목표일이 주말이고 작업이 직전 금요일에 끝나면 여유 0(임계)이다.
    // 목표일이 없는 단계처럼 제약이 없으면 결과에 넣지 않는다
    public static Dictionary<int, int> Floats(Project p, WorkCalendar cal)
    {
        var works = new Dictionary<int, (WorkItem Work, Stage Stage)>();
        foreach (var s in p.Stages)
            foreach (var w in s.Works) works[w.Id] = (w, s);
        var successors = p.Links.GroupBy(l => l.PredecessorId).ToDictionary(g => g.Key, g => g.ToList());
        var memo = new Dictionary<int, int?>();
        var visiting = new HashSet<int>();

        int? Float(int id)
        {
            if (memo.TryGetValue(id, out var known)) return known;
            if (!works.TryGetValue(id, out var x) || !visiting.Add(id)) return null;   // 순환은 저장 시 막지만 방어

            int? best = null;
            if (x.Stage.TargetDate != null && x.Stage.CompletedDate == null)
                best = cal.Distance(x.Work.PlanEnd, x.Stage.TargetDate.Value);

            if (successors.TryGetValue(id, out var links))
            {
                foreach (var l in links)
                {
                    if (!works.TryGetValue(l.SuccessorId, out var next)) continue;
                    var later = Float(l.SuccessorId);
                    if (later == null) continue;
                    var gap = cal.Distance(EarliestStart(l, x.Work, next.Work, cal), cal.NextWorkingDay(next.Work.PlanStart));
                    var total = gap + later.Value;
                    if (best == null || total < best.Value) best = total;
                }
            }

            visiting.Remove(id);
            memo[id] = best;
            return best;
        }

        var result = new Dictionary<int, int>();
        foreach (var id in works.Keys)
            if (Float(id) is int f) result[id] = f;
        return result;
    }

    // ── 일정 재계산(의존 밀기) ────────────────────────────────────────────

    // 단계 목표일 연쇄 이동 때 함께 옮길 수 있는 작업: 이 단계보다 뒤에 있는(동시 진행 묶음 밖) 미완료 단계의 미착수 작업
    public static IEnumerable<WorkItem> CascadeWorks(Project p, Stage stage) =>
        LaterStages(p, stage).Where(x => x.CompletedDate == null)
                  .SelectMany(x => x.Works.Where(w => IsMovable(w, x)).OrderBy(w => w.PlanStart).ThenBy(w => w.Id));

    // 재계산이 옮긴 작업 하나. Cause 는 가장 늦은 시작을 요구한 선행 작업
    public record ScheduleMove(WorkItem Work, DateOnly OldStart, DateOnly OldEnd, DateOnly NewStart, DateOnly NewEnd, WorkItem Cause);

    // 선행 일정에 맞춰 후행 작업을 뒤로 민다. 엔티티는 바꾸지 않고 이동 목록만 돌려준다(저장·미리보기가 같은 계산을 쓴다).
    // - from 과 거기서 의존 관계로 닿는 작업만 본다(from 이 null 이면 과제 전체). 선행이 둘 이상 모이는 작업도
    //   위상 정렬(Kahn) 순서로 모든 선행이 정해진 뒤 한 번만 계산한다 — 깊이 우선으로 한 경로씩 밀면 덜 밀린다.
    // - 가장 이른 시작 = 모든 선행(범위 밖 선행은 지금 일정)의 EarliestStart 중 최댓값. 그보다 이르면 근무일 기간을 지킨 채 옮긴다.
    // - 이미 시작했거나 완료된 단계의 작업은 옮기지 않는다. 앞으로 당기지 않는다.
    // - 순환이 있으면(입력 단계에서 막지만) 순환에 걸린 작업은 건드리지 않고 멈춘다.
    // 연결은 탐색 속성(Predecessor/Successor)을 먼저 보고, 없으면 Id 로 찾는다 — 아직 저장 전(Id 0)인 작업·연결도 다룬다
    public static List<ScheduleMove> Reschedule(Project p, WorkCalendar cal, IEnumerable<WorkItem>? from = null)
    {
        var g = DepGraph.Of(p);

        // 영향받는 부분 그래프: 시작 작업과 그 후행 전부 (원래 순서를 지켜 결과를 안정적으로)
        var nodes = new HashSet<WorkItem>();
        var order = new List<WorkItem>();
        var stack = new Stack<WorkItem>();
        foreach (var w in (from ?? g.Works).Where(g.StageOf.ContainsKey).Reverse()) stack.Push(w);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (!nodes.Add(cur)) continue;
            order.Add(cur);
            if (g.Succs.TryGetValue(cur, out var next))
                for (var i = next.Count - 1; i >= 0; i--) stack.Push(next[i]);
        }

        var dates = new Dictionary<WorkItem, (DateOnly Start, DateOnly End)>();
        var moves = new List<ScheduleMove>();

        foreach (var w in g.TopoOrder(order, nodes))
        {
            if (!IsMovable(w, g.StageOf[w]) || !g.Preds.TryGetValue(w, out var incoming)) continue;
            DateOnly? earliest = null;
            WorkItem? cause = null;
            var days = WorkDays(w, cal);
            foreach (var (link, pred) in incoming)
            {
                var (ps, pe) = dates.TryGetValue(pred, out var moved) ? moved : (pred.PlanStart, pred.PlanEnd);
                var e = EarliestStart(link, ps, pe, days, cal);
                if (earliest == null || e > earliest.Value) { earliest = e; cause = pred; }
            }
            if (earliest != null && StartsBefore(w.PlanStart, earliest.Value, cal))
            {
                var (ns, ne) = Place(earliest.Value, days, cal);
                dates[w] = (ns, ne);
                moves.Add(new ScheduleMove(w, w.PlanStart, w.PlanEnd, ns, ne, cause!));
            }
        }
        return moves;
    }

    // 과제의 작업 의존 그래프. 밀기(Reschedule)와 전진 계산(ForwardPass)이 같은 그래프·같은 위상 정렬을 쓴다.
    // 연결은 탐색 속성(Predecessor/Successor)을 먼저 보고, 없으면 Id 로 찾는다 — 아직 저장 전(Id 0)인 작업·연결도 다룬다
    private sealed class DepGraph
    {
        public readonly Dictionary<WorkItem, Stage> StageOf = new();
        public readonly List<WorkItem> Works = new();
        public readonly Dictionary<WorkItem, List<(WorkLink Link, WorkItem Work)>> Preds = new();
        public readonly Dictionary<WorkItem, List<WorkItem>> Succs = new();

        public static DepGraph Of(Project p)
        {
            var g = new DepGraph();
            var byId = new Dictionary<int, WorkItem>();
            foreach (var s in p.Stages)
                foreach (var w in s.Works)
                {
                    if (g.StageOf.TryAdd(w, s)) g.Works.Add(w);
                    if (w.Id != 0) byId.TryAdd(w.Id, w);
                }

            WorkItem? Resolve(WorkItem? nav, int id) =>
                nav != null && g.StageOf.ContainsKey(nav) ? nav : id != 0 && byId.TryGetValue(id, out var w) ? w : null;

            foreach (var l in p.Links)
            {
                var a = Resolve(l.Predecessor, l.PredecessorId);
                var b = Resolve(l.Successor, l.SuccessorId);
                if (a == null || b == null || ReferenceEquals(a, b)) continue;
                if (!g.Preds.TryGetValue(b, out var pl)) g.Preds[b] = pl = new();
                pl.Add((l, a));
                if (!g.Succs.TryGetValue(a, out var sl)) g.Succs[a] = sl = new();
                sl.Add(b);
            }
            return g;
        }

        // nodes 안에서의 위상 정렬(Kahn). 선행이 여럿 모이는 작업도 모든 선행이 나온 뒤에 한 번만 나온다.
        // 순환에 걸린 작업(입력 단계에서 막지만)은 결과에 넣지 않는다
        public List<WorkItem> TopoOrder(IReadOnlyList<WorkItem> order, HashSet<WorkItem> nodes)
        {
            var indegree = order.ToDictionary(w => w, w => Preds.TryGetValue(w, out var pl) ? pl.Count(x => nodes.Contains(x.Work)) : 0);
            var queue = new Queue<WorkItem>(order.Where(w => indegree[w] == 0));
            var result = new List<WorkItem>();
            while (queue.Count > 0)
            {
                var w = queue.Dequeue();
                result.Add(w);
                if (Succs.TryGetValue(w, out var next))
                    foreach (var n in next)
                        if (nodes.Contains(n) && --indegree[n] == 0) queue.Enqueue(n);
            }
            return result;
        }
    }

    // ── 오늘 기준 예측 일정(전진 계산) ──────────────────────────────────

    // 작업 하나의 예상 일정. StartLate: 목표 시작일이 지났는데 아직 시작하지 않음. Cause: 예상을 미룬 선행 작업(오늘 때문이면 null)
    public record Expected(DateOnly Start, DateOnly End, bool StartLate, WorkItem? Cause);

    // 오늘과 실적을 반영해 의존 관계를 따라 앞으로 전파한 예상 일정. 저장값은 바꾸지 않는다(규칙 1·11).
    // 위상 정렬 한 번(O(V+E)), 작업마다:
    //  - 완료: 실적 그대로. 단계 완료로 끝난 작업은 단계 완료일에 끝난 것으로 본다(규칙 3)
    //  - 진행 중: 시작은 실적, 종료는 max(목표 종료, 오늘) — FF 선행이 있으면 그 선행의 예상 종료 + 간격 이후
    //  - 미착수: 시작은 max(목표 시작, 오늘, 선행들의 예상 일정이 허용하는 가장 이른 날(EarliestStart)), 근무일 기간은 그대로.
    //    목표 시작일이 그보다 늦거나 같으면 목표 일정 그대로 둔다(당기지 않는다)
    // 순환에 걸린 작업(입력 단계에서 막지만)은 선행 없이 자기 일정만으로 본다
    public static Dictionary<WorkItem, Expected> ForwardPass(Project p, WorkCalendar cal, DateOnly today)
    {
        var g = DepGraph.Of(p);
        var all = new HashSet<WorkItem>(g.Works);
        var order = g.TopoOrder(g.Works, all);
        var done = new HashSet<WorkItem>(order);
        order.AddRange(g.Works.Where(w => !done.Contains(w)));

        var result = new Dictionary<WorkItem, Expected>();
        foreach (var w in order)
        {
            var stage = g.StageOf[w];
            var incoming = g.Preds.TryGetValue(w, out var pl)
                ? pl.Where(x => result.ContainsKey(x.Work)).Select(x => (x.Link, x.Work, result[x.Work])).ToList()
                : new List<(WorkLink Link, WorkItem Work, Expected Pred)>();
            result[w] = ExpectedOf(w, stage, incoming, cal, today);
        }
        return result;
    }

    private static Expected ExpectedOf(WorkItem w, Stage stage, List<(WorkLink Link, WorkItem Work, Expected Pred)> incoming, WorkCalendar cal, DateOnly today)
    {
        var closedAt = w.ActualEnd ?? stage.CompletedDate;
        if (closedAt is DateOnly end)
        {
            var start = w.ActualStart ?? w.PlanStart;
            return new Expected(start > end ? end : start, end, false, null);
        }

        if (w.ActualStart is DateOnly started)
        {
            var finish = w.PlanEnd < today ? today : w.PlanEnd;
            if (finish < started) finish = started;
            WorkItem? cause = null;
            foreach (var (link, work, pred) in incoming)
            {
                if (link.Type != LinkType.FF) continue;
                var e = EarliestEnd(link, pred.End, cal);
                if (e > finish) { finish = e; cause = work; }
            }
            return new Expected(started, finish, false, cause);
        }

        var days = WorkDays(w, cal);
        var earliest = today;
        WorkItem? why = null;
        foreach (var (link, work, pred) in incoming)
        {
            var e = EarliestStart(link, pred.Start, pred.End, days, cal);
            if (e > earliest) { earliest = e; why = work; }
        }
        // 휴일 시작은 다음 근무일에 시작하는 것으로 본다(StartsBefore — 이동 판정과 같은 기준). 토요일 시작으로 적힌 작업이 월요일에 시작하면 늦지 않다
        var startLate = StartsBefore(w.PlanStart, today, cal);
        if (!StartsBefore(w.PlanStart, earliest, cal)) return new Expected(w.PlanStart, w.PlanEnd, startLate, null);
        var (ns, ne) = Place(earliest, days, cal);
        return new Expected(ns, ne, startLate, why);
    }

    // 재계획으로 옮길 작업: 밀기 대상(미착수·단계 미완료)인데 예상 일정이 목표 일정과 다른 것. 예상은 목표보다 앞서지 않는다
    public record ReplanMove(WorkItem Work, DateOnly OldStart, DateOnly OldEnd, DateOnly NewStart, DateOnly NewEnd, bool StartLate, WorkItem? Cause);

    public static List<ReplanMove> ReplanMoves(Project p, WorkCalendar cal, DateOnly today, IReadOnlyDictionary<WorkItem, Expected>? expected = null)
    {
        expected ??= ForwardPass(p, cal, today);
        var moves = new List<ReplanMove>();
        foreach (var s in Ordered(p))
            foreach (var w in s.Works.OrderBy(w => w.PlanStart).ThenBy(w => w.Id))
            {
                if (!IsMovable(w, s) || !expected.TryGetValue(w, out var e)) continue;
                if (e.Start == w.PlanStart && e.End == w.PlanEnd) continue;
                moves.Add(new ReplanMove(w, w.PlanStart, w.PlanEnd, e.Start, e.End, e.StartLate, e.Cause));
            }
        return moves;
    }

    // from 에서 의존 관계를 따라가면 to 에 닿는가 (새 관계가 순환을 만드는지 검사)
    public static bool Reaches(IEnumerable<(int From, int To)> links, int from, int to)
    {
        var next = links.GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.Select(l => l.To).ToList());
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur == to) return true;
            if (!seen.Add(cur) || !next.TryGetValue(cur, out var list)) continue;
            foreach (var n in list) stack.Push(n);
        }
        return false;
    }

    // ── 날짜 범위 ───────────────────────────────────────────────────────

    // 오타(2620년, 9999-12-31 등) 하나가 근무일 계산·간트 그리기를 멈추게 하지 않도록 받는 범위를 정한다
    public static readonly DateOnly MinDate = new(2000, 1, 1);
    public static readonly DateOnly MaxDate = new(2099, 12, 31);
    public const int YearsBeforeStart = 1;          // 일정은 과제 착수일 1년 전부터
    public const int YearsAfterStart = 10;          // 착수일 10년 뒤까지
    public const int StartYearsFromToday = 10;      // 착수일 자체는 오늘 기준 앞뒤 10년

    // 단계·작업 날짜가 받아들여지는 범위 (절대 범위 ∩ 착수일 −1년 ~ +10년)
    public static (DateOnly Min, DateOnly Max) DateRange(DateOnly start)
    {
        var anchor = Clamp(start, MinDate, MaxDate);    // 범위 밖 옛 데이터의 착수일이어도 AddYears 가 넘치지 않게
        return (Clamp(anchor.AddYears(-YearsBeforeStart), MinDate, MaxDate), Clamp(anchor.AddYears(YearsAfterStart), MinDate, MaxDate));
    }

    public static (DateOnly Min, DateOnly Max) StartDateRange(DateOnly today)
    {
        var anchor = Clamp(today, MinDate, MaxDate);
        return (Clamp(anchor.AddYears(-StartYearsFromToday), MinDate, MaxDate), Clamp(anchor.AddYears(StartYearsFromToday), MinDate, MaxDate));
    }

    // 과제 일정 날짜 검사 (null 은 통과)
    public static void ValidateDate(DateOnly? date, DateOnly start, string label, string field)
    {
        if (date == null) return;
        var (min, max) = DateRange(start);
        if (date.Value < min || date.Value > max)
            throw new RuleException($"{label}은(는) {min:yyyy-MM-dd} ~ {max:yyyy-MM-dd} 사이로 입력. (착수일 기준 {YearsBeforeStart}년 전 ~ {YearsAfterStart}년 뒤)", field);
    }

    // 과제 착수일 검사 (등록·수정·복제)
    public static void ValidateStartDate(DateOnly date, DateOnly today, string field = "startDate")
    {
        var (min, max) = StartDateRange(today);
        if (date < min || date > max)
            throw new RuleException($"착수일은 {min:yyyy-MM-dd} ~ {max:yyyy-MM-dd} 사이로 입력", field);
    }

    // 과제의 날짜 중 착수일 start 기준 범위를 벗어난 첫 번째 (착수일을 옮기거나 복제할 때 기존 일정이 범위 밖으로 밀려나는지 본다)
    public static DateOnly? FirstOutOfRange(Project p, DateOnly start)
    {
        var (min, max) = DateRange(start);
        foreach (var s in p.Stages)
        {
            foreach (var d in new[] { s.TargetDate, s.CompletedDate })
                if (d != null && (d.Value < min || d.Value > max)) return d;
            foreach (var w in s.Works)
                foreach (var d in new DateOnly?[] { w.PlanStart, w.PlanEnd, w.ActualStart, w.ActualEnd })
                    if (d != null && (d.Value < min || d.Value > max)) return d;
        }
        return null;
    }

    private static DateOnly Clamp(DateOnly d, DateOnly min, DateOnly max) => d < min ? min : d > max ? max : d;

    public static void ValidateProgress(int progress)
    {
        if (progress < 0 || progress > 100 || progress % ProgressStep != 0)
            throw new RuleException("진행률은 0~100 사이 5 단위로 입력", "progress");
    }

    // ── 화면·내보내기가 함께 쓰는 표시 규칙 ─────────────────────────────
    // 대시보드·목록·내 할 일·상세·Excel 이 같은 값을 보이도록 여기 한 곳에서 정한다(화면은 서버가 채운 값만 그린다)

    // '임박': 목표일까지 남은 날이 이 일수 이하(오늘 포함)
    public const int SoonDays = 7;

    public static int DaysLeft(DateOnly date, DateOnly today) => date.DayNumber - today.DayNumber;

    public static bool IsSoon(int daysLeft) => daysLeft >= 0 && daysLeft <= SoonDays;

    // 과제를 끝낸 날: 모든 단계를 완료했으면 가장 늦은 단계 완료일 (대시보드 '올해 완료'와 목록의 완료 연도 조건이 같은 판정을 쓴다)
    public static DateOnly? CompletedOn(Project p) =>
        AllStagesDone(p) ? p.Stages.Max(s => s.CompletedDate!.Value) : null;

    // 과제 종료일(Project.ClosedOn에 저장하는 값): 완료면 마지막 단계 완료일, 중단이면 중단 처리일 — 이미 적힌 값을 지키고
    // 없으면 오늘(중단으로 바꾼 날). 진행·보류는 없다. 상태가 바뀌거나 완료 과제의 단계 완료일이 바뀔 때마다 다시 계산한다
    public static DateOnly? ClosedOn(Project p, DateOnly today) => p.State switch
    {
        ProjectState.Done => CompletedOn(p),
        ProjectState.Dropped => p.ClosedOn ?? today,
        _ => null,
    };

    // 연도 조건(목록의 완료·중단 탭, 리드타임)의 날짜 범위 — DB 에서 ClosedOn 을 범위 비교로 거르기 위해(두 DB 에서 같게 번역된다).
    // 주소에 아무 숫자나 올 수 있으므로 DateOnly 가 받는 범위로 묶는다(벗어난 해는 해당 과제가 없어 빈 목록이 된다 — 500 대신)
    public static (DateOnly From, DateOnly To) YearRange(int year)
    {
        year = Math.Clamp(year, 1, 9999);
        return (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
    }

    // 화면에서 고를 수 있는 연도 범위(목록의 연도 고르기·리드타임). 밖의 값은 주소를 잘못 친 것으로 보고 무시한다
    public static bool IsPickableYear(int year) => year is >= 2000 and <= 2099;

    // 미완료 단계 중 목표일이 오늘부터 days 일 안(오늘 포함)인 것이 있는가 (대시보드 'n일 내 목표'·다가오는 일정과 목록의 조건)
    public static bool HasStageDueWithin(Project p, DateOnly today, int days) =>
        p.Stages.Any(s => s.CompletedDate == null && s.TargetDate != null && DaysLeft(s.TargetDate.Value, today) is var d && d >= 0 && d <= days);

    // 미완료 단계의 목표일이 지남
    public static bool IsLate(Stage s, DateOnly today) => s.CompletedDate == null && s.TargetDate != null && s.TargetDate.Value < today;

    // 단계를 목표일보다 늦게 완료함 (간트의 '목표 초과 완료' 막대·Excel 간트 색)
    public static bool IsDoneLate(Stage s) => s.CompletedDate != null && s.TargetDate != null && s.CompletedDate.Value > s.TargetDate.Value;

    // 작업 목표 종료의 계획 일정 대비 (밀리면 양수). 계획 일정이 없으면 null
    public static int? SlipDays(WorkItem w) => SlipDays(w.PlanEnd, w.BaselineEnd);

    // 지연 작업이 목표 종료를 넘긴 달력 일수 (지연이 아니면 0)
    public static int LateDays(WorkItem w, Stage? stage, DateOnly today)
    {
        var late = stage == null ? IsLate(w, today) : IsLate(w, stage, today);
        return late ? today.DayNumber - w.PlanEnd.DayNumber : 0;
    }

    // ── 접속자의 '오늘' ─────────────────────────────────────────────────
    // 지연 판정의 '오늘'은 한국 날짜(규칙 8)지만, 실적 날짜의 기본값('오늘 시작'·진행률만 올린 작업의 실적 시작)은
    // 접속한 PC 의 날짜를 쓴다 — 해외 법인에서 저녁에 누르면 한국은 이미 다음 날이라 하루 뒤 날짜가 기록되기 때문이다.
    // PC 시계가 틀린 경우를 막으려고 한국 날짜 ±ClientDayWindow 일 안일 때만 받는다(시간대 차이는 하루를 넘지 않는다)
    public const int ClientDayWindow = 1;

    public static DateOnly UserToday(DateOnly? clientToday, DateOnly today) =>
        clientToday is { } c && Math.Abs(c.DayNumber - today.DayNumber) <= ClientDayWindow ? c : today;

    // ── 삭제 권한 ───────────────────────────────────────────────────────
    // 서비스의 검사와 화면의 단추 표시가 같은 판정을 쓰도록 둔다 (권한 없는 사람에게 누르면 거절당할 단추를 보이지 않게)
    // 과제 삭제(휴지통)는 관리자만. 담당자·등록자가 진행하지 않을 과제는 '중단' 상태로 바꾼다 —
    // 중단은 기록(목록·보고·이력)에 남아 왜 접었는지 추적되지만, 삭제는 모든 화면에서 빠지기 때문이다.
    // 과제·사용자 인자는 판정을 다시 넓힐 때를 위해 남겨 둔다
    public static bool CanDeleteProject(Project p, int? userId, bool isAdmin) => isAdmin;

    public static bool CanDeleteAttachment(Attachment a, int? projectOwnerId, int? userId, bool isAdmin) =>
        isAdmin || (userId != null && (a.UploadedById == userId || projectOwnerId == userId));

    // 계획 일정 다시 확정: 계획 일정 대비 밀린 기록을 0 으로 되돌리므로 과제 담당자·관리자만 (처음 확정은 누구나)
    public static bool CanRebaseline(Project p, int? userId, bool isAdmin) => isAdmin || (userId != null && p.OwnerId == userId);

    // ── 단계 일정 계획: 목표일 초안·근무일 간격 ─────────────────────────
    // 기본 기간(StageTemplate.DefaultWorkDays)·초안·간격·리드타임 힌트가 모두 같은 거리를 쓴다:
    // "앞 단계 목표일(첫 단계는 착수일)부터 이 단계 목표일까지의 근무일 거리(WorkCalendar.Distance)".
    // 그래서 초안을 그대로 두면 단계 일정 표의 간격이 기본 기간과 같고, 과거 리드타임 평균을 기본 기간에 그대로 옮겨 쓸 수 있다

    public const int MaxDefaultWorkDays = 999;

    public static void ValidateDefaultWorkDays(int? days)
    {
        if (days is int d && (d < 0 || d > MaxDefaultWorkDays))
            throw new RuleException($"기본 기간은 0~{MaxDefaultWorkDays} 근무일로 입력. 정하지 않으려면 비워 둠", "defaultWorkDays");
    }

    // 단계 목표일 초안 (단계 순서대로). 앞 단계 목표일(첫 단계는 착수일)에서 근무일 기본 기간만큼 뒤로 잡는다.
    // 기본 기간이 없는 단계는 비우고, 그다음 단계는 앞에서 정해진 마지막 목표일(없으면 착수일)부터 센다 — 간트의 목표 막대와 같은 기준.
    // fixedAt(순서 위치 → 날짜)에 있는 단계는 사람이 정한 값(빈 값 포함)을 그대로 두고 그 뒤 단계만 거기서 이어 센다.
    // parallel(순서 위치별 동시 진행 표시, 규칙 23): 동시 진행 단계는 앞 단계가 아니라 그 묶음의 기준일(묶음 첫 단계가 센 기준일)에서 세고,
    // 묶음 뒤의 단계는 묶음에서 가장 늦은 목표일부터 센다.
    // 초안은 제안일 뿐이다 — 저장은 사람이 확인하고 고친 뒤에 한다(규칙 1)
    public static List<DateOnly?> DraftTargets(DateOnly start, IReadOnlyList<int?> workDays, WorkCalendar cal,
                                               IReadOnlyDictionary<int, DateOnly?>? fixedAt = null, IReadOnlyList<bool>? parallel = null)
    {
        var result = new List<DateOnly?>(workDays.Count);
        var anchors = new Anchors(start);
        for (var i = 0; i < workDays.Count; i++)
        {
            var basis = anchors.Basis(parallel, i);
            DateOnly? target = fixedAt != null && fixedAt.TryGetValue(i, out var kept) ? kept
                : workDays[i] is int days ? cal.AddWorkingDays(basis, Math.Clamp(days, 0, MaxDefaultWorkDays))
                : null;
            result.Add(target);
            anchors.Advance(parallel, i, target);
        }
        return result;
    }

    public static List<DateOnly?> DraftTargets(DateOnly start, IEnumerable<StageTemplate> templates, WorkCalendar cal)
    {
        var ordered = templates.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        return DraftTargets(start, ordered.Select(t => t.DefaultWorkDays).ToList(), cal, null, ordered.Select(t => t.Parallel).ToList());
    }

    // 단계 순서대로 기준일을 따라가는 도우미. 기준일 = 앞에서 정해진 마지막 목표일(첫 단계는 착수일).
    // 동시 진행 단계는 묶음의 기준일(GroupBasis)을 쓰고, 묶음을 지나면 묶음에서 가장 늦은 목표일이 다음 기준일이 된다
    private sealed class Anchors
    {
        private readonly DateOnly _start;
        private DateOnly? _anchor;       // 다음 순차 단계의 기준이 되는 목표일 (없으면 착수일)
        private DateOnly? _groupBasis;   // 지금 묶음의 기준이 되는 목표일 (없으면 착수일)

        public Anchors(DateOnly start) => _start = start;

        private static bool IsParallel(IReadOnlyList<bool>? parallel, int i) => parallel != null && i > 0 && i < parallel.Count && parallel[i];

        // 순서 위치 i 의 기준일. 앞 단계 목표일에서 비롯했으면 FromTarget — 템플릿 작업의 단계 시작은 그 다음 근무일이다
        public DateOnly Basis(IReadOnlyList<bool>? parallel, int i, out bool fromTarget)
        {
            if (!IsParallel(parallel, i)) _groupBasis = _anchor;
            fromTarget = _groupBasis != null;
            return _groupBasis ?? _start;
        }

        public DateOnly Basis(IReadOnlyList<bool>? parallel, int i) => Basis(parallel, i, out _);

        public void Advance(IReadOnlyList<bool>? parallel, int i, DateOnly? target)
        {
            if (target == null) return;
            // 순차 단계는 그 목표일이 다음 기준(앞 단계보다 이르게 잡혀도 그대로 — 간격을 음수로 보여 준다), 동시 진행 단계는 묶음에서 가장 늦은 날
            _anchor = IsParallel(parallel, i) && _anchor is DateOnly a && target.Value < a ? a : target.Value;
        }
    }

    // 단계 목표일 사이의 근무일 간격 (단계 순서대로). 앞에서 정해진 마지막 목표일(첫 단계는 착수일)부터 이 단계 목표일까지.
    // 동시 진행 단계는 묶음의 기준일부터(규칙 23). 목표일이 없으면 null, 앞 단계보다 이르면 음수(순서가 뒤바뀐 일정 — 화면이 경고한다)
    public static List<int?> TargetGaps(DateOnly start, IReadOnlyList<DateOnly?> targets, WorkCalendar cal, IReadOnlyList<bool>? parallel = null)
    {
        var result = new List<int?>(targets.Count);
        var anchors = new Anchors(start);
        for (var i = 0; i < targets.Count; i++)
        {
            var basis = anchors.Basis(parallel, i);
            result.Add(targets[i] == null ? null : cal.Distance(basis, targets[i]!.Value));
            anchors.Advance(parallel, i, targets[i]);
        }
        return result;
    }

    // ── 과제 간 단계 의존 (StageLink) ─────────────────────────────────
    // 자동으로 밀지 않고 위반만 계산한다 — 다른 과제 담당자의 일정을 몰래 바꾸지 않기 위해서다(규칙 11)

    // 후행 단계 목표일이 지켜야 할 가장 이른 날: 선행 단계 완료일(없으면 목표일) 다음 근무일 + 간격. 선행 날짜가 없으면 null
    public static DateOnly? StageLinkEarliest(StageLink link, Stage predecessor, WorkCalendar cal)
    {
        var basis = predecessor.CompletedDate ?? predecessor.TargetDate;
        return basis == null ? null : cal.EarliestStartAfter(basis.Value, link.LagDays);
    }

    // 후행 단계(미완료)의 목표일이 선행 단계가 허용하는 날보다 이른가. 어느 쪽이든 날짜가 없으면 판정하지 않는다
    public static bool StageLinkViolated(StageLink link, Stage predecessor, Stage successor, WorkCalendar cal) =>
        successor.CompletedDate == null && successor.TargetDate != null
        && StageLinkEarliest(link, predecessor, cal) is { } earliest && successor.TargetDate.Value < earliest;

    // ── 협업: 새 활동·댓글 수정 ──────────────────────────────────────────
    // 목록의 '새 활동 n', 상세의 '여기부터 새 활동' 구분선, 내 할 일의 '새 소식'이 모두 같은 기준을 쓴다

    // 새 활동을 세는 기간의 상한(일). 오래 안 본 과제가 수백 건으로 보이지 않게, 처음 보는 과제는 이 기간만 센다
    public const int NewActivityDays = 7;

    // 이 시각보다 뒤에 남은 활동이 '새 활동'이다: 마지막으로 본 시각, 그것이 없거나 상한보다 오래됐으면 상한
    public static DateTime NewSince(DateTime? lastSeen, DateTime utcNow)
    {
        var floor = utcNow.AddDays(-NewActivityDays);
        return lastSeen is { } seen && seen > floor ? seen : floor;
    }

    // 다른 사람이 since 뒤에 남긴 활동 (내가 남긴 것은 새 소식이 아니다). 댓글 수정·삭제 기록은 그 댓글로 보이므로 따로 세지 않는다.
    // 지운 댓글도 새 활동이 아니다 — 볼 내용이 없는데 '새'로 부르면 목록·상세·내 할 일이 서로 달라진다(세 곳이 이 기준을 같이 쓴다)
    public static bool IsNewActivity(ActivityType type, int authorId, DateTime at, int userId, DateTime since, bool deleted) =>
        type != ActivityType.CommentChanged && !deleted && authorId != userId && at > since;

    // 댓글은 작성자만, 남긴 뒤 editHours 시간 안에, 지우지 않은 것만 고치거나 지울 수 있다(0 이면 막는다)
    public static bool CanEditComment(int authorId, DateTime at, DateTime? deletedAt, int userId, DateTime utcNow, int editHours) =>
        authorId == userId && deletedAt == null && editHours > 0 && utcNow - at <= TimeSpan.FromHours(editHours);

    // ── 보고 기준일(asOf) 판정 — 지난 주 보고 ─────────────────────────
    // 지난 주 보고를 다시 열면 그 주 마지막 날(asOf) 기준으로 지연을 센다. asOf 뒤에 기록된 실적(단계 완료일·작업 실적 종료)은
    // 그때 아직 없던 것으로 본다. 목표일은 지금 값이다 — 목표일 변경 이력을 거슬러 계산하지 않는다(근본 해결은 일별 스냅샷).
    // asOf 가 오늘 이후면 지금 판정(DelayDays·IsLate)과 같다

    // asOf 에 이미 끝나 있던 실적인가 (오늘 기준이면 기록된 실적은 모두 끝난 것)
    public static bool DoneBy(DateOnly? date, DateOnly asOf, DateOnly today) => date != null && (asOf >= today || date.Value <= asOf);

    // asOf 에 진행 중이던 과제: 지금 진행 중이거나, 지금은 완료지만 asOf 뒤에 마지막 단계를 끝낸 과제. 보류·중단은 언제 바뀌었는지 몰라 지금 상태로 본다
    public static bool ActiveAsOf(Project p, DateOnly asOf, DateOnly today) =>
        p.State == ProjectState.Active
        || (p.State == ProjectState.Done && p.Stages.Any(s => !DoneBy(s.CompletedDate, asOf, today)));

    // asOf 기준 단계 지연 일수 (지연이 아니면 0)
    public static int StageLateDaysAsOf(Stage s, DateOnly asOf, DateOnly today) =>
        !DoneBy(s.CompletedDate, asOf, today) && s.TargetDate != null && s.TargetDate.Value < asOf ? asOf.DayNumber - s.TargetDate.Value.DayNumber : 0;

    // asOf 기준 작업 지연 일수. 그때 단계가 이미 완료돼 있었으면 단계와 함께 끝난 것으로 본다(IsOpen 과 같은 기준)
    public static int WorkLateDaysAsOf(WorkItem w, Stage s, DateOnly asOf, DateOnly today) =>
        !DoneBy(w.ActualEnd, asOf, today) && !DoneBy(s.CompletedDate, asOf, today) && w.PlanEnd < asOf ? asOf.DayNumber - w.PlanEnd.DayNumber : 0;

    // asOf 기준 과제 지연 일수 (DelayDays 와 같은 규칙 — 가장 오래 밀린 미완료 단계)
    public static int DelayDaysAsOf(Project p, DateOnly asOf, DateOnly today)
    {
        if (!ActiveAsOf(p, asOf, today)) return 0;
        var max = 0;
        foreach (var s in p.Stages) max = Math.Max(max, StageLateDaysAsOf(s, asOf, today));
        return max;
    }

    // ── 공휴일 변경 영향 ────────────────────────────────────────────────
    // 공휴일을 더하거나 빼면 근무일 기간·지연 일수가 바뀌고, 선행 종료 다음 날을 공휴일로 넣으면 후행이 곧바로 선행 관계를 어긴다.
    // 관리 화면이 저장 응답으로 알리도록 과제 하나의 영향을 센다(자동으로 밀지는 않는다 — 규칙 11).
    // Touched: 바뀐 날이 미완료 단계 목표일이거나 열린 작업의 목표 기간 안에 있다. NewViolations: before 달력에서는 지키던 선행 관계를
    // after 달력에서 어기게 되는 밀기 대상 작업 수(작업마다 한 번)
    public static (bool Touched, int NewViolations) HolidayImpact(Project p, IReadOnlyCollection<DateOnly> changed, WorkCalendar before, WorkCalendar after)
    {
        var touched = p.Stages.Any(s => s.CompletedDate == null
            && ((s.TargetDate is { } t && changed.Contains(t))
                || s.Works.Any(w => IsOpen(w, s) && changed.Any(d => d >= w.PlanStart && d <= w.PlanEnd))));
        var byId = new Dictionary<int, (WorkItem Work, Stage Stage)>();
        foreach (var s in p.Stages)
            foreach (var w in s.Works) byId[w.Id] = (w, s);
        var violated = new HashSet<int>();
        foreach (var l in p.Links)
        {
            if (!byId.TryGetValue(l.PredecessorId, out var pred) || !byId.TryGetValue(l.SuccessorId, out var succ)) continue;
            if (!IsMovable(succ.Work, succ.Stage)) continue;
            if (Violates(l, pred.Work, succ.Work, after) && !Violates(l, pred.Work, succ.Work, before)) violated.Add(succ.Work.Id);
        }
        return (touched, violated.Count);
    }

    // ── 일정 변경 횟수 ──────────────────────────────────────────────────
    // 일정 변경은 '결정' 단위로 센다. 연쇄 이동·선행 연동은 한 번의 결정으로 여러 행(같은 BatchId)을 남기므로
    // 행 수로 세면 부풀려진다 — 묶음 없는 행은 하나씩, 묶음은 하나로 센다 (주간 보고·상세·Excel·PDF 공용)
    public static int DecisionCount(IEnumerable<Guid?> batchIds)
    {
        var count = 0;
        var seen = new HashSet<Guid>();
        foreach (var b in batchIds)
            if (b == null || seen.Add(b.Value)) count++;
        return count;
    }

    // ── 지연 위험·정체 (조기 경보) ──────────────────────────────────────
    // '지연'은 목표일이 지난 단계만 센다. 그 전에 보이는 신호(예상 초과·기한 지난 작업·계획 일정 대비 밀림·과제 간 연결 위반)를
    // 대시보드·목록·주간 보고가 같은 판정으로 보이도록 여기서 이유 목록으로 만든다

    // 계획 일정 대비 목표 종료가 이 일수 이상 밀리면 위험 이유로 본다
    public const int RiskSlipDays = 5;
    // 진행 과제가 이 일수 넘게 아무 변경(작업·단계·댓글·첨부 — 모두 UpdatedAt 을 갱신한다)이 없으면 정체
    public const int StaleDays = 14;

    // Kind: forecast(단계 예상 종료가 목표일을 넘음 — Days = 가장 큰 초과 일수), lateWorks(기한 지난 미완료 작업 — Count),
    // slip(계획 일정 대비 목표 종료 밀림 — Days), links(과제 간 단계 연결 위반 — Count). Text 는 화면에 그대로 쓰는 한 줄
    public record RiskReason(string Kind, int Value, string Text);

    // 진행 과제의 위험 이유. expected: 전진 계산(ForwardPass) 결과 — 주면 작업 의존이 전파된 예상 종료로, 없으면 작업별 간단한 계산으로 본다.
    // linkViolations: 위반한 과제 간 연결 수(연결을 읽지 않은 경로는 null — 이유에서 빠진다)
    public static List<RiskReason> RiskReasons(Project p, DateOnly today, IReadOnlyDictionary<WorkItem, Expected>? expected = null, int? linkViolations = null)
    {
        var list = new List<RiskReason>();
        if (p.State != ProjectState.Active) return list;

        Stage? worst = null;
        var over = 0;
        var lateWorks = 0;
        foreach (var s in Ordered(p))
        {
            if (s.CompletedDate != null) continue;
            var d = ForecastOverDays(s, today, expected);
            if (d > over) { over = d; worst = s; }
            lateWorks += s.Works.Count(w => IsLate(w, s, today));
        }
        if (over > 0) list.Add(new RiskReason("forecast", over, $"'{worst!.Name}' 예상 종료가 목표일보다 {over}일 늦음"));
        if (lateWorks > 0) list.Add(new RiskReason("lateWorks", lateWorks, $"기한 지난 작업 {lateWorks}건"));
        if (EndTarget(p) is { } end && BaselineEnd(p) is { } baseEnd && end.DayNumber - baseEnd.DayNumber is var slip && slip >= RiskSlipDays)
            list.Add(new RiskReason("slip", slip, $"계획 일정보다 목표 종료 {slip}일 밀림"));
        if (linkViolations is > 0)
            list.Add(new RiskReason("links", linkViolations.Value, $"다른 과제 단계 연결 위반 {linkViolations}건"));
        return list;
    }

    // 예상 지연 일수(주간 보고·간트의 '예상 지연 +n일'): 단계 예상 종료가 목표일을 넘는 가장 큰 일수. 다른 이유만 있으면 0
    public static int RiskDays(IEnumerable<RiskReason> reasons) =>
        reasons.Where(r => r.Kind == "forecast").Select(r => r.Value).DefaultIfEmpty(0).Max();

    // 지연 위험 과제: 아직 지연(목표일 지난 단계)은 아니지만 이유가 있는 진행 과제. 지연 과제는 '지연'으로 따로 센다
    public static bool AtRisk(int delayDays, IReadOnlyCollection<RiskReason> reasons) => delayDays == 0 && reasons.Count > 0;

    // 정체: 진행 과제인데 마지막 변경이 StaleDays 일 넘게 지남
    public static bool IsStale(ProjectState state, DateTime updatedAtUtc, DateTime utcNow) =>
        state == ProjectState.Active && utcNow - updatedAtUtc > TimeSpan.FromDays(StaleDays);

    // ── 작업 진행률·실적 (작업 시트·내 할 일 빠른 갱신 공용) ────────────
    // 같은 입력이 어느 화면에서 왔든 같은 값이 저장되도록 한 곳에 둔다:
    // 실적 종료가 있으면 진행률 100%, 진행률만 올렸으면(실적 시작 없음) 접속자의 오늘 시작한 것으로 본다(UserToday)
    public static void ValidateActuals(DateOnly? actualStart, DateOnly? actualEnd, int progress)
    {
        if (actualEnd != null && actualStart == null)
            throw new RuleException("실적 종료일을 넣으려면 실적 시작일도 입력", "actualStart");
        if (actualStart != null && actualEnd != null && actualStart.Value > actualEnd.Value)
            throw new RuleException("실적 시작일이 종료일보다 늦음", "actualStart");
        ValidateProgress(progress);
    }

    public static (int Progress, DateOnly? ActualStart) WorkActuals(int progress, DateOnly? actualStart, DateOnly? actualEnd, DateOnly? clientToday, DateOnly today)
    {
        if (actualEnd != null) return (100, actualStart);
        if (progress > 0 && actualStart == null) return (progress, UserToday(clientToday, today));
        return (progress, actualStart);
    }

    // ── 유형 템플릿 작업 (과제 등록 때 단계마다 만드는 작업) ──────────────
    // 단계 시작 기준일은 목표일 초안(DraftTargets)과 같은 기준을 쓴다: 첫 단계는 착수일, 이후 단계는 앞에서 정해진 마지막 목표일의
    // 다음 근무일(그 단계 기간은 앞 단계 목표일 뒤부터 이 단계 목표일까지). 앞 단계에 목표일이 하나도 없으면 착수일이다

    public const int MaxTemplateOffset = 999;
    public const int MaxTemplateDuration = 999;

    public static void ValidateTemplateWork(int offsetWorkDays, int durationWorkDays)
    {
        if (offsetWorkDays < 0 || offsetWorkDays > MaxTemplateOffset)
            throw new RuleException($"시작(단계 시작부터)은 0~{MaxTemplateOffset} 근무일로 입력", "offsetWorkDays");
        if (durationWorkDays < 1 || durationWorkDays > MaxTemplateDuration)
            throw new RuleException($"기간은 1~{MaxTemplateDuration} 근무일로 입력", "durationWorkDays");
    }

    // 단계마다 시작 기준일(근무일). targets: 단계 순서대로의 목표일(등록할 때 정한 값, 없으면 초안 — 비어 있을 수 있다).
    // parallel: 동시 진행 단계는 묶음의 첫 단계와 같은 날 시작하고, 묶음 뒤의 단계는 묶음에서 가장 늦은 목표일 다음 근무일에 시작한다(규칙 23)
    public static List<DateOnly> StageStarts(DateOnly start, IReadOnlyList<DateOnly?> targets, WorkCalendar cal, IReadOnlyList<bool>? parallel = null)
    {
        var result = new List<DateOnly>(targets.Count);
        var anchors = new Anchors(start);
        for (var i = 0; i < targets.Count; i++)
        {
            var basis = anchors.Basis(parallel, i, out var fromTarget);
            result.Add(fromTarget ? cal.EarliestStartAfter(basis, 0) : cal.NextWorkingDay(basis));
            anchors.Advance(parallel, i, targets[i]);
        }
        return result;
    }

    // 템플릿 작업 하나의 일정: 단계 시작 기준일에서 offset 근무일 뒤에 시작해 duration 근무일
    public static (DateOnly Start, DateOnly End) PlaceTemplateWork(DateOnly stageStart, int offsetWorkDays, int durationWorkDays, WorkCalendar cal) =>
        Place(cal.AddWorkingDays(cal.NextWorkingDay(stageStart), Math.Clamp(offsetWorkDays, 0, MaxTemplateOffset)),
              Math.Clamp(durationWorkDays, 1, MaxTemplateDuration), cal);

    // ── 분석: 스냅샷 대상·조직 범위·진척 증감·일정 변경 밀림·단계 체류·부하 (S10) ──────────

    // 그날 스냅샷에 남길 과제: 휴지통이 아닌 진행·보류 과제와 그날 모든 단계를 끝낸 완료 과제. 중단은 남기지 않는다
    public static bool InSnapshot(Project p, DateOnly date) =>
        p.DeletedAt == null
        && (p.State is ProjectState.Active or ProjectState.Hold || (p.State == ProjectState.Done && CompletedOn(p) == date));

    // 조직 범위: 그 조직이거나 그 아래 파트(조직은 그룹 → 파트 두 단계). 과제는 담당자의 소속으로 본다
    public static bool InOrg(int? unitId, int? parentId, int orgId) => unitId == orgId || (unitId != null && parentId == orgId);

    public static bool InOrg(OrgUnit? unit, int orgId) => unit != null && InOrg(unit.Id, unit.ParentId, orgId);

    // 과제 진척 증감(%p): 진행률 변경(이전·새 값)을 과제 진행률 계산(단계 평균의 평균 — ProjectProgress)의 비중으로 환산해 더한다.
    // 작업 하나의 d%p 는 단계 진행률을 d/작업 수, 과제 진행률을 그 값/단계 수만큼 움직인다. 지금 구조(단계·작업 수)로 환산하고,
    // 지금은 없는 작업·단계의 변경은 뺀다. 단계 완료(→ 100)와 완료 취소(100 →)는 단계 진행률 변경(stageChanges)으로 따로 들어온다 —
    // 작업이 없거나 작업을 닫지 않고 완료한 단계도 센다. 단계 완료로 닫은 작업과 완료된 단계 안의 작업 변경은 진행률 값을 남기지 않아 두 번 세지 않는다
    public static int ProgressGain(Project p, IEnumerable<(int WorkId, int Old, int New)> changes,
        IEnumerable<(int StageId, int Old, int New)>? stageChanges = null)
    {
        if (p.Stages.Count == 0) return 0;
        var stageOf = new Dictionary<int, Stage>();
        foreach (var s in p.Stages)
            foreach (var w in s.Works) stageOf[w.Id] = s;
        double sum = 0;
        foreach (var (workId, old, @new) in changes)
            if (stageOf.TryGetValue(workId, out var s) && s.Works.Count > 0)
                sum += (@new - old) / (double)s.Works.Count / p.Stages.Count;
        var stageIds = p.Stages.Select(s => s.Id).ToHashSet();
        foreach (var (stageId, old, @new) in stageChanges ?? Enumerable.Empty<(int, int, int)>())
            if (stageIds.Contains(stageId))
                sum += (@new - old) / (double)p.Stages.Count;
        return (int)Math.Round(sum, MidpointRounding.AwayFromZero);
    }

    // 일정 변경 값('yyyy-MM-dd' 또는 작업 일정 'yyyy-MM-dd~yyyy-MM-dd')의 기준일 — 작업은 종료일. '미정'·알 수 없는 값은 null
    public static DateOnly? ScheduleValueEnd(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var part = value.Contains('~') ? value[(value.LastIndexOf('~') + 1)..] : value;
        return DateOnly.TryParseExact(part.Trim(), "yyyy-MM-dd", out var d) ? d : null;
    }

    // 일정 변경 한 건이 밀어낸 달력 일수(새 − 이전, 당기면 음수). 처음 정하거나 지운 값('미정')은 셀 수 없어 null
    public static int? ScheduleSlip(string? oldValue, string? newValue) =>
        ScheduleValueEnd(oldValue) is DateOnly o && ScheduleValueEnd(newValue) is DateOnly n ? n.DayNumber - o.DayNumber : null;

    // 지금 단계에 들어온 날: 앞 단계 완료일 중 가장 늦은 날(첫 단계는 착수일) — 리드타임 표본(Reporting.LeadSamples)과 같은 기준점
    public static DateOnly StageEntered(Project p, Stage current)
    {
        var entered = p.StartDate;
        var ordered = Ordered(p).ToList();
        var at = ordered.FindIndex(s => ReferenceEquals(s, current));
        // 동시 진행 묶음은 같은 날 들어온다 — 묶음 첫 단계 앞까지만 본다(규칙 23)
        var stop = at < 0 ? ordered.Count : GroupStart(ParallelFlags(ordered), at);
        for (var i = 0; i < stop; i++)
            if (ordered[i].CompletedDate is DateOnly d && d > entered) entered = d;
        return entered;
    }

    // 진행 과제의 지금 단계 체류 근무일(들어온 날부터 오늘까지의 근무일 거리 — 리드타임 소요일과 같은 단위). 지금 단계가 없으면 null
    public static int? StageDwell(Project p, WorkCalendar cal, DateOnly today) =>
        p.State == ProjectState.Active && CurrentStage(p) is { } cur ? Math.Max(0, cal.Distance(StageEntered(p, cur), today)) : null;

    // 부하 가중치: 담당 1.0, 부담당 0.5
    public const double OwnerWeight = 1.0;
    public const double CoOwnerWeight = 0.5;

    // 부하 한 칸: 사람 × 주(월~일). Assigned = 그 주에 걸린 미완료 작업의 근무일 × 가중치 합, Available = 그 주 근무일 수(주말·공휴일 제외).
    // Ratio = Assigned / Available (근무일이 없는 주는 0). 100% 를 넘으면 과부하
    public record LoadCell(DateOnly Week, double Assigned, int Available)
    {
        public double Ratio => Available == 0 ? 0 : Assigned / Available;
        public bool Over => Ratio > 1.0 + 1e-9;
    }

    // 배정 하나: 사람, 가중치, 그 작업이 걸린 기간(예상 일정 — 늦어진 작업은 오늘 이후로 밀린 기간)
    public record LoadAssignment(int UserId, double Weight, DateOnly Start, DateOnly End);

    // 사람 × 주 부하. weekStart 는 첫 주의 월요일, weeks 주. 기간 중 근무일만 센다(WorkCalendar) — 공휴일이 낀 주는 가용일도 줄어든다
    public static Dictionary<int, List<LoadCell>> Load(IEnumerable<LoadAssignment> assignments, DateOnly weekStart, int weeks, WorkCalendar cal)
    {
        var avail = Enumerable.Range(0, weeks).Select(i => cal.WorkingDays(weekStart.AddDays(7 * i), weekStart.AddDays(7 * i + 6))).ToArray();
        var sums = new Dictionary<int, double[]>();
        var end = weekStart.AddDays(7 * weeks - 1);
        foreach (var a in assignments)
        {
            if (a.End < weekStart || a.Start > end || a.End < a.Start) continue;
            if (!sums.TryGetValue(a.UserId, out var row)) sums[a.UserId] = row = new double[weeks];
            for (var i = 0; i < weeks; i++)
            {
                var from = weekStart.AddDays(7 * i);
                var to = from.AddDays(6);
                var s = a.Start > from ? a.Start : from;
                var e = a.End < to ? a.End : to;
                if (e >= s) row[i] += cal.WorkingDays(s, e) * a.Weight;
            }
        }
        return sums.ToDictionary(kv => kv.Key,
            kv => kv.Value.Select((v, i) => new LoadCell(weekStart.AddDays(7 * i), Math.Round(v, 1), avail[i])).ToList());
    }

    // 과제의 부하 배정: 진행 과제의 열린 작업(IsOpen)마다 담당·부담당. 기간은 오늘 기준 예상 일정(ForwardPass)이다 —
    // 기한이 지난 미완료 작업은 오늘부터 남은 기간으로 잡혀 지난 주에 묻히지 않는다
    public static IEnumerable<LoadAssignment> LoadAssignments(Project p, WorkCalendar cal, DateOnly today,
        IReadOnlyDictionary<WorkItem, Expected>? expected = null)
    {
        if (p.State != ProjectState.Active) yield break;
        expected ??= ForwardPass(p, cal, today);
        foreach (var s in p.Stages)
            foreach (var w in s.Works.Where(w => IsOpen(w, s)))
            {
                var (start, end) = expected.TryGetValue(w, out var e) ? (e.Start, e.End) : (w.PlanStart, w.PlanEnd);
                if (start < today) start = today;           // 이미 지난 날의 몫은 다시 배정하지 않는다
                if (end < start) end = start;
                if (w.OwnerId is int o) yield return new LoadAssignment(o, OwnerWeight, start, end);
                if (w.CoOwnerId is int c && c != w.OwnerId) yield return new LoadAssignment(c, CoOwnerWeight, start, end);
            }
    }

    // 보고 기간 미달: 목표일(작업은 목표 종료일)이 기간 [from, to] 안이고 기준일까지 지났는데 끝나지 않았다(기준일 판정 — DoneBy).
    // 이번 기간(asOf = 오늘)이면 오늘이 목표인 것은 아직 미달이 아니다. 단계가 끝났으면 그 작업은 단계와 함께 끝난 것으로 본다(IsOpen 과 같은 기준)
    public static bool MissedIn(DateOnly? due, DateOnly? done, DateOnly? stageDone, DateOnly from, DateOnly to, DateOnly asOf, DateOnly today) =>
        due is DateOnly d && d >= from && d <= to && (asOf >= today ? d < today : d <= asOf)
        && !DoneBy(done, asOf, today) && !DoneBy(stageDone, asOf, today);

    // ── 사용자 정리·사용 현황 (S12b) ──

    // 사용 현황의 기준 기간(일): 최근 접속자·갱신 건수·조용한 진행 과제
    public const int UsageDays = 30;

    // 담당 이관 대상인 '진행 중' 과제: 진행·보류(아직 열린 과제 — 보류는 다시 시작한다). 완료·중단 과제의 담당은 기록으로 남긴다
    public static bool IsOpenProject(ProjectState state) => state is ProjectState.Active or ProjectState.Hold;

    // 조용한 과제: 마지막 변경(UpdatedAt)이 days 일 넘게 지남 (정체 IsStale 과 같은 셈, 기간만 다르다)
    public static bool IsQuiet(DateTime updatedAtUtc, DateTime utcNow, int days) => utcNow - updatedAtUtc > TimeSpan.FromDays(days);

    // 사용 현황(관리 > 사용 현황)이 세는 과제: 진행만. 보류 과제는 일부러 멈춘 것이라 '조용한 과제' 비율에 넣지 않는다.
    // 조직 줄과 사람 줄이 이 하나로 세야 두 숫자의 합이 맞는다
    public static bool IsUsageProject(ProjectState state) => state == ProjectState.Active;

    // 비율(%) — 분모가 0 이면 0
    public static int Percent(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(part * 100.0 / whole, MidpointRounding.AwayFromZero);

    // ── 임베드 화면(주간 업무 사이트에 넣는 간트·일정 표)의 상태 색 ──────────────
    // 색 구분은 네 가지뿐이다: 완료(초록)·진행 중(노랑)·지연(빨강)·예정(무색). 단계는 상태 그대로, 작업은 실적으로 본다
    public enum Tone { Planned, Current, Done, Late }

    public static Tone ToneOf(StageStatus s) => s switch
    {
        StageStatus.Done => Tone.Done,
        StageStatus.Late => Tone.Late,
        StageStatus.Current => Tone.Current,
        _ => Tone.Planned,
    };

    // 임베드 간트 막대 한 조각 (From~To 포함)
    public record BarPart(DateOnly From, DateOnly To, Tone Tone);

    // 막대를 '원래 목표 종료일까지'와 '그 뒤 늘어난 지연분'으로 나눈다. 목표까지는 진행 상태 색(완료 초록·진행 노랑·시작 전 무색),
    // 목표를 넘긴 부분은 빨강 — 늦게 끝난 것은 실제 끝난 날까지, 아직 안 끝났으면 오늘까지(IsLate 와 같이 목표일 다음 날부터 지연).
    // doneOn: 끝난 날(작업 실적 종료·단계 완료일, 완료로 함께 닫힌 작업은 단계 완료일), started: 시작했는지(시작 전이면 무색)
    public static List<BarPart> Bar(DateOnly planStart, DateOnly planEnd, DateOnly? doneOn, bool started, DateOnly today)
    {
        if (planEnd < planStart) planEnd = planStart;
        var tone = doneOn != null ? Tone.Done : started ? Tone.Current : Tone.Planned;
        var end = doneOn ?? (planEnd < today ? today : planEnd);
        if (end <= planEnd)
        {
            // 일찍 끝났으면 끝난 날까지만 칠한다 (시작 전에 끝났다고 적힌 어긋난 기록은 하루짜리로)
            return new() { new BarPart(planStart, end < planStart ? planStart : end, tone) };
        }
        return new() { new BarPart(planStart, planEnd, tone), new BarPart(planEnd.AddDays(1), end, Tone.Late) };
    }

    // ── 프로젝트(과제 묶음) ───────────────────────────────────────────────
    // 과제의 예상 종료: 완료 단계는 완료일, 미완료 단계는 목표일·작업 기준 예상 종료·(목표일이 지났으면) 오늘 중 가장 늦은 날.
    // 중단 과제는 프로젝트 일정에 넣지 않는다(null). 날짜가 하나도 없으면 null
    public static DateOnly? ExpectedEnd(ProjectView p, DateOnly today)
    {
        if (p.State == "dropped") return null;
        DateOnly? max = null;
        foreach (var s in p.Stages)
        {
            DateOnly? d = s.CompletedDate;
            if (d == null)
            {
                d = s.TargetDate;
                if (s.Forecast is { } f && (d == null || f > d)) d = f;
                if (s.TargetDate is { } t && t < today && today > d) d = today;
            }
            if (d != null && (max == null || d > max)) max = d;
        }
        return max;
    }

    // 완료 목표일 범위: 착수일 범위와 같은 폭(연도 오타를 잡는다)
    public static void ValidateGroupTarget(DateOnly date, DateOnly today)
    {
        var (min, max) = StartDateRange(today);
        if (date < min || date > max)
            throw new RuleException($"완료 목표일은 {min:yyyy-MM-dd} ~ {max:yyyy-MM-dd} 사이로 입력", "targetDate");
    }

    // 여유: 예상 종료에서 완료 목표일까지의 근무일 거리(앞서면 양수, 넘으면 음수). 어느 하나가 없으면 null
    public static int? GroupSlack(DateOnly? expected, DateOnly? target, WorkCalendar cal) =>
        expected is { } e && target is { } t ? cal.Distance(e, t) : null;

    // 프로젝트 진행률: 중단을 뺀 과제 진행률을 과제 기간(착수일 ~ 마지막 목표일, 달력 일수)으로 가중 평균한다 — 짧은 검토 과제와 긴 도입 과제를 같게 세지 않게
    public static int GroupProgress(IEnumerable<ProjectView> members)
    {
        double sum = 0, weight = 0;
        foreach (var p in members.Where(p => p.State != "dropped"))
        {
            var days = Math.Max(1, (p.EndTarget ?? p.StartDate).DayNumber - p.StartDate.DayNumber + 1);
            sum += p.Progress * (double)days;
            weight += days;
        }
        return weight == 0 ? 0 : (int)Math.Round(sum / weight);
    }
}
