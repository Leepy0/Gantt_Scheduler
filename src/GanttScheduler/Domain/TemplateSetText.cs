namespace GanttScheduler.Domain;

// 템플릿 묶음(TemplateSet.Body)의 글 형식. 날짜 대신 근무일로 적어 어느 착수일에도 펼칠 수 있게 한다.
// 칸: 단계, 작업명, 시작(근무일), 기간(근무일), 선행 작업, 동시 — 쉼표나 TAB, 한 줄에 하나. 첫 줄이 머리글이면 건너뛴다.
//   단계 줄(작업명 비움): 기간 = 앞 단계 목표일(첫 단계는 착수일)부터 이 단계 목표일까지의 근무일(비우면 목표일 미정). 동시에 글자 = 앞 단계와 동시.
//   작업 줄: 시작 = 단계 시작일부터 센 근무일(비우면 0), 기간 = 근무일(비우면 1), 선행 작업 = 같은 단계(없으면 다른 단계에서 하나뿐인) 작업명.
// 해석 결과는 기본 단계와 같은 모양(StageTemplate·TemplateWork, 저장하지 않음)이라 등록 화면의 견본 만들기가 그대로 쓴다. DB 접근 없음
public static class TemplateSetText
{
    public static readonly string[] Columns = { "단계", "작업명", "시작(근무일)", "기간(근무일)", "선행 작업", "동시" };
    public static string Header => string.Join(",", Columns);

    public const int MaxStages = 50;
    public const int MaxWorks = 300;

    public record Issue(int Line, string Message);

    public sealed class Result
    {
        public List<StageTemplate> Stages { get; } = new();
        public List<Issue> Issues { get; } = new();
        public int WorkCount => Stages.Sum(s => s.Works.Count);
    }

    public static Result Parse(string? text)
    {
        var result = new Result();
        var preds = new List<(int Line, TemplateWork Work, StageTemplate Stage, string Name)>();
        StageTemplate? last = null;
        var nextId = 0;
        foreach (var (line, raw) in InputText.Lines(text))
        {
            var c = InputText.Cells(raw);
            string? At(int i) => i < c.Count && c[i].Length > 0 ? c[i] : null;
            if (result.Stages.Count == 0 && last == null && (At(0) ?? "").Contains("단계") && !int.TryParse(At(2), out _) && !int.TryParse(At(3), out _)
                && (At(1) == null || At(1)!.Contains("작업")))
                continue;   // 머리글

            var stageName = At(0);
            StageTemplate? stage;
            if (stageName == null)
            {
                if (last == null) { result.Issues.Add(new(line, "단계명을 입력해 주세요. 작업 줄은 앞 줄의 단계에 들어갑니다.")); continue; }
                stage = last;
            }
            else
            {
                stage = result.Stages.FirstOrDefault(s => Same(s.Name, stageName));
                if (stage == null)
                {
                    if (stageName.Length > Limits.StageName) result.Issues.Add(new(line, $"단계명은 {Limits.StageName}자 이내로 입력해 주세요."));
                    stage = new StageTemplate { Id = ++nextId, Name = stageName, SortOrder = result.Stages.Count + 1 };
                    result.Stages.Add(stage);
                }
            }
            last = stage;

            var title = At(1);
            if (title == null)
            {
                if (At(3) is { } days)
                {
                    if (!int.TryParse(days, out var d) || d < 0 || d > 999) result.Issues.Add(new(line, $"단계 기간 '{days}' 은(는) 0~999 사이의 근무일로 적어 주세요."));
                    else stage.DefaultWorkDays = d;
                }
                if (IsYes(At(5)) && result.Stages.IndexOf(stage) > 0) stage.Parallel = true;
                continue;
            }

            if (title.Length > Limits.WorkTitle) result.Issues.Add(new(line, $"작업명은 {Limits.WorkTitle}자 이내로 입력해 주세요."));
            var work = new TemplateWork { Id = ++nextId, Title = title, SortOrder = stage.Works.Count + 1, StageTemplateId = stage.Id };
            work.OffsetWorkDays = ReadDays(At(2), 0, 0, line, "시작", result);
            work.DurationWorkDays = ReadDays(At(3), 1, 1, line, "기간", result);
            stage.Works.Add(work);
            if (At(4) is { } pred) preds.Add((line, work, stage, pred));
        }

        // 선행: 같은 단계를 먼저 보고, 없으면 다른 단계에서 이름이 하나뿐일 때
        foreach (var (line, work, stage, name) in preds)
        {
            var same = stage.Works.Where(w => w != work && Same(w.Title, name)).ToList();
            var found = same.Count > 0 ? same : result.Stages.SelectMany(s => s.Works).Where(w => w != work && Same(w.Title, name)).ToList();
            if (found.Count == 1) work.PredecessorTemplateWorkId = found[0].Id;
            else result.Issues.Add(new(line, found.Count == 0 ? $"선행 작업 '{name}' 을(를) 찾지 못했습니다." : $"선행 작업 '{name}' 이(가) 여러 단계에 있습니다. 같은 단계의 작업만 이름으로 찾습니다."));
        }
        // 선행 순환(가 → 나 → 가)은 펼칠 때 밀기가 끝나지 않으므로 여기서 막는다
        var byId = result.Stages.SelectMany(s => s.Works).ToDictionary(w => w.Id);
        foreach (var w in byId.Values)
        {
            if (result.Issues.Any(i => i.Line == 0 && i.Message.StartsWith("선행 작업이 돌고"))) break;
            var seen = new HashSet<int>();
            for (var cur = w; cur.PredecessorTemplateWorkId is int pid && byId.TryGetValue(pid, out var next); cur = next)
                if (!seen.Add(cur.Id))
                {
                    result.Issues.Add(new(0, $"선행 작업이 돌고 돕니다('{w.Title}'). 선행을 다시 정해 주세요."));
                    break;
                }
        }

        if (result.Stages.Count == 0) result.Issues.Add(new(0, "단계를 하나 이상 적어 주세요."));
        if (result.Stages.Count > MaxStages) result.Issues.Add(new(0, $"단계는 {MaxStages}개까지 넣을 수 있습니다(지금 {result.Stages.Count}개)."));
        if (result.WorkCount > MaxWorks) result.Issues.Add(new(0, $"작업은 {MaxWorks}개까지 넣을 수 있습니다(지금 {result.WorkCount}개)."));
        return result;
    }

