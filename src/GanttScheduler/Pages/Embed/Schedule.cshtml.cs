using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;

namespace GanttScheduler.Pages.Embed;

// 임베드: 과제 하나의 단계 일정 표(열 = 단계, 행 = 계획 일정·완료 일자, 열 색 = 단계 상태)
public class ScheduleModel : EmbedPage
{
    public ScheduleModel(EmbedService embed, UpdateService updates) : base(embed, updates) { }

    public EmbedSchedule? Data { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (ProjectId != null) Data = await Embed.ScheduleAsync(ProjectId.Value);
        if (Data == null) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
