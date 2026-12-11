using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GanttScheduler.Pages.Embed;

// 임베드 화면 공통: 다른 사내 사이트(주간 업무 등)의 iframe 에 넣는 읽기 전용 화면.
// 이름 등록 없이 GET 으로만 열리고(UserGateMiddleware — 상황판과 같은 예외, 허용 대역 검사는 그대로),
// 넣을 수 있는 사이트는 Embed:FrameAncestors 로 정한다(SecurityHeaders 가 /Embed 응답에 frame-ancestors 를 붙인다)
public abstract class EmbedPage : PageModel
{
    protected readonly EmbedService Embed;
    private readonly UpdateService _updates;

    protected EmbedPage(EmbedService embed, UpdateService updates)
    {
        Embed = embed;
        _updates = updates;
    }

    public string BuildId => _updates.Build.Id;

    // 주소의 과제 번호: ?project=12 (상세 주소와 같은 ?id=12 도 받는다)
    [BindProperty(SupportsGet = true, Name = "project")] public int? ProjectParam { get; set; }
    [BindProperty(SupportsGet = true, Name = "id")] public int? IdParam { get; set; }
    public int? ProjectId => ProjectParam ?? IdParam;

    // 간트 칸 단위의 처음 값: 주소의 ?unit=day|week, 없으면 화면별 기본. 보는 사람이 고른 단위는 embed.js 가 브라우저에 기억해 이보다 앞선다
    [BindProperty(SupportsGet = true, Name = "unit")] public string? UnitParam { get; set; }
    protected virtual string FallbackUnit => "day";
    public string DefaultUnit => UnitParam is "day" or "week" ? UnitParam : FallbackUnit;

    // 상황판과 같은 데이터 버전 확인(embed.js 가 1분마다 묻는다). 빌드가 바뀌면 화면 전체를 다시 읽는다
    public IActionResult OnGetStamp() => new JsonResult(new { ok = true, stamp = Embed.Stamp(), build = BuildId });
}