    // 기본 단계(유형의 단계 템플릿·작업 템플릿)를 이 형식의 글로 — 관리 화면에서 새 묶음을 기본 단계에서 시작할 때
    public static string Write(IEnumerable<StageTemplate> templates)
    {
        var ordered = templates.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        var names = ordered.SelectMany(t => t.Works).ToDictionary(w => w.Id, w => w.Title);
        var lines = new List<string> { Header };
        for (var i = 0; i < ordered.Count; i++)
        {
            var t = ordered[i];
            lines.Add(Csv(t.Name, null, null, t.DefaultWorkDays?.ToString(), null, i > 0 && t.Parallel ? "동시" : null));
            foreach (var w in t.Works.OrderBy(w => w.SortOrder).ThenBy(w => w.Id))
            {
                var pred = w.PredecessorTemplateWorkId is int pid ? names.GetValueOrDefault(pid) : null;
                lines.Add(Csv(t.Name, w.Title, w.OffsetWorkDays.ToString(), w.DurationWorkDays.ToString(), pred, null));
            }
        }
        return string.Join("\n", lines) + "\n";
    }

    private static int ReadDays(string? text, int empty, int min, int line, string column, Result result)
    {
        if (text == null) return empty;
        if (int.TryParse(text, out var d) && d >= min && d <= 999) return d;
        result.Issues.Add(new(line, $"{column} '{text}' 은(는) {min}~999 사이의 근무일로 적어 주세요."));
        return empty;
    }

    // 쉼표가 든 값은 쓰지 않는다(InputText.Cells 가 따옴표 안 쉼표를 나누지 않으므로) — 쉼표를 가운뎃점으로 바꾼다
    private static string Csv(params string?[] cells) => string.Join(",", cells.Select(c => (c ?? "").Replace(",", "·")));

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool IsYes(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        return !new[] { "n", "no", "false", "0", "-", "x", "아니오", "아니요", "순차" }.Contains(t.ToLowerInvariant());
    }
}
