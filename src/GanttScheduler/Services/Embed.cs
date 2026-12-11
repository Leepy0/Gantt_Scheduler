using GanttScheduler.Data;
using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 임베드 화면(/Embed/Gantt·/Embed/Schedule)을 다른 사내 사이트의 iframe 에 넣도록 허용할 출처.
// 기본은 모든 사이트(*) — 사내망 안에서만 열리는 읽기 전용 화면이라 사이트마다 관리자가 출처를 적는 수고를 없앴다.
// 출처를 적으면 그 사이트만, "self" 하나만 적으면 이 서버 자신만 넣을 수 있다. 다른 화면은 이 설정과 관계없다
public sealed class EmbedOptions
{
    // 이 서버 자신만 허용하는 값. 빈 배열은 설정 파일끼리 겹칠 때 앞의 값을 지우지 못하므로 따로 이름을 둔다
    public const string SelfOnly = "self";

    public IReadOnlyList<string> FrameAncestors { get; init; } = new[] { "*" };

    // CSP frame-ancestors 값. 출처는 "https://weekly.example.local" 처럼 scheme://host[:port], 또는 "*"(모두 허용)
    public string Csp => "frame-ancestors " + string.Join(' ', FrameAncestors.Prepend("'self'"));

    public static EmbedOptions From(IConfiguration cfg)
    {
        // 목록은 JSON 배열로도, 환경 변수 한 줄(쉼표·공백 구분)로도 받는다(Access:AllowedNetworks 와 같은 방식)
        var raw = cfg.GetSection("Embed:FrameAncestors");
        var items = raw.GetChildren().Select(c => c.Value ?? "").Append(raw.Value ?? "")
            .SelectMany(v => v.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (items.Count == 0) items.Add("*");
        if (items.Any(o => o is SelfOnly or "'self'"))
        {
            if (items.Count > 1)
                throw new InvalidOperationException($"Embed:FrameAncestors 의 \"{SelfOnly}\" 는 혼자 적어야 함(이 서버 자신만 허용). 다른 사이트도 허용하려면 그 출처만 입력");
            items.Clear();
        }
        foreach (var o in items)
            if (!IsOrigin(o))
                throw new InvalidOperationException($"Embed:FrameAncestors 의 '{o}' 는 출처 형식이 아님. 예: https://weekly.example.local, http://10.0.0.5:8080, *, {SelfOnly}");
        return new EmbedOptions { FrameAncestors = items };
    }

    // 헤더에 그대로 들어가므로 출처 모양만 받는다(따옴표·세미콜론으로 다른 지시문을 끼워 넣지 못하게)
    public static bool IsOrigin(string s)
    {
        if (s == "*") return true;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return false;
        if (u.Scheme is not ("http" or "https")) return false;
        // 경로·쿼리 없이 출처만 (끝의 / 하나는 봐준다)
        return u.PathAndQuery == "/" && !s.TrimEnd('/').EndsWith('?') && u.UserInfo.Length == 0 && !s.Contains('#');
    }
}

// 임베드 화면에 보내는 값
public record EmbedStageCol(int Id, string Name, DateOnly? Target, DateOnly? Completed, Rules.Tone Tone);

public record EmbedBarPart(int Left, int Width, Rules.Tone Tone);   // 날짜 칸 번호(0부터)와 칸 수

// StageId: 단계 줄은 그 단계, 작업 줄은 속한 단계(기본 보기·접기 기준). Role: 단계의 자리(이전·진행·다음, 그 밖은 null — 기본 보기에서 숨김).
// HasWorks: 작업이 있는 단계 줄 — 막대(Parts)는 단계 요약으로, 작업을 접었을 때만 보인다.
// Target·Done: 이름 옆에 적는 목표일(단계 목표일·작업 목표 종료)과 실적 완료일(사용자 요청 — "~26.11.29" 연하게, 완료일 진하게)
public record EmbedRow(string Name, bool IsStage, Rules.Tone Tone, List<EmbedBarPart> Parts, string Tip, int StageId = 0, string? Role = null, bool HasWorks = false,
    DateOnly? Target = null, DateOnly? Done = null);

// Week: ISO 주차(월요일 시작 — 사내 주간 업무의 'W50' 과 같은 셈). 날짜 줄의 월요일 글자에 붙인다
public record EmbedDay(DateOnly Date, bool Off, bool Monday, bool Today, int Week);

// Reason: 바꿀 때 남긴 사유(분류가 있으면 "분류 · 내용"). 없으면 null
public record EmbedChangeLine(string Text, string? Reason);

public record EmbedChangeDay(DateOnly Date, List<EmbedChangeLine> Lines);

public record EmbedSchedule(int ProjectId, string Title, string Stamp, string AsOf, List<EmbedStageCol> Stages);

// 프로젝트(과제 묶음) 임베드: 과제마다 머리 줄(요약 막대·진행률) + 단계 줄. Goal: 완료 목표일의 날짜 칸 번호(범위 밖·없으면 null)
// Role: 단계 줄의 자리 — "이전"(직전 완료 단계)·"진행"(첫 미완료 단계)·"다음". 과제 줄은 null
public record EmbedGroupRow(int ProjectId, string Name, bool IsProject, int? Progress, Rules.Tone Tone, List<EmbedBarPart> Parts, string Tip, string? Role = null,
    DateOnly? Target = null, DateOnly? Done = null);

public record EmbedGroupGantt(int GroupId, string Name, string Stamp, string AsOf, DateOnly WeekFrom, DateOnly WeekTo,
    List<EmbedDay> Days, List<EmbedGroupRow> Rows, int? Goal, DateOnly? TargetDate, DateOnly? Expected, int? Slack, int Progress,
    int Delayed, List<EmbedChangeDay> Changes, int MoreChanges);

public record EmbedGantt(int ProjectId, string Title, string Stamp, string AsOf, DateOnly WeekFrom, DateOnly WeekTo,
    List<EmbedDay> Days, List<EmbedRow> Rows, List<EmbedChangeDay> Changes, int MoreChanges);

// 주간 업무 사이트에 iframe 으로 넣는 읽기 전용 화면(과제 하나). 계산은 상세와 같은 Views·Rules 를 쓰고, 여기서는 칸 위치만 정한다
public class EmbedService
{
    public const int ChangesMax = 40;       // '이번 주 변경' 최대 줄 수 — 연쇄 이동처럼 한 번에 수십 건이 생겨도 화면이 길어지지 않게

