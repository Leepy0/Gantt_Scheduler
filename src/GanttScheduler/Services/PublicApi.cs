using System.Text.Encodings.Web;
using System.Text.Json;
using GanttScheduler.Data;
using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 공개 읽기 API(/api/projects, /api/groups): 주간 업무 사이트 등 다른 사내 사이트가 과제·프로젝트를 골라 임베드 주소를 바로 넣게 한다.
// 이름 등록 없이 읽는다(UserGateMiddleware 의 GET 예외 — 허용 대역 검사는 그대로). 고치는 주소는 없다.
// 값은 목록·대시보드와 같은 계산(Views.Project·Rules)을 그대로 옮긴다 — 여기서 상태·진행률을 다시 계산하지 않는다.
// 명세 화면은 /api/docs (Pages/ApiDocs). 항목을 바꾸면 그 화면의 표도 같이 고친다. 이미 쓰는 사이트가 있으므로 항목은 추가만 한다

public record ApiEmbed(string Url, string Tag);

public record ApiGroupRef(int Id, string Name);

public record ApiProject(
    int Id, string Title, string Corporation, string? ProductGroup, string? Location, string Category, string Owner, string? OwnerOrg,
    string State, string StateLabel, bool Delayed, int DelayDays, string? CurrentStage, DateOnly? CurrentStageTarget, int Progress,
    DateOnly StartDate, DateOnly? TargetEnd, DateOnly? ExpectedEnd, DateOnly? ClosedOn, DateOnly? EndDate,
    ApiGroupRef? Group, DateTime UpdatedAt, string Url, Dictionary<string, ApiEmbed> Embed);

public record ApiGroupCounts(int Total, int Active, int Hold, int Done, int Dropped, int Delayed);

public record ApiGroup(
    int Id, string Name, string Owner, string State, string StateLabel, DateOnly? TargetDate, int Progress,
    DateOnly? ExpectedEnd, int? Slack, ApiGroupCounts Counts, List<ApiProjectRef> Projects, string Url, Dictionary<string, ApiEmbed> Embed);

public record ApiProjectRef(int Id, string Title, string State, string StateLabel, int Progress);

public record ApiList<T>(int Count, List<T> Items, DateTime GeneratedAt);

public class PublicApiService
{
    // 상태 조건으로 받는 값. open = 진행·보류(끝나지 않은 과제)
    public static readonly string[] ProjectStates = { "all", "open", "active", "delayed", "hold", "done", "dropped" };

    private readonly ProjectService _projects;
    private readonly AppDb _db;
    private readonly IClock _clock;

    public PublicApiService(ProjectService projects, AppDb db, IClock clock)
    {
        _projects = projects;
        _db = db;
        _clock = clock;
    }

    // baseUrl: 이 서버의 절대 주소("http://서버:5080" + PathBase). 임베드 주소를 다른 사이트에 그대로 넣으므로 절대 주소로 준다
    public async Task<List<ApiProject>> ProjectsAsync(string baseUrl, string? q = null, string? state = null, int? groupId = null, int? id = null, bool grouped = false)
    {
        state = (state ?? "").Trim().ToLowerInvariant();
        var all = await _projects.AllAsync(x =>
        {
            if (id is int one) x = x.Where(p => p.Id == one);
            if (groupId is int g) x = x.Where(p => p.GroupId == g);
            if (grouped) x = x.Where(p => p.GroupId != null);
            if (state == "open") x = x.Where(p => p.State == ProjectState.Active || p.State == ProjectState.Hold);
            else if (Dashboard.StateOf(state) is { } s) x = x.Where(p => p.State == s);
            return x;
        }, withLinks: true);
        if (all.Count == 0) return new();
        var locations = await _projects.LocationsAsync();
        var risk = new RiskContext(await _projects.CalendarAsync(), await _projects.AllCrossLinksAsync(), _clock.UtcNow);
        var today = _clock.Today;
        // 검색·지연 조건은 목록 화면과 같은 판정(Dashboard.Filter). 사용자 조건(내 과제)은 쓰지 않는다
        var filter = new ProjectFilter(q, null, null, state is "delayed" ? "delayed" : null, false);
        var views = Dashboard.Filter(all, locations, today, filter, 0, risk);
        var byId = all.ToDictionary(p => p.Id);
        var groupIds = all.Where(p => p.GroupId != null).Select(p => p.GroupId!.Value).Distinct().ToList();
        var groups = groupIds.Count == 0 ? new()
            : (await _db.ProjectGroups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).Select(g => new { g.Id, g.Name }).ToListAsync())
                .ToDictionary(g => g.Id, g => g.Name);

