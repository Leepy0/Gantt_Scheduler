using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;

namespace GanttScheduler.Pages.Embed;

// 임베드: 과제 하나의 간트(작업 이름 + 날짜 막대)와 이번 주 변경 목록
public class GanttModel : EmbedPage
{
    public GanttModel(EmbedService embed, UpdateService updates) : base(embed, updates) { }

    public EmbedGantt? Data { get; private set; }

    // 보기의 처음 값: ?view=brief(간략히 — 이전·진행·다음 단계만, 기본)|full(자세히 — 모든 단계). 고른 보기는 embed.js 가 브라우저에 기억해 이보다 앞선다
    [BindProperty(SupportsGet = true, Name = "view")] public string? ViewParam { get; set; }
    public string DefaultView => ViewParam == "full" ? "full" : "brief";

    public async Task<IActionResult> OnGetAsync()
    {
        if (ProjectId != null) Data = await Embed.GanttAsync(ProjectId.Value);
        if (Data == null) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