    private readonly ProjectService _projects;
    private readonly AppDb _db;
    private readonly IClock _clock;
    private readonly BoardService _board;

    public EmbedService(ProjectService projects, AppDb db, IClock clock, BoardService board)
    {
        _projects = projects;
        _db = db;
        _clock = clock;
        _board = board;
    }

    // 상황판과 같은 데이터 버전 — 과제 그래프가 저장될 때만 바뀌므로 1분 확인이 가볍다
    public string Stamp() => _board.Stamp();

    private string AsOf() => KoreaClock.ToKst(_clock.UtcNow).ToString("MM-dd HH:mm");

    private async Task<(Project Project, ProjectView View, WorkCalendar Calendar)?> LoadAsync(int id)
    {
        var p = (await _projects.AllAsync(q => q.Where(x => x.Id == id))).FirstOrDefault();
        if (p == null) return null;
        var cal = await _projects.CalendarAsync();
        var view = Views.Project(p, _clock.Today, await _projects.LocationsAsync(), detail: false, withWorks: true, calendar: cal);
        return (p, view, cal);
    }

    public async Task<EmbedSchedule?> ScheduleAsync(int id)
    {
        var stamp = Stamp();
        var loaded = await LoadAsync(id);
        if (loaded == null) return null;
        var v = loaded.Value.View;
        var cols = v.Stages.Select(s => new EmbedStageCol(s.Id, s.Name, s.TargetDate, s.CompletedDate, ToneOf(s))).ToList();
        return new EmbedSchedule(v.Id, v.Title, stamp, AsOf(), cols);
    }