        // 진행·보류 먼저, 그다음 목표 종료가 이른 순(같으면 번호 순) — 고르는 목록에서 지금 할 과제가 위에 오게
        return views
            .OrderBy(v => v.State is "active" or "hold" ? 0 : 1)
            .ThenBy(v => v.EndTarget ?? DateOnly.MaxValue).ThenBy(v => v.Id)
            .Select(v =>
            {
                var p = byId[v.Id];
                var chain = locations.Chain(p.LocationId);
                var closed = p.State is ProjectState.Done or ProjectState.Dropped ? p.ClosedOn : null;
                ApiGroupRef? group = p.GroupId is int gid && groups.TryGetValue(gid, out var name) ? new(gid, name) : null;
                var title = v.Title;
                return new ApiProject(
                    v.Id, title, v.Corporation, chain.FirstOrDefault(l => l.Level == 2)?.Name, NullIfEmpty(v.LocationPath),
                    v.Category, v.Owner, v.OwnerOrg,
                    v.State, v.StateLabel, v.DelayDays > 0, v.DelayDays, v.CurrentStage, v.CurrentTarget, v.Progress,
                    v.StartDate, v.EndTarget, Rules.ExpectedEnd(v, today), closed, closed ?? v.EndTarget,
                    group, p.UpdatedAt, $"{baseUrl}/Projects/Detail?id={v.Id}",
                    new()
                    {
                        ["gantt"] = Embed(baseUrl, $"/Embed/Gantt?project={v.Id}", $"{title} · 프로젝트 일정", 600),
                        ["schedule"] = Embed(baseUrl, $"/Embed/Schedule?project={v.Id}", $"{title} · 전체 일정", 180),
                    });
            }).ToList();
    }

    public async Task<List<ApiGroup>> GroupsAsync(string baseUrl, string? q = null, string? state = null, int? id = null)
    {
        var rows = await _projects.GroupsAsync();
        if (id is int one) rows = rows.Where(g => g.Id == one).ToList();
        state = (state ?? "").Trim().ToLowerInvariant();
        if (state == "open") rows = rows.Where(g => g.State is "active" or "hold").ToList();
        else if (state is "active" or "hold" or "done" or "dropped") rows = rows.Where(g => g.State == state).ToList();
        var term = (q ?? "").Trim();
        if (term.Length > 0)
            rows = rows.Where(g => g.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || g.Owner.Contains(term, StringComparison.OrdinalIgnoreCase)
                || g.Titles.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        if (rows.Count == 0) return new();

        // 묶인 과제 한 줄(번호·이름·상태·진행률) — 목록과 같은 계산 값
        var ids = rows.Select(g => g.Id).ToHashSet();
        var members = (id is int only ? await ProjectsAsync(baseUrl, groupId: only) : await ProjectsAsync(baseUrl, grouped: true))
            .Where(p => p.Group != null && ids.Contains(p.Group.Id))
            .ToLookup(p => p.Group!.Id);

        return rows.Select(g =>
        {
            var s = g.Summary;
            return new ApiGroup(g.Id, g.Name, g.Owner, g.State, g.StateLabel, g.TargetDate, s.Progress, s.Expected, s.Slack,
                new ApiGroupCounts(s.Total, s.Active, s.Hold, s.Done, s.Dropped, s.Delayed),
                members[g.Id].OrderBy(p => p.StartDate).ThenBy(p => p.Id)
                    .Select(p => new ApiProjectRef(p.Id, p.Title, p.State, p.StateLabel, p.Progress)).ToList(),
                $"{baseUrl}/Groups/Detail?id={g.Id}",
                new() { ["group"] = Embed(baseUrl, $"/Embed/Group?group={g.Id}", $"{g.Name} · 프로젝트 일정", 600) });
        }).ToList();
    }

    // 속성 값에 넣는 글: 태그를 깨뜨리는 글자만 바꾼다(가운뎃점·한글은 그대로)
    private static string Attr(string s) => s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private static ApiEmbed Embed(string baseUrl, string path, string title, int height) =>
        new(baseUrl + path, Tag(baseUrl, baseUrl + path, title, height));

    // 과제 상세의 '임베드 주소 → 태그 복사'(wwwroot/js/embed-share.js tagOf)와 같은 태그: iframe + 높이 자동 맞춤 스크립트.
    // 두 곳 중 하나를 고치면 다른 쪽도 맞춘다
    public static string Tag(string origin, string url, string title, int height)
    {
        var o = origin;
        // 높이 메시지는 서버 출처(scheme://host:port)에서 온다 — PathBase 는 빼고 비교한다
        if (Uri.TryCreate(origin, UriKind.Absolute, out var u)) o = u.GetLeftPart(UriPartial.Authority);
        return $"<iframe src=\"{url}\" title=\"{Attr(title)}\" data-gantt-embed"
            + $" style=\"display:block; width:100%; height:{height}px; border:0;\" loading=\"lazy\" referrerpolicy=\"no-referrer\""
            + " sandbox=\"allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox\"></iframe>\n"
            + "<script>(function(){var o=\"" + o + "\",k=\"__ganttEmbed\"+o;if(window[k])return;window[k]=1;"
            + "addEventListener(\"message\",function(e){if(e.origin!==o||!e.data||e.data.type!==\"gantt-scheduler-embed\")return;"
            + "document.querySelectorAll(\"iframe[data-gantt-embed]\").forEach(function(f){if(f.contentWindow===e.source)f.style.height=e.data.height+\"px\";});});})();</script>";
    }
}

