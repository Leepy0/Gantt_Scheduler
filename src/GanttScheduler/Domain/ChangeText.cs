using System.Text.RegularExpressions;

namespace GanttScheduler.Domain;

// 임베드 화면 '이번 주 변경'의 한 줄: 활동 기록(ProjectService 가 남긴 문구)을 주간 업무에 붙여 넣기 좋은 개조식으로 줄인다.
// 예) "[설계 검토] 목표 일정 2026-12-01~2026-12-10 → 2026-12-01~2026-12-12" → "설계 검토: 종료 12/10 → 12/12".
// 활동 문구를 새로 만들지 않고 이미 남긴 기록을 읽기만 한다 — 기록 형식(ProjectService)이 바뀌면 여기와 ChangeTextTests 를 같이 본다
public static class ChangeText
{
    // 일정·진행·구성 변경만 싣는다. 댓글·체크·첨부·연결·계획 일정·과제 정보 수정은 주간 업무의 '변경 사항'으로 보기 어렵다
    public static string? Of(ActivityType type, string text, string? oldValue, string? newValue)
    {
        var (name, rest) = Split(text);
        switch (type)
        {
            case ActivityType.WorkPlanChanged when name != null:
                return $"{name}: {PlanChange(oldValue, newValue) ?? Short(Tail(rest))}";
            case ActivityType.TargetChanged when name != null:
                return $"{name}: {Short(Tail(rest))}";
            case ActivityType.StageCompleted when name != null:
                return $"{name}: 완료";
            case ActivityType.StageReopened when name != null:
                return $"{name}: 완료 취소";
            case ActivityType.WorkEdited when name != null:
                var parts = WorkParts(rest);
                return parts.Count == 0 ? null : $"{name}: {string.Join(", ", parts)}";
            case ActivityType.WorkAdded when name != null:
                // "[단계] 작업 추가: 작업명 (출처)" → "작업명: 작업 추가"
                var added = rest.StartsWith("작업 추가: ") ? Tail(rest["작업 추가: ".Length..]) : null;
                return added == null ? null : $"{added}: 작업 추가";
            case ActivityType.WorkRemoved when name != null:
                var removed = rest.StartsWith("작업 삭제: ") ? rest["작업 삭제: ".Length..] : null;
                return removed == null ? null : $"{removed}: 작업 삭제";
            case ActivityType.StageAdded when text.StartsWith("단계 추가: "):
                return $"{Tail(text["단계 추가: ".Length..])}: 단계 추가";
            case ActivityType.StageRemoved when text.StartsWith("단계 삭제: "):
                return $"{Tail(text["단계 삭제: ".Length..])}: 단계 삭제";
            case ActivityType.StateChanged:
                return Short(text);
            // 단계 목표일 설정·완료일 수정·단계명 변경처럼 단계에 붙은 수정만 (과제 정보 수정은 뺀다)
            case ActivityType.Edited when name != null:
                return $"{name}: {Short(Tail(rest))}";
            case ActivityType.Edited when text.StartsWith("단계명 변경: "):
                return Short(text);
            default:
                return null;
        }
    }

    // "[이름] 나머지" → (이름, 나머지). 대괄호가 없으면 이름 null
    private static (string? Name, string Body) Split(string text)
    {
        var m = BracketRe.Match(text);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : (null, text);
    }

    // 끝의 괄호 설명 "(연쇄 이동)"·"(유형 템플릿)" 을 뗀다 — 한 줄을 짧게
    private static string Tail(string s) => TrailingNoteRe.Replace(s, "").Trim();

    // 날짜를 짧게: 2026-12-10 → 12/10
    public static string Short(string s) => IsoDateRe.Replace(s, "$1/$2");

    // 작업 목표 일정 변경: 시작·종료 중 바뀐 쪽만 적는다
    private static string? PlanChange(string? oldValue, string? newValue)
    {
        var a = oldValue?.Split('~');
        var b = newValue?.Split('~');
        if (a is not { Length: 2 } || b is not { Length: 2 }) return null;
        if (a[0] == b[0]) return $"종료 {Short(a[1])} → {Short(b[1])}";
        if (a[1] == b[1]) return $"시작 {Short(a[0])} → {Short(b[0])}";
        return $"일정 {Short(a[0])}~{Short(a[1])} → {Short(b[0])}~{Short(b[1])}";
    }

    // 작업 수정 문구("진행률 0% → 25%, 실적 시작 2026-12-08, 담당 → 김○○, 메모")를 주간 업무 말로 바꾼다
    private static List<string> WorkParts(string rest)
    {
        if (rest.StartsWith("단계 완료로 닫음")) return new() { "완료" };
        var raw = rest.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var done = raw.Any(x => x.StartsWith("실적 종료 ") && x != "실적 종료 취소");
        var parts = new List<string>();
        foreach (var x in raw)
        {
            if (x.StartsWith("실적 시작 ")) parts.Add(x == "실적 시작 미정" ? "착수 취소" : "착수");
            else if (x == "실적 종료 취소") parts.Add("완료 취소");
            else if (x.StartsWith("실적 종료 ")) parts.Add("완료");
            // 완료하면 진행률은 100% 로 따라오므로 '완료' 한 마디로 충분하다
            else if (x.StartsWith("진행률 ")) { if (!done) parts.Add("진행 " + x["진행률 ".Length..]); }
            else if (x.StartsWith("담당 → ") || x.StartsWith("부담당 → ") || x.StartsWith("작업명 → ") || x.StartsWith("단계 → ")) parts.Add(x);
            // 메모는 내용이 문구에 없어 빼고, 모르는 항목은 그대로 둔다(기록 형식이 늘어도 빠지지 않게)
            else if (x != "메모") parts.Add(Short(x));
        }
        return parts.Distinct().ToList();
    }

    private static readonly Regex BracketRe = new(@"^\[(.+?)\] (.*)$", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TrailingNoteRe = new(@"\s*\([^()]*\)\s*$", RegexOptions.Compiled);
    private static readonly Regex IsoDateRe = new(@"\b\d{4}-(\d{2})-(\d{2})\b", RegexOptions.Compiled);
}