    public async Task<EmbedGantt?> GanttAsync(int id)
    {
        var stamp = Stamp();
        var loaded = await LoadAsync(id);
        if (loaded == null) return null;
        var (_, v, cal) = loaded.Value;
        var today = _clock.Today;
        var (weekFrom, weekTo) = Reporting.WeekOf(today);

        // 이번 주(월~일, 한국 날짜) 활동
        var fromUtc = KoreaClock.StartOfDayUtc(weekFrom);
        var acts = await _db.LiveActivities.AsNoTracking()
            .Where(a => a.ProjectId == id && a.At >= fromUtc)
            .OrderBy(a => a.At).ThenBy(a => a.Id)
            .Select(a => new { a.Type, a.Text, a.OldValue, a.NewValue, a.StageId, a.WorkItemId, a.At, a.Reason, a.ReasonCode })
            .ToListAsync();

        // 줄: 단계마다 머리 줄 하나, 그 아래 작업. 작업이 없는 단계는 머리 줄에 단계 막대를 그린다.
        // 작업이 있는 단계도 머리 줄에 요약 막대(단계 시작 ~ 목표)를 둔다 — 작업을 접었을 때 단계 일정이 보이게
        var roles = AroundCurrent(v.Stages, s => s.Status).ToDictionary(x => x.Item.Id, x => x.Role);
        var bars = new List<(string Name, bool IsStage, Rules.Tone Tone, List<Rules.BarPart> Parts, string Tip, int StageId, bool HasWorks, DateOnly? Target, DateOnly? Done)>();
        foreach (var s in v.Stages)
        {
            var tone = ToneOf(s);
            var hasWorks = s.Works.Count > 0;
            var parts = new List<Rules.BarPart>();
            var from = s.PlanFrom ?? (hasWorks ? s.Works.Min(w => w.PlanStart) : s.TargetDate);
            var to = s.TargetDate ?? (hasWorks ? s.Works.Max(w => w.PlanEnd) : null);
            if (from != null && to != null)
                parts = Rules.Bar(from.Value <= to.Value ? from.Value : to.Value, to.Value, s.CompletedDate, s.Status == "current" || s.ActualFrom != null, today);
            bars.Add((s.Name, true, tone, parts, StageTip(s), s.Id, hasWorks, s.TargetDate, s.CompletedDate));
            foreach (var w in s.Works)
            {
                var doneOn = w.ActualEnd ?? w.ClosedOn;
                var wparts = Rules.Bar(w.PlanStart, w.PlanEnd, doneOn, w.ActualStart != null, today);
                bars.Add((w.Title, false, wparts.Any(x => x.Tone == Rules.Tone.Late) ? Rules.Tone.Late : wparts[0].Tone,
                    wparts, WorkTip(w), s.Id, false, w.PlanEnd, doneOn));
            }
        }

        // 기간: 막대 전체와 이번 주를 덮고, 월요일에 시작해 일요일에 끝나게(주 경계 선·날짜 글자가 월요일에 맞게)
        var dates = bars.SelectMany(b => b.Parts).SelectMany(x => new[] { x.From, x.To }).Append(weekFrom).Append(weekTo).ToList();
        var start = Reporting.WeekOf(dates.Min()).From;
        var end = Reporting.WeekOf(dates.Max()).To;
        var days = new List<EmbedDay>();
        for (var d = start; d <= end; d = d.AddDays(1))
            days.Add(new EmbedDay(d, !cal.IsWorkingDay(d), d.DayOfWeek == DayOfWeek.Monday, d == today, System.Globalization.ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue))));

        var rows = bars.Select(b => new EmbedRow(b.Name, b.IsStage, b.Tone,
            b.Parts.Select(x => new EmbedBarPart(x.From.DayNumber - start.DayNumber, x.To.DayNumber - x.From.DayNumber + 1, x.Tone)).ToList(),
            b.Tip, b.StageId, b.IsStage && roles.TryGetValue(b.StageId, out var role) ? role : null, b.HasWorks, b.Target, b.Done)).ToList();

        var (changes, more) = await ChangesAsync(acts.Select(a => new ActRow(a.Type, a.Text, a.OldValue, a.NewValue, a.At, a.Reason, a.ReasonCode, null)).ToList());

