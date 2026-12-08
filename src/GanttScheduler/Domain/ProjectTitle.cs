using System.Text.RegularExpressions;

namespace GanttScheduler.Domain;

// 과제명 규칙: "{법인} {제품군} {라인} {기기} {구분}" 처럼 항목 이름을 중괄호로 적고, 사이 글자(공백·하이픈 등)는 그대로 둔다.
// 등록 화면이 고른 기본 정보로 이름을 채우고(사람이 바로 고칠 수 있다), 관리 화면이 규칙을 바꾸기 전에 미리 본다.
// 값이 없는 항목은 지우고 남은 공백을 하나로 줄인다 — 라인을 고르지 않은 과제도 "본사 A제품 AGV 도입" 처럼 자연스럽게.
// DB 접근이 없다. 값(위치 이름·약칭, 기기 이름, 중복 여부)은 서비스가 모아 준다
public static class ProjectTitle
{
    public const string Corporation = "법인";
    public const string ProductGroup = "제품군";
    public const string Line = "라인";
    public const string Floor = "층";
    public const string Category = "유형";
    public const string Equipment = "기기";
    public const string Container = "용기";
    public const string Purpose = "구분";
    public const string Vendor = "협력사";
    public const string Year = "착수 연도";
    public const string Month = "착수 월";
    public const string Round = "차수";

    // 관리 화면의 '넣을 항목' 순서
    public static readonly string[] Tokens = { Corporation, ProductGroup, Line, Floor, Category, Equipment, Container, Purpose, Vendor, Year, Month, Round };

    // 유형에 규칙을 정하지 않았을 때. 기기·용기는 유형에 따라 한쪽만 값이 있다
    public const string DefaultRule = "{법인} {제품군} {라인} {기기} {용기} {구분}";

    // 같은 이름이 있을 때 붙여 보는 차수의 끝(2차 ~ 이 값). 그래도 겹치면 이름은 그대로 두고 화면이 중복을 알린다
    public const int MaxRound = 20;

    private static readonly Regex TokenPattern = new(@"\{([^{}]*)\}");

    public static string RuleOrDefault(string? rule) => string.IsNullOrWhiteSpace(rule) ? DefaultRule : rule.Trim();

    public static bool HasRound(string? rule) => TokenPattern.Matches(RuleOrDefault(rule)).Any(m => Normalize(m.Groups[1].Value) == Round);

    // 규칙 검사: 모르는 항목, 닫히지 않은 중괄호, 항목이 하나도 없는 규칙을 거절한다. 빈 값은 '기본 규칙'이라 통과
    public static void Validate(string? rule, string field = "titleRule")
    {
        if (string.IsNullOrWhiteSpace(rule)) return;
        var r = rule.Trim();
        if (r.Length > Limits.TitleRule) throw new RuleException($"과제명 규칙은 {Limits.TitleRule}자 이내로 입력해 주세요.", field);
        var unknown = TokenPattern.Matches(r).Select(m => m.Groups[1].Value).Where(t => !Tokens.Contains(Normalize(t))).Distinct().ToList();
        if (unknown.Count > 0)
            throw new RuleException($"모르는 항목이 있습니다: {string.Join(", ", unknown.Select(u => "{" + u + "}"))}. 쓸 수 있는 항목: {string.Join(" ", Tokens.Select(t => "{" + t + "}"))}", field);
        if (TokenPattern.Replace(r, "").IndexOfAny(new[] { '{', '}' }) >= 0)
            throw new RuleException("중괄호가 짝이 맞지 않습니다. 항목은 {법인} 처럼 적어 주세요.", field);
        if (!TokenPattern.IsMatch(r)) throw new RuleException("항목을 하나 이상 넣어 주세요. 예: {법인} {제품군} {구분}", field);
    }

    // 규칙에 값을 넣어 이름을 만든다. values 는 항목 이름 → 값(없거나 빈 값이면 지운다). 앞뒤·겹친 공백을 정리하고 길이 상한에서 자른다
    public static string Compose(string? rule, IReadOnlyDictionary<string, string?> values)
    {
        var text = TokenPattern.Replace(RuleOrDefault(rule), m => values.TryGetValue(Normalize(m.Groups[1].Value), out var v) ? (v ?? "").Trim() : "");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        // 값이 빠져 이웃한 구분 글자만 남은 경우(예: "본사 -  - AGV")를 정리한다
        text = Regex.Replace(text, @"([-_/·,])(\s*\1)+", "$1");
        text = Regex.Replace(text, @"^[\s\-_/·,]+|[\s\-_/·,]+$", "");
        return text.Length > Limits.ProjectTitle ? text[..Limits.ProjectTitle].Trim() : text;
    }

    // 차수 글자: 1 이면 빈 값(첫 과제), 2 부터 "2차"
    public static string RoundText(int round) => round <= 1 ? "" : $"{round}차";

    // 항목 이름은 띄어쓰기를 무시하고 비교한다({착수연도} = {착수 연도})
    private static string Normalize(string token)
    {
        var t = token.Replace(" ", "");
        return Tokens.FirstOrDefault(x => x.Replace(" ", "") == t) ?? token.Trim();
    }
}
