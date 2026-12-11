using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GanttScheduler.Pages.Groups;

// 프로젝트(과제 묶음) 목록과 새 프로젝트 만들기
public class IndexModel : PageModel
{
    private readonly ProjectService _projects;
    private readonly IClock _clock;

    public IndexModel(ProjectService projects, IClock clock)
    {
        _projects = projects;
        _clock = clock;
    }

    public List<GroupRow> Rows { get; private set; } = new();
    public List<string> Users { get; private set; } = new();
    public DateOnly Today => _clock.Today;
    public string? Error { get; private set; }

    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Owner { get; set; }
    [BindProperty] public DateOnly? TargetDate { get; set; }
    [BindProperty] public string? Description { get; set; }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        try
        {
            var id = await _projects.CreateGroupAsync(new GroupInput(Name, Owner, TargetDate, Description));
            return RedirectToPage("/Groups/Detail", new { id });
        }
        catch (RuleException ex)
        {
            Error = ex.Message;
            await LoadAsync();
            return Page();
        }
    }

    private async Task LoadAsync()
    {
        Rows = await _projects.GroupsAsync();
        Users = await _projects.UserNamesAsync();
    }
}