        return new EmbedGantt(v.Id, v.Title, stamp, AsOf(), weekFrom, weekTo, days, rows, changes, more);
    }

    private sealed record ActRow(ActivityType Type, string Text, string? OldValue, string? NewValue, DateTime At, string? Reason, int? ReasonCode, string? Prefix);

    // 이번 주 변경: 날짜별(최근 날 먼저), 같은 날 같은 문구(사유까지 같으면)는 한 번. Prefix: 줄 앞에 붙일 과제 이름(프로젝트 임베드)
    private async Task<(List<EmbedChangeDay> Days, int More)> ChangesAsync(List<ActRow> acts)
    {
        // 사유 분류 이름: 사용 중지한 분류도 옛 기록에는 그대로 보인다(분류는 지우지 않는다)
        var codes = acts.Where(a => a.ReasonCode != null).Select(a => a.ReasonCode!.Value).Distinct().ToList();
        var codeNames = codes.Count == 0 ? new Dictionary<int, string>()
            : (await _db.DelayReasons.AsNoTracking().Where(r => codes.Contains(r.Id)).ToListAsync()).ToDictionary(r => r.Id, r => r.Name);
        string? ReasonOf(string? reason, int? code)
        {
            var text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            var name = code != null && codeNames.TryGetValue(code.Value, out var n) ? n : null;
            return name != null && text != null && text != name ? $"{name} · {text}" : text ?? name;
        }

        var lines = acts
            .Select(a => (Day: KoreaClock.KstDate(DateTime.SpecifyKind(a.At, DateTimeKind.Utc)),
                Text: ChangeText.Of(a.Type, a.Text, a.OldValue, a.NewValue) is { } t ? (a.Prefix == null ? t : $"[{a.Prefix}] {t}") : null,
                Reason: ReasonOf(a.Reason, a.ReasonCode)))
            .Where(x => x.Text != null)
            .Distinct()
            .ToList();
        var more = Math.Max(0, lines.Count - ChangesMax);
        var days = lines.TakeLast(ChangesMax)
            .GroupBy(x => x.Day)
            .OrderByDescending(g => g.Key)
            .Select(g => new EmbedChangeDay(g.Key, g.Select(x => new EmbedChangeLine(x.Text!, x.Reason)).ToList()))
            .ToList();
        return (days, more);
    }

    // 프로젝트(과제 묶음) 간트: 과제마다 머리 줄(착수 ~ 마지막 목표, 진행률) 아래에 단계 줄. 판정은 프로젝트 화면과 같은 GroupView 값
    public async Task<EmbedGroupGantt?> GroupGanttAsync(int groupId)
    {
        var stamp = Stamp();
        var g = await _projects.GroupViewAsync(groupId);
        if (g == null) return null;
        var cal = await _projects.CalendarAsync();
        var today = _clock.Today;
        var (weekFrom, weekTo) = Reporting.WeekOf(today);

        var bars = new List<(int Pid, string Name, bool IsProject, int? Progress, Rules.Tone Tone, List<Rules.BarPart> Parts, string Tip, string? Role, DateOnly? Target, DateOnly? Done)>();
        foreach (var m in g.Members)
        {
            var end = m.EndTarget ?? m.StartDate;
            var done = m.State == "done" ? m.Expected ?? end : (DateOnly?)null;
            var parts = m.State == "dropped" ? new List<Rules.BarPart>() : Rules.Bar(m.StartDate, end < m.StartDate ? m.StartDate : end, done, m.State == "active", today);
            var tone = m.DelayDays > 0 ? Rules.Tone.Late : m.State == "done" ? Rules.Tone.Done : m.State == "active" ? Rules.Tone.Current : Rules.Tone.Planned;
            bars.Add((m.Id, m.Title, true, m.Progress, tone, parts,
                $"{m.Title} · {m.Corporation} · {m.Owner} · 진행률 {m.Progress}% · 목표 종료 {M(m.EndTarget)} · 예상 {M(m.Expected)}"
                + (m.DelayDays > 0 ? $" · 지연 {m.DelayDays}일" : ""), null, null, null));
            // 단계는 이전·진행·다음 세 줄만(사용자 요청 — 과제가 여럿이면 단계 전부는 길어 지금 어디인지 보기 어렵다)
            foreach (var (s, role) in AroundCurrent(m.Stages))
            {
                var st = ToneOf(s.Status);
                var sp = new List<Rules.BarPart>();
                if (s.TargetDate != null)
                    sp = Rules.Bar(s.PlanFrom ?? s.TargetDate.Value, s.TargetDate.Value, s.CompletedDate, s.Status == "current" || s.ActualFrom != null, today);
                bars.Add((m.Id, s.Name, false, null, st, sp,
                    $"{m.Title} · {s.Name} · 목표 {M(s.TargetDate)}" + (s.CompletedDate != null ? $" · 완료 {M(s.CompletedDate)}" : "") + (s.LateDays > 0 ? $" · 지연 {s.LateDays}일" : ""), role, s.TargetDate, s.CompletedDate));
            }
        }

        var dates = bars.SelectMany(b => b.Parts).SelectMany(x => new[] { x.From, x.To }).Append(weekFrom).Append(weekTo).ToList();
        if (g.TargetDate != null) dates.Add(g.TargetDate.Value);
        var start = Reporting.WeekOf(dates.Min()).From;
        var stop = Reporting.WeekOf(dates.Max()).To;
        var days = new List<EmbedDay>();
        for (var d = start; d <= stop; d = d.AddDays(1))
            days.Add(new EmbedDay(d, !cal.IsWorkingDay(d), d.DayOfWeek == DayOfWeek.Monday, d == today, System.Globalization.ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue))));
        var rows = bars.Select(b => new EmbedGroupRow(b.Pid, b.Name, b.IsProject, b.Progress, b.Tone,
            b.Parts.Select(x => new EmbedBarPart(x.From.DayNumber - start.DayNumber, x.To.DayNumber - x.From.DayNumber + 1, x.Tone)).ToList(), b.Tip, b.Role, b.Target, b.Done)).ToList();

        // 이번 주 변경: 묶인 과제 모두(줄 앞에 과제 이름)
        var ids = g.Members.Select(m => m.Id).ToList();
        var titles = g.Members.ToDictionary(m => m.Id, m => m.Title);
        var fromUtc = KoreaClock.StartOfDayUtc(weekFrom);
        var acts = ids.Count == 0 ? new List<ActRow>() : (await _db.LiveActivities.AsNoTracking()
                .Where(a => ids.Contains(a.ProjectId) && a.At >= fromUtc)
                .OrderBy(a => a.At).ThenBy(a => a.Id)
                .Select(a => new { a.ProjectId, a.Type, a.Text, a.OldValue, a.NewValue, a.At, a.Reason, a.ReasonCode })
                .ToListAsync())
            .Select(a => new ActRow(a.Type, a.Text, a.OldValue, a.NewValue, a.At, a.Reason, a.ReasonCode, titles.GetValueOrDefault(a.ProjectId))).ToList();
        var (changes, more) = await ChangesAsync(acts);

        int? goal = g.TargetDate is { } t ? t.DayNumber - start.DayNumber : null;
        return new EmbedGroupGantt(g.Id, g.Name, stamp, AsOf(), weekFrom, weekTo, days, rows, goal, g.TargetDate,
            g.Summary.Expected, g.Summary.Slack, g.Summary.Progress, g.Summary.Delayed, changes, more);
    }

    // 진행 단계 = 순서상 첫 미완료 단계(상세의 '진행 중' 판정과 같은 순서). 그 앞 한 단계(이전)와 뒤 한 단계(다음)까지.
    // 모두 완료면 마지막 단계만 '이전'으로
    public static List<(GroupStage Stage, string Role)> AroundCurrent(List<GroupStage> stages) =>
        AroundCurrent(stages, s => s.Status).Select(x => (x.Item, x.Role)).ToList();

    public static List<(T Item, string Role)> AroundCurrent<T>(List<T> stages, Func<T, string> status)
    {
        if (stages.Count == 0) return new();
        var cur = stages.FindIndex(s => status(s) != "done");
        if (cur < 0) return new() { (stages[^1], "이전") };
        var list = new List<(T, string)>();
        if (cur > 0) list.Add((stages[cur - 1], "이전"));
        list.Add((stages[cur], "진행"));
        if (cur + 1 < stages.Count) list.Add((stages[cur + 1], "다음"));
        return list;
    }

    public static Rules.Tone ToneOf(string status) => Rules.ToneOf(Enum.TryParse<StageStatus>(status, true, out var st) ? st : StageStatus.Planned);

    public static Rules.Tone ToneOf(StageView s) => Rules.ToneOf(Enum.TryParse<StageStatus>(s.Status, true, out var st) ? st : StageStatus.Planned);

    private static string M(DateOnly? d) => d?.ToString("MM/dd") ?? "–";

    private static string StageTip(StageView s) =>
        $"{s.Name} · 목표 {M(s.TargetDate)}" + (s.CompletedDate != null ? $" · 완료 {M(s.CompletedDate)}" : "") + (s.LateDays > 0 ? $" · 지연 {s.LateDays}일" : "");

    private static string WorkTip(WorkView w) =>
        $"{w.Title} · 목표 {M(w.PlanStart)}~{M(w.PlanEnd)}"
        + (w.ActualStart != null ? $" · 착수 {M(w.ActualStart)}" : "")
        + (w.ActualEnd != null ? $" · 완료 {M(w.ActualEnd)}" : w.ClosedOn != null ? $" · 완료(단계) {M(w.ClosedOn)}" : "")
        + (w.Owner != null ? $" · {w.Owner}" : "")
        + (w.LateDays > 0 ? $" · 지연 {w.LateDays}일" : "");
}
