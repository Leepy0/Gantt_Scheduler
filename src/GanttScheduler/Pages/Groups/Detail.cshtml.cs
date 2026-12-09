using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GanttScheduler.Pages.Groups;

// 프로젝트 상세: 묶인 과제의 요약 막대(누르면 단계가 펼쳐진다)·과제 간 단계 연결·완료 목표선, 과제 넣고 빼기, 프로젝트 정보 수정·삭제.
// 간트는 화면 JSON(page-data)으로 group.js 가 그리고, 변경은 폼을 보내고 같은 화면으로 돌아온다
public class DetailModel : PageModel
{
    private readonly ProjectService _projects;
    private readonly IClock _clock;

    public DetailModel(ProjectService projects, IClock clock)
    {
        _projects = projects;
        _clock = clock;
    }

    public GroupView Group { get; private set; } = null!;
    public List<GroupCandidate> Candidates { get; private set; } = new();
    public List<string> Users { get; private set; } = new();
    public string DataJson { get; private set; } = "{}";
    public string? Error { get; private set; }
    public bool EditOpen { get; private set; }

    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Owner { get; set; }
    [BindProperty] public DateOnly? TargetDate { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? State { get; set; }
    [BindProperty] public int? Version { get; set; }
    [BindProperty] public int ProjectId { get; set; }
    [BindProperty] public int? ProjectVersion { get; set; }

    public async Task<IActionResult> OnGetAsync(int id) => await LoadAsync(id) ? Page() : NotFound();

    public Task<IActionResult> OnPostEditAsync(int id) =>
        RunAsync(id, () => _projects.UpdateGroupAsync(id, new GroupInput(Name, Owner, TargetDate, Description, State, Version)), edit: true);

    [BindProperty] public List<int> Keep { get; set; } = new();
    [BindProperty] public List<int> Add { get; set; } = new();

    // 과제 넣기·빼기 대화상자: 체크를 푼 묶인 과제는 빼고, 체크한 후보는 넣는다
    public Task<IActionResult> OnPostMembersAsync(int id) => RunAsync(id, () => _projects.SetGroupMembersAsync(id, Keep, Add));

    public Task<IActionResult> OnPostAddAsync(int id) => RunAsync(id, () => _projects.AddToGroupAsync(id, ProjectId, ProjectVersion));

    public Task<IActionResult> OnPostRemoveAsync(int id) => RunAsync(id, () => _projects.RemoveFromGroupAsync(id, ProjectId, ProjectVersion));

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        try
        {
            await _projects.DeleteGroupAsync(id, Version);
            return RedirectToPage("/Groups/Index");
        }
        catch (RuleException ex)
        {
            Error = ex.Message;
            return await LoadAsync(id) ? Page() : NotFound();
        }
    }

    // 변경을 하고 같은 화면으로 돌아간다(새로고침해도 다시 보내지 않게). 규칙 위반은 화면에 그대로 보인다
    private async Task<IActionResult> RunAsync(int id, Func<Task> change, bool edit = false)
    {
        try
        {
            await change();
            return RedirectToPage("/Groups/Detail", new { id });
        }
        catch (RuleException ex)
        {
            Error = ex.Message;
            EditOpen = edit;
            return await LoadAsync(id) ? Page() : NotFound();
        }
    }

    private async Task<bool> LoadAsync(int id)
    {
        var g = await _projects.GroupViewAsync(id);
        if (g == null) return false;
        Group = g;
        Candidates = await _projects.GroupCandidatesAsync();
        Users = await _projects.UserNamesAsync();
        DataJson = AppJson.Serialize(new
        {
            group = new { g.Id, g.Name, g.TargetDate },
            members = g.Members,
            links = g.Links,
            today = _clock.Today,
            holidays = await _projects.HolidaysAsync(),
        });
        return true;
    }
}