public static class PublicApi
{
    // 이름 등록 없이 GET 으로 여는 주소(UserGateMiddleware). /api/unread 같은 사용자 주소는 여기 넣지 않는다
    public static bool IsOpenPath(PathString path) =>
        path.StartsWithSegments("/api/projects") || path.StartsWithSegments("/api/groups") || path.StartsWithSegments("/api/docs");

    // 이 서버의 절대 주소. 리버스 프록시 뒤라면 TrustForwardedHeaders 를 켜야 바깥 주소가 나온다
    public static string BaseUrl(HttpRequest r) => $"{r.Scheme}://{r.Host}{r.PathBase}";

    public static void MapPublicApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        // 다른 출처(주간 업무 사이트)의 브라우저가 fetch 로 읽는다. 읽기 전용이고 쿠키·사용자 정보를 쓰지 않으므로 모든 출처를 연다.
        // 사설망 접근(Chrome Private Network Access) 사전 요청에도 답한다 — 공개 출처 페이지가 사내 서버를 부르는 경우
        api.AddEndpointFilter(async (ctx, next) =>
        {
            Cors(ctx.HttpContext);
            return await next(ctx);
        });
        api.MapMethods("/projects", new[] { "OPTIONS" }, Preflight);
        api.MapMethods("/projects/{id:int}", new[] { "OPTIONS" }, Preflight);
        api.MapMethods("/groups", new[] { "OPTIONS" }, Preflight);
        api.MapMethods("/groups/{id:int}", new[] { "OPTIONS" }, Preflight);

        api.MapGet("/projects", async (HttpContext ctx, PublicApiService svc, string? q, string? state, int? group) =>
        {
            if (Bad(state, PublicApiService.ProjectStates) is { } bad) return bad;
            var items = await svc.ProjectsAsync(BaseUrl(ctx.Request), q, state, group);
            return Ok(ctx, new ApiList<ApiProject>(items.Count, items, DateTime.UtcNow));
        });
        api.MapGet("/projects/{id:int}", async (HttpContext ctx, PublicApiService svc, int id) =>
        {
            var item = (await svc.ProjectsAsync(BaseUrl(ctx.Request), id: id)).FirstOrDefault();
            return item == null ? NotFound(ctx, "과제 없음") : Ok(ctx, item);
        });
        api.MapGet("/groups", async (HttpContext ctx, PublicApiService svc, string? q, string? state) =>
        {
            if (Bad(state, new[] { "all", "open", "active", "hold", "done", "dropped" }) is { } bad) return bad;
            var items = await svc.GroupsAsync(BaseUrl(ctx.Request), q, state);
            return Ok(ctx, new ApiList<ApiGroup>(items.Count, items, DateTime.UtcNow));
        });
        api.MapGet("/groups/{id:int}", async (HttpContext ctx, PublicApiService svc, int id) =>
        {
            var item = (await svc.GroupsAsync(BaseUrl(ctx.Request), id: id)).FirstOrDefault();
            return item == null ? NotFound(ctx, "프로젝트 없음") : Ok(ctx, item);
        });
    }

    private static void Cors(HttpContext ctx)
    {
        var h = ctx.Response.Headers;
        h.AccessControlAllowOrigin = "*";
        h.AccessControlAllowMethods = "GET, OPTIONS";
        h.AccessControlAllowHeaders = "Accept, Content-Type";
        h.AccessControlMaxAge = "86400";
        if (ctx.Request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
            h["Access-Control-Allow-Private-Network"] = "true";
    }

    private static IResult Preflight() => Results.NoContent();

    private static IResult? Bad(string? value, string[] allowed) =>
        string.IsNullOrWhiteSpace(value) || allowed.Contains(value.Trim().ToLowerInvariant()) ? null
            : Results.Json(new { ok = false, error = $"state 값 오류: {string.Join(", ", allowed)} 중 하나" }, Json, statusCode: StatusCodes.Status400BadRequest);

    // camelCase 키, 사람이 읽기 쉽게 들여쓰기. 한글과 태그 글자(< > " +)를 \uXXXX 로 바꾸지 않는다 — 응답은 application/json(nosniff)으로만
    // 나가고 HTML 에 심지 않으므로 완화한 인코더로 충분하다. 받는 쪽이 tag 를 눈으로 확인·복사하기 쉽게
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    private static IResult Ok(HttpContext ctx, object body)
    {
        // 목록은 바뀔 수 있으므로 저장하지 않는다(고른 뒤의 임베드 화면이 30초마다 새 값을 본다)
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Json(body, Json);
    }

    private static IResult NotFound(HttpContext ctx, string error)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { ok = false, error }, Json, statusCode: StatusCodes.Status404NotFound);
    }
}
