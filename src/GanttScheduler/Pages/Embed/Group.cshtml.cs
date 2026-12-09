using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;

namespace GanttScheduler.Pages.Embed;

// 임베드: 프로젝트(과제 묶음) 하나의 간트 — 과제마다 요약 줄과 단계 줄, 완료 목표선, 묶인 과제의 이번 주 변경.
// 주소는 ?group=번호 — ?project= 는 과제 임베드가 과제 번호로 쓰므로 겹치지 않게 따로 둔다
public class GroupModel : EmbedPage
{
    public GroupModel(EmbedService embed, UpdateService updates) : base(embed, updates) { }

    [BindProperty(SupportsGet = true, Name = "group")] public int? GroupParam { get; set; }

    public EmbedGroupGantt? Data { get; private set; }

    // 프로젝트는 과제 여럿의 긴 기간을 보므로 주 단위로 시작한다(프로젝트 상세 간트와 같은 기본)
    protected override string FallbackUnit => "week";

    public async Task<IActionResult> OnGetAsync()
    {
        var id = GroupParam ?? IdParam;
        if (id != null) Data = await Embed.GroupGanttAsync(id.Value);
        if (Data == null) Response.StatusCode = StatusCodes.Status404NotFound;
        return Page();
    }
}
