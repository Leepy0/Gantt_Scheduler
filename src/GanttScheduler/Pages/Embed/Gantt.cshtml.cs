using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;

namespace GanttScheduler.Pages.Embed;

// 임베드: 과제 하나의 간트(작업 이름 + 날짜 막대)와 이번 주 변경 목록
public class GanttModel : EmbedPage
{
    public GanttModel(EmbedService embed, UpdateService updates) : base(embed, updates) { }

    public EmbedGantt? Data { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (ProjectId != null) Data = await Embed.GanttAsync(ProjectId.Value);
        if (Data == null) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
