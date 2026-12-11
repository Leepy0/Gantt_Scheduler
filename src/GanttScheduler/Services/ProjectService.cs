using GanttScheduler.Data;
using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

public record ItemInput(int TypeId, int Quantity, string? Note);

// StageTargets: 등록할 때 함께 정하는 단계 목표일(단계 템플릿 Id 별 — 등록 화면의 목표일 초안을 사람이 고친 값). 수정에서는 쓰지 않는다
// WithTemplateWorks: 등록할 때 유형 템플릿 작업을 함께 만든다(없으면 만든다). 수정에서는 쓰지 않는다
// PasteText: 등록 화면의 '단계·작업 붙여넣기'(CSV). 있으면 유형의 기본 단계·템플릿 작업·StageTargets 대신 붙여 넣은 단계·작업으로 만든다
// CompletePast: 등록할 때 이미 지난 단계(목표일이 오늘 전)를 목표일로 완료 처리한다(Rules.IsPastStage). 수정에서는 쓰지 않는다
public record ProjectInput(
    string? Title, int CategoryId, int LocationId, string? Owner, DateOnly? StartDate,
    string? Vendor, string? Description, List<ItemInput>? Equipments, List<ItemInput>? Containers, int? Version = null,
    List<StageTargetInput>? StageTargets = null, bool? WithTemplateWorks = null, string? PasteText = null, bool CompletePast = false);

// CloseWorks: 완료하면서 남은 작업을 완료일로 닫는다. CascadeWorks: 목표일을 옮길 때 이후 단계의 미착수 작업도 같은 근무일만큼 옮긴다.
// Parallel: 앞 단계와 동시 진행(규칙 23). AutoTarget: 목표일을 작업 일정에 맞춤. 둘 다 null 이면 그대로 둔다(옛 화면 호환)
public record StageInput(
    int ProjectId, int? Id, string? Name, DateOnly? TargetDate, DateOnly? CompletedDate, string? Reason, bool Cascade,
    int? Version = null, bool CloseWorks = false, bool CascadeWorks = false, int? ReasonCode = null,
    bool? Parallel = null, bool? AutoTarget = null);

// ClientToday: 화면(접속한 PC)의 오늘 날짜. 진행률만 올렸을 때 넣는 실적 시작에 쓴다(Rules.UserToday)
// Links: 선행 작업마다 유형·간격(LinkInput). 없으면 Predecessors(id 목록 — 새 연결은 '끝나면 시작'·간격 0, 있던 연결은 유형·간격 유지)를 쓴다
public record WorkInput(
    int? Id, int StageId, string? Title, string? Owner, string? CoOwner,
    DateOnly? PlanStart, DateOnly? PlanEnd, DateOnly? ActualStart, DateOnly? ActualEnd,
    int Progress, string? Note, string? Reason, int? Version = null, List<int>? Predecessors = null, DateOnly? ClientToday = null,
    List<LinkInput>? Links = null, int? ReasonCode = null);

// Mentions: 알릴 사람(사용자 Id). 이름은 공백이 있을 수 있어 본문을 파싱하지 않고 화면이 목록에서 고른 Id 를 보낸다
public record CommentInput(int ProjectId, int? StageId, int? WorkId, string? Text, List<int>? Mentions = null);

// Version: 체크 항목이 속한 단계의 버전 (체크리스트도 단계의 일부라 단계 버전으로 동시 수정을 가린다)
public record CheckInput(int StageId, int? Id, string? Text, int? Version = null);

// LocationId·Owner: 새 과제의 위치(법인 아래 어디든)와 담당. 없으면 원본 위치, 담당은 나
public record CloneInput(int ProjectId, string? Title, DateOnly? StartDate, bool IncludeWorks, int? LocationId = null, string? Owner = null);

public record HolidayView(DateOnly Date, string Name);

// 활동 한 쪽 (최근 순). More: 이보다 오래된 활동이 더 있다 — 화면의 '더 보기'는 마지막 항목의 Id 를 beforeId 로 보낸다
public record ActivityPage(List<ActivityView> Items, bool More);

// 페이지에 심는 JSON 직렬화 옵션 (camelCase)
public static class AppJson
{
    // 한글을 \uXXXX(6바이트)로 바꾸지 않는다. HTML 에 심어도 안전한 문자(<, >, &, ', ")는 이 인코더도 계속 이스케이프한다 —
    // UnsafeRelaxedJsonEscaping 은 그것까지 풀어 <script> 안에 심은 JSON 이 </script> 로 끊길 수 있어 쓰지 않는다
    public static readonly System.Text.Encodings.Web.JavaScriptEncoder Encoder =
        System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All);

    public static readonly System.Text.Json.JsonSerializerOptions Web = new(System.Text.Json.JsonSerializerDefaults.Web) { Encoder = Encoder };
    public static string Serialize(object value) => System.Text.Json.JsonSerializer.Serialize(value, Web);
}

// 내가 화면을 연 뒤 다른 사람이 같은 항목을 먼저 고쳤을 때
public class ConflictException : RuleException
{
    public int ProjectId { get; }
    public ConflictException(int projectId)
        : base("다른 사용자가 먼저 수정함. 최신 내용으로 바꿨으니 확인한 뒤 다시 시도") => ProjectId = projectId;
}

// 과제·단계·작업의 조회와 변경. 변경은 모두 활동 이력을 남긴다 (단계 일정 계획은 ProjectService.Schedule.cs)
public partial class ProjectService
{
    private readonly AppDb _db;
    private readonly IClock _clock;
    private readonly CurrentUser _me;
    private readonly UserService _users;
    private readonly ActivityLog _log;
    private readonly CommentOptions _comments;
    private WorkCalendar? _calendar;
    private List<Holiday>? _holidays;
    private LocationIndex? _locations;

    // log: 활동을 만들고 알림을 계산하는 요청 범위의 기록(첨부 서비스와 같은 것을 쓴다). 시험처럼 따로 만들 때는 비워 두면 새로 만든다
    public ProjectService(AppDb db, IClock clock, CurrentUser me, UserService users, ActivityLog? log = null, CommentOptions? comments = null)
    {
        _db = db;
        _clock = clock;
        _me = me;
        _users = users;
        _log = log ?? new ActivityLog(db, clock, me);
        _comments = comments ?? CommentOptions.Default;
    }

    // ── 조회 ─────────────────────────────────────────────────────────────
    // 기준 정보(위치·공휴일)는 요청 안에서 한 번만 읽는다 — 상세 화면은 뷰 계산(달력)과 화면 데이터(공휴일 목록)가 같은 표를 쓴다.
    // 요청 사이에는 기억하지 않는다(관리 화면의 변경을 따로 무효화할 필요가 없게)

    public async Task<LocationIndex> LocationsAsync() => _locations ??= new(await _db.Locations.AsNoTracking().ToListAsync());

    private async Task<List<Holiday>> HolidayRowsAsync() => _holidays ??= await _db.Holidays.AsNoTracking().ToListAsync();

    public async Task<List<HolidayView>> HolidaysAsync() =>
        (await HolidayRowsAsync()).OrderBy(h => h.Date).Select(h => new HolidayView(h.Date, h.Name)).ToList();

    // 근무일 달력 (요청 안에서는 한 번만 읽는다)
    public async Task<WorkCalendar> CalendarAsync() =>
        _calendar ??= new WorkCalendar((await HolidayRowsAsync()).Select(h => h.Date));

    // 담당자 자동완성용 이름 목록 (이름만 읽는다. 정렬은 예전처럼 메모리에서 — DB 마다 한글 정렬 규칙이 다르다)
    public async Task<List<string>> UserNamesAsync() =>
        (await _db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Name).ToListAsync()).OrderBy(n => n).ToList();

    private IQueryable<Project> Graph() => _db.LiveProjects
        .Include(p => p.Category)
        .Include(p => p.Owner).ThenInclude(o => o!.OrgUnit).ThenInclude(u => u!.Parent)
        .Include(p => p.Stages).ThenInclude(s => s.Works).ThenInclude(w => w.Owner)
        .Include(p => p.Stages).ThenInclude(s => s.Works).ThenInclude(w => w.CoOwner);

    // 과제(단계·작업 포함) — 대시보드/목록/보고 집계용. 규모가 작아 메모리에서 계산한다(DESIGN 6장).
    // filter: 두 DB 에서 똑같이 번역되는 단순 조건만 붙인다(상태 같음, 기간 안 활동 존재 등). 판정 규칙(지연 등)은 메모리에서
    // withLinks: 작업 의존(Links)도 읽는다 — 대시보드·목록의 위험 판정(전진 계산)이 쓴다
    public async Task<List<Project>> AllAsync(Func<IQueryable<Project>, IQueryable<Project>>? filter = null, bool withLinks = false)
    {
        IQueryable<Project> q = Graph();
        if (withLinks) q = q.Include(p => p.Links);
        if (filter != null) q = filter(q);
        return await q.AsNoTracking().AsSplitQuery().ToListAsync();
    }

    // 상세 화면·내보내기용 그래프 (읽기 전용 — 추적하지 않는다). 활동은 따로 나눠 읽는다(ActivitiesAsync)
    public async Task<Project?> LoadAsync(int id) =>
        await Graph()
            .Include(p => p.CreatedBy)
            .Include(p => p.Stages).ThenInclude(s => s.Checks).ThenInclude(c => c.DoneBy)
            .Include(p => p.Links)
            .Include(p => p.Equipments).ThenInclude(e => e.EquipmentType).ThenInclude(t => t!.Parent)
            .Include(p => p.Containers).ThenInclude(c => c.ContainerType)
            .Include(p => p.Attachments).ThenInclude(a => a.UploadedBy)
            .AsNoTracking()
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == id);

    // 과제 수정 화면용: 기본 정보와 기기·용기 내역만 (단계·작업·활동은 읽지 않는다)
    public async Task<Project?> LoadInfoAsync(int id) =>
        await _db.LiveProjects
            .Include(p => p.Category)
            .Include(p => p.Owner)
            .Include(p => p.Equipments)
            .Include(p => p.Containers)
            .AsNoTracking()
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == id);

    // 상세 화면 한 번에 싣는 활동 수. 나머지는 '더 보기'(ActivitiesAsync)로 나눠 받는다
    public const int ActivityPageSize = 50;
    public const int ActivityPageMax = 200;

    // 상세 화면 데이터. 저장 직후 응답에도 쓰므로 추적하지 않고 DB 에서 새로 읽는다(변경에 쓴 추적 그래프를 다시 쓰지 않는다).
    // activityLimit: 싣는 최근 활동 수 — null 이면 전부(Excel 내보내기)
    // since: 이 시각 뒤에 다른 사람이 남긴 활동을 '새 활동'으로 표시한다(상세를 열 때 — OpenAsync)
    // compare: '계획 일정 대비'를 셀 차수(없거나 최신이면 최신 차수 — 저장된 계획 일정 열)
    public async Task<ProjectView?> ViewAsync(int id, int? activityLimit = ActivityPageSize, DateTime? since = null, int? compare = null)
    {
        var p = await LoadAsync(id);
        if (p == null) return null;
        var rounds = await BaselinesAsync(id);
        var compared = await CompareWithAsync(p, compare, rounds);
        var view = Views.Project(p, _clock.Today, await LocationsAsync(), detail: true, calendar: await CalendarAsync(),
            crossLinks: await CrossLinksAsync(p.Stages.Select(s => s.Id).ToList()));
        // 묶인 프로젝트 이름(머리의 링크) — 묶인 과제만 한 번 더 읽는다(GroupId 는 FK 없는 참조라 Include 할 수 없다)
        var groupName = p.GroupId is int gid
            ? await _db.ProjectGroups.AsNoTracking().Where(g => g.Id == gid).Select(g => g.Name).FirstOrDefaultAsync() : null;
        // 활동은 과제 그래프에 싣지 않고 따로 센다·읽는다. 오래된 대형 과제는 활동이 수천 건이라 변경할 때마다 전부 보내면 응답이 무겁다
        var acts = _db.Activities.AsNoTracking().Where(a => a.ProjectId == id);
        var total = await acts.CountAsync();
        // 목표일 변경은 결정 단위로 센다(연쇄 이동 묶음은 1회 — Rules.DecisionCount). 묶음 번호만 읽는다
        var targetChanges = Rules.DecisionCount(await acts.Where(a => a.Type == ActivityType.TargetChanged).Select(a => a.BatchId).ToListAsync());
        var recent = await DecorateAsync(id, await ActivityRowsAsync(acts, activityLimit), since);
        // 삭제 단추는 지울 수 있는 사람에게만 보인다 — 서비스의 검사와 같은 판정(Rules.CanDelete…)을 지금 사용자로 계산해 싣는다
        var userId = _me.User?.Id;
        var files = p.Attachments.ToDictionary(a => a.Id);
        return view with
        {
            GroupId = groupName == null ? null : p.GroupId,
            GroupName = groupName,
            CanDelete = Rules.CanDeleteProject(p, userId, _me.IsAdmin),
            CanRebaseline = Rules.CanRebaseline(p, userId, _me.IsAdmin),
            Attachments = view.Attachments?.Select(a => a with
            {
                CanDelete = files.TryGetValue(a.Id, out var f) && Rules.CanDeleteAttachment(f, p.OwnerId, userId, _me.IsAdmin),
            }).ToList(),
            Activities = recent,
            ActivityTotal = total,
            TargetChanges = targetChanges,
            Baselines = rounds,
            CompareNo = compared,
        };
    }

    // 활동 나눠 받기: 최근 순(At, Id 내림차순)으로 beforeId 다음부터 take 건. workId 를 주면 그 작업의 활동만(작업 시트의 진행 내용).
    // 과제가 없으면 null. 화면의 '더 보기'와 작업 시트가 쓴다. filter: 활동 탭의 종류·단계·검색, since: '새 활동' 표시 기준
    public async Task<ActivityPage?> ActivitiesAsync(int projectId, int? beforeId = null, int? workId = null, int take = ActivityPageSize,
                                                     ActivityFilter? filter = null, DateTime? since = null)
    {
        take = Math.Clamp(take, 1, ActivityPageMax);
        var q = _db.LiveActivities.AsNoTracking().Where(a => a.ProjectId == projectId);
        if (workId != null) q = q.Where(a => a.WorkItemId == workId);
        q = ApplyFilter(q, filter);
        if (beforeId != null)
        {
            // 커서: 그 활동보다 뒤(오래된) 것. 시각이 같으면 Id 로 가른다 — 한 번에 남긴 활동(같은 시각)이 쪽 경계에서 빠지거나 겹치지 않게
            var cursor = await _db.Activities.AsNoTracking().Where(a => a.Id == beforeId.Value && a.ProjectId == projectId)
                .Select(a => new { a.At, a.Id }).FirstOrDefaultAsync();
            if (cursor == null) return await _db.LiveProjects.AnyAsync(p => p.Id == projectId) ? new ActivityPage(new(), false) : null;
            q = q.Where(a => a.At < cursor.At || (a.At == cursor.At && a.Id < cursor.Id));
        }
        var rows = await FilteredRowsAsync(q, filter, take + 1);
        if (rows.Count == 0 && beforeId == null && !await _db.LiveProjects.AnyAsync(p => p.Id == projectId)) return null;
        var more = rows.Count > take;
        return new ActivityPage(await DecorateAsync(projectId, more ? rows.Take(take).ToList() : rows, since), more);
    }

    // 활동 행을 화면 모델로 (필요한 열만 읽는다 — 과제·사용자 엔티티를 통째로 만들지 않는다)
    private static async Task<List<ActivityView>> ActivityRowsAsync(IQueryable<Activity> q, int? take)
    {
        var ordered = q.OrderByDescending(a => a.At).ThenByDescending(a => a.Id);
        var rows = await (take == null ? ordered : ordered.Take(take.Value))
            .Select(a => new { a.Id, a.Type, a.Text, a.Reason, User = a.User!.Name, a.At, a.StageId, a.WorkItemId, a.UserId, a.EditedAt, a.DeletedAt, a.NewValue })
            .ToListAsync();
        return rows.Select(a => new ActivityView(a.Id, Views.Key(a.Type), a.Text, a.Reason, a.User ?? "", a.At, a.StageId, a.WorkItemId)
        {
            Kind = Reporting.KindOf(a.Type),
            UserId = a.UserId,
            EditedAt = a.EditedAt,
            Deleted = a.DeletedAt != null,
            Ref = a.Type == ActivityType.CommentChanged && int.TryParse(a.NewValue, out var target) ? target : null,
        }).ToList();
    }

    // 과제가 마지막으로 바뀐 시각만 읽는다. 열려 있는 상세 화면이 1분마다 물어 다른 사람의 변경을 알아챈다(없으면 null)
    public async Task<DateTime?> StampAsync(int id)
    {
        var row = await _db.LiveProjects.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.UpdatedAt }).FirstOrDefaultAsync();
        return row?.UpdatedAt;
    }

    // 변경용 그래프 (추적): 단계 → 작업·체크리스트, 의존 관계만. 규칙(상태·밀기·검증)이 쓰는 것은 이것뿐이다.
    // 활동·첨부·담당자 이름은 읽지 않는다 — 활동은 읽지 않은 컬렉션에 Add 만 해도 저장할 때 INSERT 된다.
    // withItems: 과제 정보 수정·복제처럼 유형·기기·용기 내역이 필요한 변경만
    private async Task<Project?> LoadForChangeAsync(int id, bool withItems = false)
    {
        IQueryable<Project> q = _db.LiveProjects
            .Include(p => p.Stages).ThenInclude(s => s.Works)
            .Include(p => p.Stages).ThenInclude(s => s.Checks)
            .Include(p => p.Links);
        if (withItems)
            q = q.Include(p => p.Category).Include(p => p.Equipments).Include(p => p.Containers);
        return await q.AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id);
    }

    private async Task<Project> RequireAsync(int id, bool withItems = false) =>
        await LoadForChangeAsync(id, withItems) ?? throw new RuleException("과제를 찾을 수 없음. 삭제되었을 수 있음");

    // ── 과제 ─────────────────────────────────────────────────────────────

    public async Task<int> CreateAsync(ProjectInput input)
    {
        var p = await BuildProjectAsync(input);
        _db.Projects.Add(p);
        await _db.SaveChangesAsync();
        // 지난 단계 완료는 단계 Id 가 정해진 뒤에 한다 — 완료 활동·닫는 작업 활동이 단계·작업을 가리키게(상세 화면의 단계 완료와 같은 기록).
        // 검사할 것이 없는 변경이라(목표일·체크·작업 닫기) 두 번째 저장이 규칙으로 거절되지 않는다
        if (input.CompletePast && CompletePastStages(p)) await _db.SaveChangesAsync();
        return p.Id;
    }

    // 등록할 때 이미 지난 단계를 완료한다: 목표일이 오늘 전인 단계를 순서대로(앞에서부터 이어진 만큼) 목표일로 완료하고 남은 작업을 닫는다.
    // 지난 일을 옮겨 적는 과제라 체크리스트도 끝난 것으로 본다. 활동은 상세에서 단계를 완료할 때와 같다(묶음 하나)
    private bool CompletePastStages(Project p)
    {
        var today = _clock.Today;
        var past = Rules.PastStages(p, today);
        if (past.Count == 0) return false;
        var batch = Guid.NewGuid();
        foreach (var s in past)
        {
            foreach (var c in s.Checks.Where(c => !c.IsDone)) c.IsDone = true;
            SetCompleted(p, s, s.TargetDate, closeWorks: true, batch);
        }
        SyncState(p);
        p.Version++;
        return true;
    }

    // 새 과제를 만들되 저장하지 않는다 — 등록(CreateAsync)과 Excel 가져오기(ImportAsync)가 같은 검증·규칙을 쓴다.
    // 호출한 쪽이 _db.Projects.Add 하고 SaveChanges 한다(가져오기는 여러 과제를 한 번에 저장해 하나라도 틀리면 아무것도 남지 않게).
    // createdText: 등록 활동 문구(가져오기는 출처를 적는다)
    private async Task<Project> BuildProjectAsync(ProjectInput input, string createdText = "과제 등록")
    {
        var title = Text(input.Title, Limits.ProjectTitle, "과제명", "title", required: true)!;
        var category = await CategoryForCreateAsync(input.CategoryId)
            ?? throw new RuleException("과제 유형 선택", "categoryId");
        var (corp, loc) = await ResolveLocationAsync(input.LocationId);
        if (input.StartDate != null) Rules.ValidateStartDate(input.StartDate.Value, _clock.Today);
        var owner = await _users.ResolveAsync(input.Owner) ?? _me.User!;
        var now = _clock.UtcNow;

        var p = new Project
        {
            Title = title,
            CategoryId = category.Id,
            CorporationId = corp.Id,
            LocationId = loc.Id,
            OwnerId = owner.Id,
            State = ProjectState.Active,
            StartDate = input.StartDate ?? _clock.Today,
            Vendor = Text(input.Vendor, Limits.VendorName, "협력사", "vendor"),
            Description = Text(input.Description, Limits.Description, "설명", "description"),
            CreatedAt = now,
            CreatedById = _me.Id,
            UpdatedAt = now,
        };
        // 아직 저장 전인 새 담당자(Id 0)는 내비게이션으로 연결해 과제와 함께 저장한다
        if (owner.Id == 0) p.Owner = owner;

        // CSV 붙여넣기(ProjectService.Paste): 붙여 넣은 단계·작업으로 만들고 기본 단계·템플릿 작업은 쓰지 않는다
        var pasted = !string.IsNullOrWhiteSpace(input.PasteText);
        if (pasted)
        {
            var (plans, _) = await BuildPastedStagesAsync(p, category, input.PasteText, apply: true);
            await ApplyItemsAsync(p, category.Kind, input);
            p.Activities.Add(NewActivity(ActivityType.Created, createdText + " (단계·작업 표)"));
            var pasteBatch = Guid.NewGuid();
            foreach (var x in plans.Where(x => x.Stage!.TargetDate != null))
                p.Activities.Add(NewActivity(ActivityType.Edited, $"[{x.Name}] 목표일 설정 {Fmt(x.Stage!.TargetDate)}" + (x.Stage.AutoTarget ? " (작업 일정에 맞춤)" : ""),
                    newValue: Fmt(x.Stage.TargetDate), batch: pasteBatch));
            // 담당을 비운 작업은 과제 담당이 맡는다(템플릿 작업과 같다)
            foreach (var w in Rules.AllWorks(p).Where(w => w.Owner == null && w.OwnerId == null))
            {
                if (owner.Id == 0) w.Owner = owner; else w.OwnerId = owner.Id;
            }
            return p;
        }

        // 단계 템플릿(체크리스트 포함)을 그 시점 그대로 복사 — 이후 템플릿이 바뀌어도 기존 과제는 영향 없음.
        // 등록 화면에서 정한 목표일(초안을 사람이 확인한 값)이 있으면 함께 넣는다
        var targets = InitialTargets(input.StageTargets);
        var targeted = new List<Stage>();
        var templates = category.StageTemplates.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        foreach (var t in templates)
        {
            var stage = new Stage { Name = t.Name, Kind = t.Kind, SortOrder = t.SortOrder, Parallel = t.Parallel && templates[0] != t };
            foreach (var c in t.CheckItems.OrderBy(c => c.SortOrder))
                stage.Checks.Add(new CheckItem { Text = c.Text, SortOrder = c.SortOrder });
            if (targets.TryGetValue(t.Id, out var target))
            {
                Rules.ValidateDate(target, p.StartDate, $"'{t.Name}' 목표일", $"stageTargets.{t.Id}");
                stage.TargetDate = target;
                targeted.Add(stage);
            }
            p.Stages.Add(stage);
        }

        await ApplyItemsAsync(p, category.Kind, input);
        p.Activities.Add(NewActivity(ActivityType.Created, createdText));
        // 처음 정하는 목표일이므로 사유 없이 기록만 남긴다(규칙 5). 단계 Id 는 저장 뒤에 정해지므로 단계명으로 남긴다
        var initial = Guid.NewGuid();
        foreach (var stage in targeted)
            p.Activities.Add(NewActivity(ActivityType.Edited, $"[{stage.Name}] 목표일 설정 {Fmt(stage.TargetDate)}", newValue: Fmt(stage.TargetDate), batch: initial));

        if (input.WithTemplateWorks ?? true)
            await AddTemplateWorksAsync(p, templates, owner, initial);
        return p;
    }

    // 등록할 때 읽는 유형(단계 템플릿·체크리스트·템플릿 작업). 가져오기는 여러 과제가 같은 유형을 쓰므로 요청 안에서 한 번만 읽는다
    private readonly Dictionary<int, Category?> _createCategories = new();

    private async Task<Category?> CategoryForCreateAsync(int id)
    {
        if (_createCategories.TryGetValue(id, out var cached)) return cached;
        var category = await _db.Categories.AsNoTracking()
            .Include(c => c.StageTemplates).ThenInclude(t => t.CheckItems)
            .Include(c => c.StageTemplates).ThenInclude(t => t.Works)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == id);
        return _createCategories[id] = category;
    }

    // 유형 템플릿 작업을 단계마다 만든다(규칙 9 — 등록 시점 복사). 시작은 단계 시작 기준일(Rules.StageStarts — 첫 단계는 착수일,
    // 이후는 앞 단계 목표일 다음 근무일)에서 시작 근무일만큼 뒤, 기간은 근무일. 앞 단계 목표일은 등록에서 정한 값이고, 정하지 않았으면
    // 기본 기간 초안(DraftTargets)을 쓴다 — 목표일을 비워 둔 과제도 작업이 착수일에 몰리지 않게. 담당은 과제 담당.
    // 템플릿 선행은 '끝나면 시작' 연결이 되고, 템플릿 값이 서로 어긋나 생기는 위반은 밀기로 정리한다(복제와 같다)
    private async Task AddTemplateWorksAsync(Project p, List<StageTemplate> templates, AppUser owner, Guid batch)
    {
        if (!templates.Any(t => t.Works.Count > 0)) return;
        var cal = await CalendarAsync();
        var stages = p.Stages.OrderBy(s => s.SortOrder).ToList();
        var fixedAt = new Dictionary<int, DateOnly?>();
        for (var i = 0; i < stages.Count; i++)
            if (stages[i].TargetDate != null) fixedAt[i] = stages[i].TargetDate;
        var flags = Rules.ParallelFlags(stages);
        var targets = Rules.DraftTargets(p.StartDate, templates.Select(t => t.DefaultWorkDays).ToList(), cal, fixedAt, flags);
        var starts = Rules.StageStarts(p.StartDate, targets, cal, flags);

        var created = new List<WorkItem>();
        var map = new Dictionary<int, WorkItem>();
        for (var i = 0; i < templates.Count; i++)
        {
            foreach (var tw in templates[i].Works.OrderBy(w => w.SortOrder).ThenBy(w => w.Id))
            {
                var (start, end) = Rules.PlaceTemplateWork(starts[i], tw.OffsetWorkDays, tw.DurationWorkDays, cal);
                var w = new WorkItem { Title = tw.Title, PlanStart = start, PlanEnd = end, CreatedAt = _clock.UtcNow };
                if (owner.Id == 0) w.Owner = owner; else w.OwnerId = owner.Id;
                stages[i].Works.Add(w);
                map[tw.Id] = w;
                created.Add(w);
            }
        }
        foreach (var t in templates)
            foreach (var tw in t.Works)
                if (tw.PredecessorTemplateWorkId is int pred && map.TryGetValue(pred, out var from) && map.TryGetValue(tw.Id, out var to) && from != to)
                    p.Links.Add(new WorkLink { Predecessor = from, Successor = to, Type = LinkType.FS, LagDays = 0 });

        var fixes = Rules.Reschedule(p, cal);
        foreach (var m in fixes)
        {
            m.Work.PlanStart = m.NewStart;
            m.Work.PlanEnd = m.NewEnd;
        }
        foreach (var w in created)
        {
            Rules.ValidateDate(w.PlanStart, p.StartDate, $"템플릿 작업 '{w.Title}' 의 목표 시작일", "templateWorks");
            Rules.ValidateDate(w.PlanEnd, p.StartDate, $"템플릿 작업 '{w.Title}' 의 목표 종료일", "templateWorks");
        }
        foreach (var s in stages)
            foreach (var w in s.Works)
                p.Activities.Add(NewActivity(ActivityType.WorkAdded, $"[{s.Name}] 작업 추가: {w.Title} (유형 템플릿)", batch: batch));
    }

    public async Task UpdateAsync(int id, ProjectInput input)
    {
        var title = Text(input.Title, Limits.ProjectTitle, "과제명", "title", required: true)!;
        var (corp, loc) = await ResolveLocationAsync(input.LocationId);
        var p = await RequireAsync(id, withItems: true);
        CheckVersion(input.Version, p.Version, p.Id);
        // 수정 화면에서 비운 담당자·착수일은 '그대로 두기'가 아니라 입력 누락이다 — 예전에는 아무 말 없이 무시해 저장된 줄 알았다
        if (input.StartDate == null) throw new RuleException("착수일 입력", "startDate");
        if (input.StartDate != null && p.StartDate != input.StartDate.Value)
        {
            // 착수일이 일정 범위의 기준이므로, 옮긴 착수일 기준으로 기존 일정이 범위 밖이 되면 막는다(연도 오타를 여기서 잡는다)
            Rules.ValidateStartDate(input.StartDate.Value, _clock.Today);
            if (Rules.FirstOutOfRange(p, input.StartDate.Value) is { } outside)
            {
                var (min, max) = Rules.DateRange(input.StartDate.Value);
                throw new RuleException($"착수일을 {Fmt(input.StartDate)}(으)로 바꾸면 기존 일정 {Fmt(outside)} 이(가) 허용 범위({Fmt(min)} ~ {Fmt(max)})를 벗어남", "startDate");
            }
        }
        if (string.IsNullOrWhiteSpace(input.Owner)) throw new RuleException("담당자 입력", "owner");
        var owner = await _users.ResolveAsync(input.Owner, keepId: p.OwnerId);

        var changed = new List<string>();
        if (p.Title != title) { changed.Add("과제명"); p.Title = title; }
        if (p.LocationId != loc.Id) { changed.Add("위치"); p.CorporationId = corp.Id; p.LocationId = loc.Id; }
        if (owner != null && p.OwnerId != owner.Id) { changed.Add($"담당자 → {owner.Name}"); p.Owner = owner; if (owner.Id != 0) p.OwnerId = owner.Id; }
        if (input.StartDate != null && p.StartDate != input.StartDate.Value) { changed.Add($"착수일 → {Fmt(input.StartDate)}"); p.StartDate = input.StartDate.Value; }
        var vendor = Text(input.Vendor, Limits.VendorName, "협력사", "vendor");
        if (p.Vendor != vendor) { changed.Add("협력사"); p.Vendor = vendor; }
        var desc = Text(input.Description, Limits.Description, "설명", "description");
        if (p.Description != desc) { changed.Add("설명"); p.Description = desc; }

        // 지금 유형의 성격 쪽 내역만 바꾼다. 화면은 그 쪽 내역만 보이고 보내므로, 반대쪽(예전 성격의 내역)이나 일반 유형의 내역을
        // 지우면 아무도 모르게 사라진다 — 그대로 둔다
        var before = ItemsSignature(p);
        var kind = p.Category?.Kind ?? CategoryKind.General;
        if (kind == CategoryKind.Automation)
        {
            _db.ProjectEquipments.RemoveRange(p.Equipments);
            p.Equipments.Clear();
        }
        else if (kind == CategoryKind.Container)
        {
            _db.ProjectContainers.RemoveRange(p.Containers);
            p.Containers.Clear();
        }
        await ApplyItemsAsync(p, kind, input);
        if (before != ItemsSignature(p)) changed.Add(kind == CategoryKind.Container ? "용기 내역" : "기기 내역");

        if (changed.Count > 0)
        {
            var edited = NewActivity(ActivityType.Edited, "과제 정보 수정: " + string.Join(", ", changed));
            p.Activities.Add(edited);
            // 새 담당자에게도 알린다(이전 담당자는 저장 전 과제 담당으로 받는다)
            _log.Involve(edited, owner?.Id, NotifyKinds.Project);
        }
        p.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
    }

    private static string ItemsSignature(Project p) =>
        string.Join("|", p.Equipments.Select(e => $"E{e.EquipmentTypeId}:{e.Quantity}:{e.Note}"))
        + "/" + string.Join("|", p.Containers.Select(e => $"C{e.ContainerTypeId}:{e.Quantity}:{e.Note}"));

    private async Task ApplyItemsAsync(Project p, CategoryKind kind, ProjectInput input)
    {
        // 내역이 없으면(가져오기 등) 종류 목록을 읽지 않는다
        if (kind == CategoryKind.Automation && input.Equipments is { Count: > 0 })
        {
            var valid = (await _db.EquipmentTypes.AsNoTracking().ToListAsync()).Select(t => t.Id).ToHashSet();
            foreach (var item in input.Equipments ?? new())
            {
                if (item.TypeId == 0 && item.Quantity == 0) continue;   // 빈 행은 건너뜀
                if (!valid.Contains(item.TypeId)) throw new RuleException("기기 종류 선택", "equipments");
                if (item.Quantity < 1) throw new RuleException("기기 수량은 1 이상으로 입력", "equipments");
                p.Equipments.Add(new ProjectEquipment { EquipmentTypeId = item.TypeId, Quantity = item.Quantity, Note = Text(item.Note, Limits.ItemNote, "비고", "equipments") });
            }
        }
        else if (kind == CategoryKind.Container && input.Containers is { Count: > 0 })
        {
            var valid = (await _db.ContainerTypes.AsNoTracking().ToListAsync()).Select(t => t.Id).ToHashSet();
            foreach (var item in input.Containers ?? new())
            {
                if (item.TypeId == 0 && item.Quantity == 0) continue;
                if (!valid.Contains(item.TypeId)) throw new RuleException("용기 종류 선택", "containers");
                if (item.Quantity < 1) throw new RuleException("용기 수량은 1 이상으로 입력", "containers");
                p.Containers.Add(new ProjectContainer { ContainerTypeId = item.TypeId, Quantity = item.Quantity, Note = Text(item.Note, Limits.ItemNote, "비고", "containers") });
            }
        }
    }

    private async Task<(Location Corp, Location Loc)> ResolveLocationAsync(int locationId)
    {
        var index = await LocationsAsync();
        var loc = index.Get(locationId) ?? throw new RuleException("법인 선택", "locationId");
        var corp = index.CorporationOf(locationId) ?? loc;
        return (corp, loc);
    }

    public async Task SetStateAsync(int id, ProjectState state, string? reason, int? version = null)
    {
        var p = await RequireAsync(id);
        CheckVersion(version, p.Version, p.Id);
        if (state == ProjectState.Done)
            throw new RuleException("완료 상태는 모든 단계를 완료하면 자동으로 바뀜");
        if (p.State == state) return;

        reason = Text(reason, Limits.Reason, "사유", "reason");
        if ((state == ProjectState.Hold || state == ProjectState.Dropped) && reason == null)
            throw new RuleException("보류·중단은 사유 입력", "reason");

        var old = p.State;
        p.State = state;
        // 중단 처리일은 지금 중단한 날이다 — 앞서 완료로 남은 종료일을 이어 쓰지 않게 비우고 SyncState 가 오늘로 채운다
        if (state == ProjectState.Dropped) p.ClosedOn = null;
        p.Activities.Add(NewActivity(ActivityType.StateChanged, $"상태 변경: {Views.Label(old)} → {Views.Label(state)}", reason));
        SyncState(p);
        p.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
    }

    // 과제를 휴지통으로 보낸다(표시만 — 단계·작업·첨부·활동은 그대로 두고 모든 조회에서 뺀다). 영구 삭제는 ProjectService.Trash.cs.
    // 과제 간 단계 연결도 남겨 두고 위반 계산에서만 뺀다 — 복원하면 그대로 돌아온다. version: 화면이 본 과제 버전(없으면 확인하지 않음)
    public async Task DeleteAsync(int id, string? reason = null, int? version = null)
    {
        var p = await _db.LiveProjects.FirstOrDefaultAsync(x => x.Id == id)
            ?? throw new RuleException("과제를 찾을 수 없음. 삭제되었을 수 있음");
        if (!Rules.CanDeleteProject(p, _me.User?.Id, _me.IsAdmin))
            throw new RuleException("과제 삭제는 담당자·등록자 또는 관리자만 할 수 있음");
        CheckVersion(version, p.Version, p.Id);
        reason = Text(reason, Limits.Reason, "사유", "reason");
        p.DeletedAt = _clock.UtcNow;
        p.DeletedById = _me.Id;
        p.DeleteReason = reason;
        p.Activities.Add(NewActivity(ActivityType.ProjectDeleted, "과제 삭제 (휴지통으로 보냄)", reason));
        p.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
    }

    // 지금의 목표 일정을 계획 일정으로 고정한다. 이후의 변경은 계획 일정 대비 며칠 밀렸는지로 보여 준다.
    // 다시 확정하면 '계획 일정 대비 +n일'이 0 으로 돌아가 지연 기록이 사라지므로 담당자·관리자만, 사유를 받아서 하고
    // 직전·새 종료일을 OldValue/NewValue 로 남긴다(누가 언제 무엇을 지웠는지 이력으로 추적)
    public async Task SetBaselineAsync(int id, string? reason = null, int? version = null)
    {
        var p = await RequireAsync(id);
        CheckVersion(version, p.Version, p.Id);
        var again = p.BaselineAt != null;
        reason = Text(reason, Limits.Reason, "사유", "reason");
        if (again)
        {
            if (!Rules.CanRebaseline(p, _me.User?.Id, _me.IsAdmin))
                throw new RuleException("계획 일정 다시 확정은 과제 담당자 또는 관리자만 할 수 있음");
            if (reason == null) throw new RuleException("계획 일정을 다시 확정하는 사유 입력", "reason");
        }
        var oldEnd = Rules.BaselineEnd(p);
        var newEnd = Rules.EndTarget(p);
        foreach (var s in p.Stages)
        {
            s.BaselineDate = s.TargetDate;
            foreach (var w in s.Works)
            {
                w.BaselineStart = w.PlanStart;
                w.BaselineEnd = w.PlanEnd;
            }
        }
        p.BaselineAt = _clock.UtcNow;
        // 덮어쓰기 전 계획 일정은 차수 이력에 남는다 — 확정할 때마다 새 차수(규칙 12)
        var round = await AddBaselineRoundAsync(p, reason);
        p.Activities.Add(NewActivity(ActivityType.BaselineSet,
            again ? $"계획 일정 다시 확정 ({round.No}차, 목표 종료 {Fmt(oldEnd)} → {Fmt(newEnd)})" : $"계획 일정 확정 ({round.No}차, 목표 종료 {Fmt(newEnd)})", reason,
            oldValue: again ? Fmt(oldEnd) : null, newValue: Fmt(newEnd)));
        p.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
    }

    // 과제 복제: 단계·체크리스트·작업·의존 관계·내역을 복사하고, 날짜는 원본 착수일로부터의 근무일 거리 그대로 새 착수일에 맞춰 옮긴다.
    // 달력 일수로 옮기면 요일이 바뀌어 주말에 놓이거나 근무일 기간이 줄고 의존 위반이 생긴다.
    // 실적·진행률·활동·첨부·계획 일정은 복사하지 않는다
    public async Task<int> CloneAsync(CloneInput input)
    {
        var src = await RequireAsync(input.ProjectId, withItems: true);
        var title = Text(input.Title, Limits.ProjectTitle, "과제명", "title", required: true)!;
        var start = input.StartDate ?? _clock.Today;
        Rules.ValidateStartDate(start, _clock.Today);
        // 다른 라인·법인에 같은 과제를 펼치는 일이 많다 — 위치·담당을 함께 정한다(사용 중지된 위치는 고를 수 없다)
        var (corpId, locId) = (src.CorporationId, src.LocationId);
        if (input.LocationId is int wanted && wanted != src.LocationId)
        {
            var (corp, loc) = await ResolveLocationAsync(wanted);
            if (!loc.IsActive || !corp.IsActive) throw new RuleException("사용 중지된 위치. 다른 위치 선택", "locationId");
            (corpId, locId) = (corp.Id, loc.Id);
        }
        var owner = string.IsNullOrWhiteSpace(input.Owner) ? _me.User! : (await _users.ResolveAsync(input.Owner))!;
        var cal = await CalendarAsync();
        var now = _clock.UtcNow;
        DateOnly Shift(DateOnly d) => cal.Shift(d, cal.NextWorkingDay(src.StartDate), cal.NextWorkingDay(start));

        var p = new Project
        {
            Title = title, CategoryId = src.CategoryId, CorporationId = corpId, LocationId = locId,
            OwnerId = owner.Id, State = ProjectState.Active, StartDate = start,
            Vendor = src.Vendor, Description = src.Description,
            CreatedAt = now, CreatedById = _me.Id, UpdatedAt = now,
        };
        // 저장 전인 새 담당자(Id 0)는 내비게이션으로 연결해 함께 저장한다
        if (owner.Id == 0) p.Owner = owner;

        var map = new Dictionary<int, WorkItem>();
        foreach (var s in Rules.Ordered(src))
        {
            var stage = new Stage
            {
                Name = s.Name, Kind = s.Kind, SortOrder = s.SortOrder, TargetDate = s.TargetDate == null ? null : Shift(s.TargetDate.Value),
                Parallel = s.Parallel, AutoTarget = s.AutoTarget && input.IncludeWorks,    // 작업을 빼고 복제하면 맞출 작업이 없다
            };
            foreach (var c in s.Checks.OrderBy(c => c.SortOrder).ThenBy(c => c.Id))
                stage.Checks.Add(new CheckItem { Text = c.Text, SortOrder = c.SortOrder });
            if (input.IncludeWorks)
            {
                foreach (var w in s.Works.OrderBy(w => w.Id))
                {
                    // 시작은 휴일이면 다음 근무일 자리로 보고 옮긴 뒤 근무일 기간을 그대로 놓는다
                    var (planStart, planEnd) = Rules.Place(Shift(cal.NextWorkingDay(w.PlanStart)), Rules.WorkDays(w, cal), cal);
                    var copy = new WorkItem
                    {
                        Title = w.Title, OwnerId = w.OwnerId, CoOwnerId = w.CoOwnerId, Note = w.Note,
                        PlanStart = planStart, PlanEnd = planEnd, CreatedAt = now,
                    };
                    map[w.Id] = copy;
                    stage.Works.Add(copy);
                }
            }
            p.Stages.Add(stage);
        }
        foreach (var l in src.Links)
        {
            if (map.TryGetValue(l.PredecessorId, out var from) && map.TryGetValue(l.SuccessorId, out var to))
                p.Links.Add(new WorkLink { Predecessor = from, Successor = to, LagDays = l.LagDays, Type = l.Type });
        }
        foreach (var e in src.Equipments)
            p.Equipments.Add(new ProjectEquipment { EquipmentTypeId = e.EquipmentTypeId, Quantity = e.Quantity, Note = e.Note });
        foreach (var c in src.Containers)
            p.Containers.Add(new ProjectContainer { ContainerTypeId = c.ContainerTypeId, Quantity = c.Quantity, Note = c.Note });

        // 원본에 남아 있던 의존 위반(공휴일 추가 등으로 생긴)은 복제본에 넘기지 않는다
        var fixes = Rules.Reschedule(p, cal);
        foreach (var m in fixes)
        {
            m.Work.PlanStart = m.NewStart;
            m.Work.PlanEnd = m.NewEnd;
        }
        if (Rules.FirstOutOfRange(p, start) is { } outside)
            throw new RuleException($"원본 일정을 옮기면 {Fmt(outside)} 이(가) 허용 범위를 벗어남. 착수일을 다시 확인", "startDate");

        p.Activities.Add(NewActivity(ActivityType.Cloned, $"과제 등록 (복제 원본: {src.Title})" + (fixes.Count > 0 ? $" — 의존 관계에 맞춰 작업 {fixes.Count}건 일정 조정" : "")));
        _db.Projects.Add(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    // ── 단계 ─────────────────────────────────────────────────────────────

    public async Task SaveStageAsync(StageInput input) => await SaveStageCoreAsync(input);

    // 저장한 단계를 돌려준다(표 편집이 새 단계의 Id 로 그 아래 작업을 넣는다)
    private async Task<Stage> SaveStageCoreAsync(StageInput input)
    {
        var name = Text(input.Name, Limits.StageName, "단계명", "name", required: true)!;
        var reason = Text(input.Reason, Limits.Reason, "사유", "reason");
        using var reasonCode = await UseReasonCodeAsync(input.ReasonCode);
        var p = await RequireAsync(input.ProjectId);
        Stage saved;

        if (input.Id == null)
        {
            Rules.ValidateDate(input.TargetDate, p.StartDate, "목표일", "targetDate");
            Rules.ValidateDate(input.CompletedDate, p.StartDate, "완료일", "completedDate");
            var order = p.Stages.Count == 0 ? 1 : p.Stages.Max(s => s.SortOrder) + 1;
            saved = new Stage
            {
                Name = name, SortOrder = order, TargetDate = input.TargetDate, CompletedDate = input.CompletedDate,
                Parallel = input.Parallel == true && p.Stages.Count > 0, AutoTarget = input.AutoTarget ?? true,
            };
            p.Stages.Add(saved);
            p.Activities.Add(NewActivity(ActivityType.StageAdded, $"단계 추가: {name}" + (input.Parallel == true && p.Stages.Count > 1 ? " (앞 단계와 동시 진행)" : "")));
        }
        else
        {
            var s = p.Stages.FirstOrDefault(x => x.Id == input.Id.Value)
                ?? throw new RuleException("단계를 찾을 수 없음. 화면 새로고침");
            saved = s;
            CheckVersion(input.Version, s.Version, p.Id);
            // 바뀐 날짜만 범위를 본다 — 범위가 생기기 전에 들어간 값이 남아 있어도 다른 수정은 막지 않는다
            if (s.TargetDate != input.TargetDate) Rules.ValidateDate(input.TargetDate, p.StartDate, "목표일", "targetDate");
            if (s.CompletedDate != input.CompletedDate) Rules.ValidateDate(input.CompletedDate, p.StartDate, "완료일", "completedDate");
            if (s.CompletedDate == null && input.CompletedDate != null) EnsureCanComplete(s, "completedDate");
            var changed = false;

            if (s.Name != name)
            {
                p.Activities.Add(NewActivity(ActivityType.Edited, $"단계명 변경: {s.Name} → {name}", stageId: s.Id));
                s.Name = name;
                changed = true;
            }

            // 동시 진행 표시(규칙 23): 첫 단계에는 뜻이 없어 늘 끈다. 연쇄 이동 범위·현재 단계 판정이 바뀌므로 활동으로 남긴다
            var parallel = (input.Parallel ?? s.Parallel) && Rules.Ordered(p).First() != s;
            if (s.Parallel != parallel)
            {
                p.Activities.Add(NewActivity(ActivityType.Edited, $"[{s.Name}] {(parallel ? "앞 단계와 동시 진행으로 바꿈" : "동시 진행 해제 — 앞 단계 뒤에 진행")}", stageId: s.Id));
                s.Parallel = parallel;
                changed = true;
            }

            // 목표일을 작업 일정에 맞춤: 켜면 이 저장부터 서버가 목표일을 작업의 가장 늦은 목표 종료일로 맞춘다(SyncAutoTargets).
            // 켜져 있는 동안 화면이 보낸 목표일은 무시한다(화면도 입력칸을 잠근다)
            var auto = input.AutoTarget ?? s.AutoTarget;
            if (s.AutoTarget != auto)
            {
                p.Activities.Add(NewActivity(ActivityType.Edited, $"[{s.Name}] 목표일을 작업 일정에 {(auto ? "맞춤 (자동)" : "맞추지 않음 — 직접 정함")}", stageId: s.Id));
                s.AutoTarget = auto;
                changed = true;
            }
            var wantedTarget = auto && s.Works.Count > 0 ? s.TargetDate : input.TargetDate;     // 맞출 작업이 없으면 직접 정한 값을 받는다

            if (s.TargetDate != wantedTarget)
            {
                changed = true;
                if (s.TargetDate == null)
                {
                    SetTarget(p, s, wantedTarget, reason, null);
                }
                else
                {
                    if (reason == null && Rules.NeedsChangeReason(p)) throw new RuleException("목표일을 바꿀 때는 변경 사유 입력", "reason");
                    var batch = Guid.NewGuid();
                    var old = s.TargetDate.Value;
                    SetTarget(p, s, wantedTarget, reason, batch);

                    var cal = await CalendarAsync();
                    var delta = wantedTarget == null ? 0 : cal.Distance(old, wantedTarget.Value);

                    // 연쇄 이동: 이후 미완료 단계의 목표일을 같은 근무일 수만큼 옮긴다 (주말·공휴일은 건너뜀)
                    if (input.Cascade && delta != 0)
                    {
                        foreach (var later in Rules.LaterStages(p, s).Where(x => x.CompletedDate == null && x.TargetDate != null))
                        {
                            var from = later.TargetDate!.Value;
                            var to = cal.AddWorkingDays(from, delta);
                            if (to == from) continue;
                            Rules.ValidateDate(to, p.StartDate, $"연쇄 이동할 '{later.Name}' 목표일", "targetDate");
                            later.TargetDate = to;
                            later.Version++;
                            p.Activities.Add(NewActivity(ActivityType.TargetChanged, $"[{later.Name}] 목표일 {Fmt(from)} → {Fmt(to)} (연쇄 이동)", reason,
                                later.Id, oldValue: Fmt(from), newValue: Fmt(to), batch: batch));
                        }
                    }

                    // 이후 단계의 미착수 작업도 같은 근무일만큼 옮긴다(선택). 당기면 앞 단계 선행과 어긋날 수 있어,
                    // 옮긴 작업에서 시작해 의존 관계를 다시 맞춘다. 작업마다 처음 → 마지막 일정으로 활동 1건
                    if (input.CascadeWorks && delta != 0)
                    {
                        var plan = new PlanBatch();
                        foreach (var w in Rules.CascadeWorks(p, s).ToList())
                        {
                            var (ns, ne) = Rules.ShiftWork(w, delta, cal);
                            plan.Move(w, ns, ne, "연쇄 이동", reason);
                        }
                        foreach (var m in Rules.Reschedule(p, cal, plan.Works.ToList()))
                            plan.Move(m.Work, m.NewStart, m.NewEnd, "선행 작업 연동", reason);
                        CommitPlan(p, plan, batch, "targetDate");
                    }
                }
            }

            if (s.CompletedDate != input.CompletedDate)
            {
                changed = true;
                var batch = Guid.NewGuid();
                if (SetCompleted(p, s, input.CompletedDate, input.CloseWorks, batch))
                    await RealignReopenedAsync(p, new[] { s }, batch, "completedDate");
            }

            if (changed) s.Version++;
        }

        SyncState(p);
        Touch(p);
        await _db.SaveChangesAsync();
        return saved;
    }

    // ── 단계 목표일·완료일 변경 (단계 시트·단계 일정 표 공통) ──────────────

    // 체크리스트를 모두 끝내야 완료할 수 있다. named: 여러 단계를 한 번에 저장할 때 어느 단계인지 문구에 넣는다
    private static void EnsureCanComplete(Stage s, string field, bool named = false)
    {
        var open = s.Checks.Count(c => !c.IsDone);
        if (open > 0)
            throw new RuleException((named ? $"'{s.Name}' 단계는 " : "") + $"체크리스트 {open}개 항목이 남아 있어 완료할 수 없음", field);
    }

    // 목표일을 바꾸고 활동을 남긴다. 처음 정하는 목표일은 사유 없이 '목표일 설정'으로 기록만 남기고(규칙 5),
    // 이미 정한 목표일을 바꾸거나 지울 때는 사유가 있어야 한다
    private void SetTarget(Project p, Stage s, DateOnly? target, string? reason, Guid? batch)
    {
        if (s.TargetDate == target) return;
        if (s.TargetDate == null)
        {
            p.Activities.Add(NewActivity(ActivityType.Edited, $"[{s.Name}] 목표일 설정 {Fmt(target)}", stageId: s.Id, newValue: Fmt(target), batch: batch));
        }
        else
        {
            if (reason == null && Rules.NeedsChangeReason(p)) throw new RuleException("목표일을 바꿀 때는 변경 사유 입력", "reason");
            p.Activities.Add(NewActivity(ActivityType.TargetChanged, $"[{s.Name}] 목표일 {Fmt(s.TargetDate)} → {Fmt(target)}", reason,
                s.Id, oldValue: Fmt(s.TargetDate), newValue: Fmt(target), batch: batch));
        }
        s.TargetDate = target;
    }

    // 완료일을 바꾸고 활동을 남긴다(체크리스트 검사는 값을 바꾸기 전에 EnsureCanComplete 로 따로 한다).
    // 완료를 취소했으면 true — 호출한 쪽이 RealignReopenedAsync 로 그 단계의 작업을 선행에 맞춘다
    private bool SetCompleted(Project p, Stage s, DateOnly? completed, bool closeWorks, Guid batch)
    {
        if (s.CompletedDate == completed) return false;
        var reopened = false;
        if (s.CompletedDate == null)
        {
            // 완료 직전 단계 진행률(OldValue) — 기간 보고의 '진척 +n%p'가 단계 완료로 오른 몫(→ 100)을 센다. 닫는 작업의 진행률 변경은 이 몫에 들어 있다
            p.Activities.Add(NewActivity(ActivityType.StageCompleted, $"[{s.Name}] 완료 ({Fmt(completed)})", stageId: s.Id,
                oldValue: ProgressText(Rules.StageProgress(s)), newValue: Fmt(completed), batch: batch));
            if (closeWorks) CloseOpenWorks(p, s, completed!.Value, batch);
        }
        else if (completed == null)
        {
            reopened = true;
            // 완료를 취소한 뒤의 단계 진행률(NewValue, 100 에서 떨어진 값) — 기간 보고의 진척 증감이 내려간 몫을 센다
            p.Activities.Add(NewActivity(ActivityType.StageReopened, $"[{s.Name}] 완료 취소", stageId: s.Id, oldValue: Fmt(s.CompletedDate),
                newValue: ProgressText(Rules.WorksProgress(s)), batch: batch));
        }
        else
            p.Activities.Add(NewActivity(ActivityType.Edited, $"[{s.Name}] 완료일 {Fmt(s.CompletedDate)} → {Fmt(completed)}", stageId: s.Id, batch: batch));
        s.CompletedDate = completed;
        return reopened;
    }

    // 완료돼 있는 동안 그 단계의 미착수 작업은 밀기 대상이 아니었다(규칙 3). 다시 열면 그 사이 늦어진 선행에 맞춰
    // 밀어 둔다 — 그대로 두면 위반이 드러난 채 남고, 그 작업의 일정을 고칠 때마다 사람이 직접 풀어야 한다.
    // 여러 단계를 한 번에 다시 열어도 한 번에 계산해 작업당 활동 1건(같은 BatchId)을 지킨다
    private async Task RealignReopenedAsync(Project p, IEnumerable<Stage> stages, Guid batch, string field)
    {
        var cal = await CalendarAsync();
        var plan = new PlanBatch();
        foreach (var m in Rules.Reschedule(p, cal, stages.SelectMany(s => s.Works).ToList()))
            plan.Move(m.Work, m.NewStart, m.NewEnd, "선행 작업 연동", "단계 완료 취소로 선행 일정에 맞춤");
        CommitPlan(p, plan, batch, field);
    }

    // 단계를 완료하면서 실적 종료가 없는 작업을 완료일로 닫는다. 실적 시작이 없으면 목표 시작일(완료일보다 늦으면 완료일)로 둔다
    private void CloseOpenWorks(Project p, Stage s, DateOnly done, Guid batch)
    {
        foreach (var w in s.Works.Where(w => w.ActualEnd == null).OrderBy(w => w.PlanStart).ThenBy(w => w.Id).ToList())
        {
            var changes = new List<string>();
            var start = w.ActualStart ?? (w.PlanStart < done ? w.PlanStart : done);
            if (w.ActualStart == null) changes.Add($"실적 시작 {Fmt(start)}");
            var end = start > done ? start : done;    // 완료일보다 늦게 시작한 작업은 시작일에 닫는다(종료가 시작보다 앞설 수 없다)
            changes.Add($"실적 종료 {Fmt(end)}");
            if (w.Progress != 100) changes.Add($"진행률 {w.Progress}% → 100%");
            w.ActualStart = start;
            w.ActualEnd = end;
            w.Progress = 100;
            w.Version++;
            // 진행률 이전·새 값은 남기지 않는다 — 단계 완료 활동이 단계 진행률이 100 이 된 몫으로 함께 센다(두 번 세지 않게)
            p.Activities.Add(NewActivity(ActivityType.WorkEdited, $"[{w.Title}] 단계 완료로 닫음: " + string.Join(", ", changes),
                stageId: s.Id, workId: w.Id, batch: batch));
        }
    }

    // dir: -1 위로, +1 아래로. 순서는 현재 단계 판정과 연쇄 이동 범위를 정하므로 두 단계의 버전을 확인하고 올리며 활동을 남긴다.
    // otherId: 화면이 본 맞바꿀 이웃 단계 — 그 사이 다른 사람이 순서를 바꿨으면 엉뚱한 단계와 바뀌지 않게 409 로 알린다
    public async Task<int> MoveStageAsync(int stageId, int dir, int? version = null, int? otherId = null, int? otherVersion = null)
    {
        var p = await RequireByStageAsync(stageId);
        var ordered = Rules.Ordered(p).ToList();
        var i = ordered.FindIndex(s => s.Id == stageId);
        var j = i + (dir < 0 ? -1 : 1);
        CheckVersion(version, ordered[i].Version, p.Id);
        if (j < 0 || j >= ordered.Count)
        {
            if (otherId != null) throw new ConflictException(p.Id);
            return p.Id;
        }
        if (otherId != null && ordered[j].Id != otherId.Value) throw new ConflictException(p.Id);
        CheckVersion(otherVersion, ordered[j].Version, p.Id);

        var (moved, other) = (ordered[i], ordered[j]);
        (ordered[i], ordered[j]) = (ordered[j], ordered[i]);
        for (var k = 0; k < ordered.Count; k++) ordered[k].SortOrder = k + 1;
        moved.Version++;
        other.Version++;
        // 바뀌기 전 순서대로 적는다 (앞 단계 ↔ 뒤 단계)
        var (before, after) = dir < 0 ? (other, moved) : (moved, other);
        p.Activities.Add(NewActivity(ActivityType.Edited, $"단계 순서: {before.Name} ↔ {after.Name}", stageId: moved.Id));
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    // version: 화면이 본 단계 버전 — 그 사이 다른 사람이 바꾼 단계(작업이 늘었을 수 있다)를 모르고 지우지 않게
    public async Task<int> DeleteStageAsync(int stageId, int? version = null)
    {
        var p = await RequireByStageAsync(stageId);
        var s = p.Stages.First(x => x.Id == stageId);
        CheckVersion(version, s.Version, p.Id);
        var works = s.Works.Count;
        RemoveLinksOf(p, s.Works.Select(w => w.Id).ToHashSet());
        await RemoveStageLinksAsync(p, new[] { s.Id }, removedProject: false);
        p.Stages.Remove(s);
        _db.Stages.Remove(s);
        var removed = NewActivity(ActivityType.StageRemoved, works > 0 ? $"단계 삭제: {s.Name} (작업 {works}건 포함)" : $"단계 삭제: {s.Name}");
        p.Activities.Add(removed);
        foreach (var w in s.Works) InvolveOwners(removed, w.OwnerId, w.CoOwnerId);
        SyncState(p);
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    private async Task<Project> RequireByStageAsync(int stageId)
    {
        var projectId = await _db.Stages.Where(s => s.Id == stageId).Select(s => s.ProjectId).FirstOrDefaultAsync();
        if (projectId == 0) throw new RuleException("단계를 찾을 수 없음. 화면 새로고침");
        return await RequireAsync(projectId);
    }

    // ── 체크리스트 ───────────────────────────────────────────────────────

    // 체크리스트는 단계의 완료 조건이라 단계의 일부로 본다: 화면이 보낸 단계 버전을 확인하고, 바꾸면 단계 버전을 올린다
    // (다른 사람이 문구를 바꾼 항목을 옛 문구로 알고 체크하지 않게)
    public async Task<int> SaveCheckAsync(CheckInput input)
    {
        var text = Text(input.Text, Limits.CheckText, "체크 항목", "check", required: true)!;
        var p = await RequireByStageAsync(input.StageId);
        var s = p.Stages.First(x => x.Id == input.StageId);
        CheckVersion(input.Version, s.Version, p.Id);

        if (input.Id == null)
        {
            if (s.CompletedDate != null)
                throw new RuleException("완료한 단계에는 체크 항목을 추가할 수 없음. 먼저 완료 취소", "check");
            var order = s.Checks.Count == 0 ? 1 : s.Checks.Max(c => c.SortOrder) + 1;
            s.Checks.Add(new CheckItem { Text = text, SortOrder = order });
            p.Activities.Add(NewActivity(ActivityType.CheckChanged, $"[{s.Name}] 체크 항목 추가: {text}", stageId: s.Id));
        }
        else
        {
            var c = s.Checks.FirstOrDefault(x => x.Id == input.Id.Value) ?? throw new RuleException("체크 항목을 찾을 수 없음. 화면 새로고침");
            // 완료한 단계의 완료 조건 문구를 바꾸면 무엇을 확인하고 완료했는지가 달라진다
            if (s.CompletedDate != null)
                throw new RuleException("완료한 단계의 체크 항목은 고칠 수 없음. 먼저 완료 취소", "check");
            if (c.Text == text) return p.Id;
            p.Activities.Add(NewActivity(ActivityType.CheckChanged, $"[{s.Name}] 체크 항목 수정: {c.Text} → {text}", stageId: s.Id));
            c.Text = text;
        }
        s.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    // version: 체크 항목이 속한 단계의 버전
    public async Task<int> ToggleCheckAsync(int checkId, bool done, int? version = null)
    {
        var (p, s, c) = await RequireCheckAsync(checkId);
        CheckVersion(version, s.Version, p.Id);
        if (c.IsDone == done) return p.Id;
        if (!done && s.CompletedDate != null)
            throw new RuleException("완료한 단계의 체크는 해제할 수 없음. 먼저 완료 취소", "check");

        c.IsDone = done;
        c.DoneById = done ? _me.Id : null;
        c.DoneBy = done ? _me.User : null;
        c.DoneAt = done ? _clock.UtcNow : null;
        p.Activities.Add(NewActivity(ActivityType.CheckChanged, $"[{s.Name}] {(done ? "체크" : "체크 해제")}: {c.Text}", stageId: s.Id));
        s.Version++;
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    public async Task<int> DeleteCheckAsync(int checkId, int? version = null)
    {
        var (p, s, c) = await RequireCheckAsync(checkId);
        CheckVersion(version, s.Version, p.Id);
        // 문구 수정·추가와 같은 이유 — 완료한 단계의 완료 조건을 빼면 무엇을 확인하고 완료했는지가 달라진다
        if (s.CompletedDate != null)
            throw new RuleException("완료한 단계의 체크 항목은 지울 수 없음. 먼저 완료 취소", "check");
        s.Version++;
        s.Checks.Remove(c);
        _db.CheckItems.Remove(c);
        p.Activities.Add(NewActivity(ActivityType.CheckChanged, $"[{s.Name}] 체크 항목 삭제: {c.Text}", stageId: s.Id));
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    private async Task<(Project, Stage, CheckItem)> RequireCheckAsync(int checkId)
    {
        // 체크 항목 → 단계·과제를 한 번에 찾는다 (체크는 화면에서 가장 자주 누르는 변경이다)
        var owner = await _db.CheckItems.Where(c => c.Id == checkId).Select(c => new { c.StageId, c.Stage!.ProjectId }).FirstOrDefaultAsync();
        if (owner == null) throw new RuleException("체크 항목을 찾을 수 없음. 화면 새로고침");
        var stageId = owner.StageId;
        var p = await RequireAsync(owner.ProjectId);
        var s = p.Stages.First(x => x.Id == stageId);
        return (p, s, s.Checks.First(c => c.Id == checkId));
    }

    // ── 작업 ─────────────────────────────────────────────────────────────

    public async Task<int> SaveWorkAsync(WorkInput input) => (await SaveWorkCoreAsync(input)).ProjectId;

    // 저장한 작업과 과제 Id 를 돌려준다(표 편집이 새 작업의 Id 로 뒤 줄의 선행을 잇는다)
    private async Task<(int ProjectId, WorkItem Work)> SaveWorkCoreAsync(WorkInput input)
    {
        var title = Text(input.Title, Limits.WorkTitle, "작업명", "title", required: true)!;
        var note = Text(input.Note, Limits.WorkNote, "메모", "note");
        var reason = Text(input.Reason, Limits.Reason, "사유", "reason");
        if (input.PlanStart == null || input.PlanEnd == null)
            throw new RuleException("목표 시작일과 종료일 입력", "planStart");
        if (input.PlanStart.Value > input.PlanEnd.Value)
            throw new RuleException("목표 시작일이 종료일보다 늦음", "planStart");
        Rules.ValidateActuals(input.ActualStart, input.ActualEnd, input.Progress);
        using var reasonCode = await UseReasonCodeAsync(input.ReasonCode);

        var cal = await CalendarAsync();
        var p = await RequireByStageAsync(input.StageId);
        var stage = p.Stages.First(s => s.Id == input.StageId);
        var all = Rules.AllWorks(p).ToDictionary(w => w.Id);

        // 담당자 확인. 새 이름은 저장하지 않고 Add 만 해 두므로 아래 검증에 실패하면 남지 않는다(마지막 SaveChanges 에서 함께 저장)
        var current = input.Id != null ? all.GetValueOrDefault(input.Id.Value) : null;
        var owner = await _users.ResolveAsync(input.Owner, "owner", current?.OwnerId);
        var coOwner = await _users.ResolveAsync(input.CoOwner, "coOwner", current?.CoOwnerId);
        if (ReferenceEquals(owner, coOwner)) coOwner = null;

        // 종료일이 있으면 100%, 진행률만 올렸으면 (접속자의) 오늘 시작한 것으로 — 내 할 일의 빠른 갱신(UpdateWorkProgressAsync)과 같은 규칙
        var (progress, actualStart) = Rules.WorkActuals(input.Progress, input.ActualStart, input.ActualEnd, input.ClientToday, _clock.Today);

        WorkItem w;
        var batch = Guid.NewGuid();
        var planChanged = false;
        var linkChanges = new List<string>();

        if (input.Id == null)
        {
            ValidateWorkDates(p, null, input.PlanStart.Value, input.PlanEnd.Value, actualStart, input.ActualEnd, stage);
            var wanted = ValidatePredecessors(p, null, all, WantedLinks(p, null, input.Links, input.Predecessors), input.PlanStart.Value, input.PlanEnd.Value, Rules.IsMovable(actualStart, stage), planChanged: true, cal);
            w = new WorkItem
            {
                Title = title, Owner = owner, CoOwner = coOwner, Progress = progress,
                PlanStart = input.PlanStart.Value, PlanEnd = input.PlanEnd.Value,
                ActualStart = actualStart, ActualEnd = input.ActualEnd, Note = note, CreatedAt = _clock.UtcNow,
            };
            linkChanges = ApplyLinks(p, w, all, wanted);
            stage.Works.Add(w);
            var added = NewActivity(ActivityType.WorkAdded, $"[{stage.Name}] 작업 추가: {title}", stageId: stage.Id);
            p.Activities.Add(added);
            InvolveOwners(added, owner?.Id, coOwner?.Id);
            foreach (var text in linkChanges)
                p.Activities.Add(NewActivity(ActivityType.LinkChanged, $"[{title}] {text}", stageId: stage.Id));
        }
        else
        {
            if (!all.TryGetValue(input.Id.Value, out var found))
                throw new RuleException("작업을 찾을 수 없음. 화면 새로고침");
            w = found;
            CheckVersion(input.Version, w.Version, p.Id);

            planChanged = w.PlanStart != input.PlanStart.Value || w.PlanEnd != input.PlanEnd.Value;
            if (planChanged && reason == null && Rules.NeedsChangeReason(p))
                throw new RuleException("목표 일정을 바꿀 때는 변경 사유 입력", "reason");
            // 검사를 모두 통과한 뒤에만 값을 바꾼다
            ValidateWorkDates(p, w, input.PlanStart.Value, input.PlanEnd.Value, actualStart, input.ActualEnd, stage);
            // 실적 시작을 지우거나 열린 단계로 옮겨 이번 저장으로 밀기 대상이 되는 작업은 일정을 새로 잡는 것과 같으므로 선행을 검사한다
            var movable = Rules.IsMovable(actualStart, stage);
            var becameMovable = movable && !Rules.IsMovable(w, p.Stages.First(s => s.Id == w.StageId));
            var wanted = ValidatePredecessors(p, w, all, WantedLinks(p, w, input.Links, input.Predecessors), input.PlanStart.Value, input.PlanEnd.Value, movable, planChanged || becameMovable, cal);

            if (planChanged)
            {
                p.Activities.Add(NewActivity(ActivityType.WorkPlanChanged,
                    $"[{title}] 목표 일정 {Fmt(w.PlanStart)}~{Fmt(w.PlanEnd)} → {Fmt(input.PlanStart)}~{Fmt(input.PlanEnd)}", reason,
                    stage.Id, w.Id, $"{Fmt(w.PlanStart)}~{Fmt(w.PlanEnd)}", $"{Fmt(input.PlanStart)}~{Fmt(input.PlanEnd)}", batch));
                w.PlanStart = input.PlanStart.Value;
                w.PlanEnd = input.PlanEnd.Value;
            }

            var changed = new List<string>();
            var oldProgress = w.Progress;
            if (w.Title != title) { changed.Add($"작업명 → {title}"); w.Title = title; }
            if (w.StageId != stage.Id)
            {
                // FK 만 바꾸면 EF 가 저장 시 양쪽 컬렉션을 맞춰 준다 (같은 과제 안에서만 이동)
                changed.Add($"단계 → {stage.Name}");
                w.StageId = stage.Id;
            }
            // 새 담당자(Id 0)는 FK 를 건드리지 않고 내비게이션으로만 연결한다 — 저장할 때 EF 가 새 Id 로 맞춘다
            if (w.OwnerId != owner?.Id) { changed.Add($"담당 → {owner?.Name ?? "없음"}"); if (owner?.Id != 0) w.OwnerId = owner?.Id; w.Owner = owner; }
            if (w.CoOwnerId != coOwner?.Id) { changed.Add($"부담당 → {coOwner?.Name ?? "없음"}"); if (coOwner?.Id != 0) w.CoOwnerId = coOwner?.Id; w.CoOwner = coOwner; }
            if (w.Progress != progress) { changed.Add($"진행률 {w.Progress}% → {progress}%"); w.Progress = progress; }
            if (w.ActualStart != actualStart) { changed.Add($"실적 시작 {Fmt(actualStart)}"); w.ActualStart = actualStart; }
            if (w.ActualEnd != input.ActualEnd) { changed.Add(input.ActualEnd == null ? "실적 종료 취소" : $"실적 종료 {Fmt(input.ActualEnd)}"); w.ActualEnd = input.ActualEnd; }
            if (w.Note != note) { changed.Add("메모"); w.Note = note; }
            // 선행 연결의 추가·삭제·유형·간격 변경은 연결마다 LinkChanged 로 남긴다
            linkChanges = ApplyLinks(p, w, all, wanted);

            if (changed.Count > 0)
            {
                var edited = NewActivity(ActivityType.WorkEdited, $"[{title}] " + string.Join(", ", changed), stageId: stage.Id, workId: w.Id);
                SetProgressValues(edited, oldProgress, progress, stage);
                p.Activities.Add(edited);
                // 이번에 맡게 된 사람 — 저장 전 담당(이전 담당자)은 작업으로 찾아 알린다
                InvolveOwners(edited, w.OwnerId, w.CoOwnerId);
            }
            foreach (var text in linkChanges)
                p.Activities.Add(NewActivity(ActivityType.LinkChanged, $"[{title}] {text}", stageId: stage.Id, workId: w.Id));
            w.Version++;
        }

        // 이 작업의 일정이나 선행이 바뀌었으면 아직 시작하지 않은 후행 작업을 선행 일정에 맞춰 민다.
        // 다른 것만 고친 저장에서는 관계없는 작업을 옮기지 않는다
        if (planChanged || linkChanges.Count > 0)
        {
            var plan = new PlanBatch();
            foreach (var m in Rules.Reschedule(p, cal, new[] { w }))
                plan.Move(m.Work, m.NewStart, m.NewEnd, "선행 작업 연동", planChanged ? reason! : $"선행 작업 '{m.Cause.Title}' 일정에 맞춤");
            CommitPlan(p, plan, batch, "planEnd");
        }

        Touch(p);
        await _db.SaveChangesAsync();
        return (p.Id, w);
    }

    // 작업 날짜 범위 검사. 기존 작업은 바뀐 날짜만 본다 — 범위가 생기기 전에 들어간 값이 남아 있어도 다른 수정은 막지 않는다
    private static void ValidateWorkDates(Project p, WorkItem? w, DateOnly planStart, DateOnly planEnd, DateOnly? actualStart, DateOnly? actualEnd, Stage stage)
    {
        // 단계 시작일보다 이른 시작은 새로 정하거나 바꿀 때·다른 단계로 옮길 때만 거절(옛 값이 남아 있어도 다른 수정은 막지 않는다)
        if (w == null || w.PlanStart != planStart || w.StageId != stage.Id) Rules.ValidateWorkStart(p, stage, planStart);
        if (w == null || w.PlanStart != planStart) Rules.ValidateDate(planStart, p.StartDate, "목표 시작일", "planStart");
        if (w == null || w.PlanEnd != planEnd) Rules.ValidateDate(planEnd, p.StartDate, "목표 종료일", "planEnd");
        if (w == null || w.ActualStart != actualStart) Rules.ValidateDate(actualStart, p.StartDate, "실적 시작일", "actualStart");
        if (w == null || w.ActualEnd != actualEnd) Rules.ValidateDate(actualEnd, p.StartDate, "실적 종료일", "actualEnd");
    }

    // 저장할 선행 연결 목록. Links 가 오면 그대로(유형·간격 검사), 없으면 Predecessors(id 목록)를 쓰되 새 연결은 '끝나면 시작'·간격 0,
    // 이미 있던 연결은 유형·간격을 그대로 둔다(유형을 모르는 화면이 저장해도 지우지 않게). 둘 다 없으면 지금 그대로
    private static List<LinkSpec> WantedLinks(Project p, WorkItem? w, List<LinkInput>? links, List<int>? predecessors)
    {
        var current = w == null ? new List<WorkLink>() : p.Links.Where(l => l.SuccessorId == w.Id).ToList();
        if (links != null)
        {
            var specs = new List<LinkSpec>();
            foreach (var l in links)
            {
                Rules.ValidateLag(l.LagDays);
                if (specs.All(x => x.PredecessorId != l.PredecessorId))
                    specs.Add(new LinkSpec(l.PredecessorId, Rules.ParseLinkType(l.Type), l.LagDays));
            }
            return specs;
        }
        if (predecessors != null)
            return predecessors.Distinct().Select(id => current.FirstOrDefault(l => l.PredecessorId == id) is { } kept
                ? new LinkSpec(id, kept.Type, kept.LagDays) : new LinkSpec(id, LinkType.FS, 0)).ToList();
        return current.Select(l => new LinkSpec(l.PredecessorId, l.Type, l.LagDays)).ToList();
    }

    // 선행 연결 하나 (선행 작업 Id, 유형, 간격 근무일)
    private sealed record LinkSpec(int PredecessorId, LinkType Type, int LagDays);

    // 선행 작업 지정이 유효한지 검사하고, 적용할 선행 연결 목록을 돌려준다.
    // w 가 null 이면 새 작업. 존재·순환은 늘 검사한다(순환은 유형과 관계없이 그래프로 본다). 선행 일정 검사는 새 작업이거나 목표 일정·
    // 선행 연결(집합·유형·간격)이 바뀔 때만 한다 — 공휴일 추가 등으로 이미 생긴 위반이 제목·담당·메모·진행률만 고치는 저장까지 막지 않게(위반은 화면에 표시된다).
    // movable: 저장 뒤의 값으로 본 밀기 대상 여부(Rules.IsMovable). 이미 시작했거나 완료된 단계의 작업은 밀지도, 위반으로 표시하지도
    // 않으므로 날짜도 검사하지 않는다 — 표시와 검사가 같은 기준이어야 '표시는 없는데 저장이 막히는' 일이 없다
    private static List<LinkSpec> ValidatePredecessors(Project p, WorkItem? w, Dictionary<int, WorkItem> all, List<LinkSpec> wanted,
                                                       DateOnly planStart, DateOnly planEnd, bool movable, bool planChanged, WorkCalendar cal)
    {
        var current = w == null ? new List<WorkLink>() : p.Links.Where(l => l.SuccessorId == w.Id).ToList();
        var predsChanged = current.Count != wanted.Count
            || wanted.Any(x => !current.Any(l => l.PredecessorId == x.PredecessorId && l.Type == x.Type && l.LagDays == x.LagDays));
        var checkDates = movable && (w == null || planChanged || predsChanged);
        var days = Math.Max(1, cal.WorkingDays(planStart, planEnd));

        // 순환 검사는 이 작업으로 들어오는 기존 관계를 빼고, 지정한 것을 하나씩 더해 가며 한다
        var edges = p.Links.Where(l => w == null || l.SuccessorId != w.Id).Select(l => (l.PredecessorId, l.SuccessorId)).ToList();
        foreach (var spec in wanted)
        {
            var id = spec.PredecessorId;
            if (!all.TryGetValue(id, out var pred) || (w != null && id == w.Id))
                throw new RuleException("선행 작업을 다시 선택", "predecessors");
            if (w != null && Rules.Reaches(edges, w.Id, id))
                throw new RuleException($"'{pred.Title}' 을(를) 선행으로 두면 의존 관계가 순환함", "predecessors");
            if (w != null) edges.Add((id, w.Id));

            // 밀기 대상 작업(미착수·단계 미완료)은 선행이 허용하는 날 이후로만 잡을 수 있다
            if (!checkDates) continue;
            var link = new WorkLink { PredecessorId = id, Type = spec.Type, LagDays = spec.LagDays };
            var earliest = Rules.EarliestStart(link, pred.PlanStart, pred.PlanEnd, days, cal);
            if (Rules.StartsBefore(planStart, earliest, cal)) throw PredecessorError(link, pred, earliest, cal);
        }
        return wanted;
    }

    // 선행 일정 위반 안내 — 유형마다 무엇을 맞춰야 하는지 다르다
    private static RuleException PredecessorError(WorkLink link, WorkItem pred, DateOnly earliest, WorkCalendar cal)
    {
        var lag = link.LagDays > 0 ? $"(간격 {link.LagDays}근무일) " : "";
        return link.Type switch
        {
            LinkType.SS => new RuleException($"선행 작업 '{pred.Title}' 이(가) {Fmt(pred.PlanStart)} 에 시작하므로 {lag}{Fmt(earliest)} 이후에 시작해야 함(같이 시작)", "planStart"),
            LinkType.FF => new RuleException($"선행 작업 '{pred.Title}' 이(가) {Fmt(pred.PlanEnd)} 에 끝나므로 {lag}{Fmt(Rules.EarliestEnd(link, pred.PlanEnd, cal))} 이후에 끝나야 함(같이 끝). 시작을 {Fmt(earliest)} 이후로 잡기", "planStart"),
            _ => new RuleException($"선행 작업 '{pred.Title}' 이(가) {Fmt(pred.PlanEnd)} 에 끝나므로 {lag}{Fmt(earliest)} 이후에 시작해야 함", "planStart"),
        };
    }

    // 선행 연결을 wanted 로 맞춘다. 바뀐 연결마다 이력 문구를 돌려준다(변화 없으면 빈 목록)
    private List<string> ApplyLinks(Project p, WorkItem w, Dictionary<int, WorkItem> all, List<LinkSpec> wanted)
    {
        var current = w.Id == 0 ? new List<WorkLink>() : p.Links.Where(l => l.SuccessorId == w.Id).ToList();
        var changes = new List<string>();
        foreach (var l in current.Where(l => wanted.All(x => x.PredecessorId != l.PredecessorId)).ToList())
        {
            p.Links.Remove(l);
            _db.WorkLinks.Remove(l);
            changes.Add($"선행 연결 삭제: {Title(all, l.PredecessorId)}");
        }
        foreach (var spec in wanted)
        {
            var existing = current.FirstOrDefault(l => l.PredecessorId == spec.PredecessorId);
            if (existing == null)
            {
                p.Links.Add(new WorkLink { Predecessor = all[spec.PredecessorId], PredecessorId = spec.PredecessorId, Successor = w, SuccessorId = w.Id,
                    Type = spec.Type, LagDays = spec.LagDays });
                changes.Add($"선행 연결 추가: {all[spec.PredecessorId].Title} ({Rules.LinkText(spec.Type, spec.LagDays)})");
            }
            else if (existing.Type != spec.Type || existing.LagDays != spec.LagDays)
            {
                changes.Add($"선행 연결 변경: {all[spec.PredecessorId].Title} ({Rules.LinkText(existing.Type, existing.LagDays)} → {Rules.LinkText(spec.Type, spec.LagDays)})");
                existing.Type = spec.Type;
                existing.LagDays = spec.LagDays;
            }
        }
        return changes;
    }

    private static string Title(Dictionary<int, WorkItem> all, int id) => all.TryGetValue(id, out var w) ? w.Title : $"#{id}";

    // 한 묶음(BatchId) 안에서 움직인 작업 일정. 같은 작업이 여러 번 움직여도(연쇄 이동 뒤 선행 맞춤 등)
    // 활동은 처음 → 마지막 일정으로 작업당 1건만 남도록 처음 값과 이유를 기억한다
    private sealed class PlanBatch
    {
        private readonly List<(WorkItem Work, DateOnly Start, DateOnly End, string Note, string? Reason)> _first = new();

        public IEnumerable<WorkItem> Works => _first.Select(x => x.Work);
        public IReadOnlyList<(WorkItem Work, DateOnly Start, DateOnly End, string Note, string? Reason)> Entries => _first;

        public void Move(WorkItem w, DateOnly start, DateOnly end, string note, string? reason)
        {
            if (!_first.Any(x => ReferenceEquals(x.Work, w))) _first.Add((w, w.PlanStart, w.PlanEnd, note, reason));
            w.PlanStart = start;
            w.PlanEnd = end;
        }
    }

    // 움직인 작업마다 Version 을 올리고 WorkPlanChanged 활동을 1건씩 남긴다 (결국 제자리면 남기지 않는다).
    // 함께 옮겨진 일정도 날짜 범위를 지켜야 한다 — 어기면 저장 전에 거절해 아무것도 바꾸지 않는다(field 는 화면에서 표시할 입력)
    private void CommitPlan(Project p, PlanBatch plan, Guid batch, string field)
    {
        foreach (var (w, oldStart, oldEnd, _, _) in plan.Entries)
        {
            if (w.PlanStart == oldStart && w.PlanEnd == oldEnd) continue;
            Rules.ValidateDate(w.PlanStart, p.StartDate, $"함께 옮겨지는 작업 '{w.Title}' 의 목표 시작일", field);
            Rules.ValidateDate(w.PlanEnd, p.StartDate, $"함께 옮겨지는 작업 '{w.Title}' 의 목표 종료일", field);
        }
        foreach (var (w, oldStart, oldEnd, note, reason) in plan.Entries)
        {
            if (w.PlanStart == oldStart && w.PlanEnd == oldEnd) continue;
            w.Version++;
            p.Activities.Add(NewActivity(ActivityType.WorkPlanChanged,
                $"[{w.Title}] 목표 일정 {Fmt(oldStart)}~{Fmt(oldEnd)} → {Fmt(w.PlanStart)}~{Fmt(w.PlanEnd)} ({note})",
                reason, w.StageId, w.Id, $"{Fmt(oldStart)}~{Fmt(oldEnd)}", $"{Fmt(w.PlanStart)}~{Fmt(w.PlanEnd)}", batch));
        }
    }

    private void RemoveLinksOf(Project p, HashSet<int> workIds)
    {
        var links = p.Links.Where(l => workIds.Contains(l.PredecessorId) || workIds.Contains(l.SuccessorId)).ToList();
        foreach (var l in links) p.Links.Remove(l);
        _db.WorkLinks.RemoveRange(links);
    }

    // version: 화면이 본 작업 버전 — 그 사이 다른 사람이 실적·일정을 적은 작업을 모르고 지우지 않게
    public async Task<int> DeleteWorkAsync(int workId, int? version = null)
    {
        var stageId = await _db.WorkItems.Where(w => w.Id == workId).Select(w => w.StageId).FirstOrDefaultAsync();
        if (stageId == 0) throw new RuleException("작업을 찾을 수 없음. 화면 새로고침");
        var p = await RequireByStageAsync(stageId);
        var stage = p.Stages.First(s => s.Id == stageId);
        var w = stage.Works.First(x => x.Id == workId);
        CheckVersion(version, w.Version, p.Id);
        RemoveLinksOf(p, new HashSet<int> { w.Id });
        stage.Works.Remove(w);
        _db.WorkItems.Remove(w);
        var removed = NewActivity(ActivityType.WorkRemoved, $"[{stage.Name}] 작업 삭제: {w.Title}", stageId: stage.Id);
        p.Activities.Add(removed);
        InvolveOwners(removed, w.OwnerId, w.CoOwnerId);
        Touch(p);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    // ── 댓글 ─────────────────────────────────────────────────────────────

    // 댓글은 과제 행만 읽어(있는지 확인·변경 시각) 활동을 더한다 — 단계·작업 그래프는 필요 없다
    public async Task CommentAsync(CommentInput input)
    {
        var text = Text(input.Text, Limits.ActivityText, "내용", "text", required: true)!;
        var p = await _db.LiveProjects.FirstOrDefaultAsync(x => x.Id == input.ProjectId)
            ?? throw new RuleException("과제를 찾을 수 없음. 삭제되었을 수 있음");
        await RequireOwnedAsync(p.Id, input.StageId, input.WorkId);
        await RequireImagesAsync(p.Id, text);
        var mentions = await ValidateMentionsAsync(input.Mentions);
        var comment = NewActivity(ActivityType.Comment, text, stageId: input.StageId, workId: input.WorkId);
        foreach (var userId in mentions)
        {
            comment.Mentions.Add(new ActivityMention { UserId = userId });
            _log.Involve(comment, userId, NotifyKinds.Mention);
        }
        p.Activities.Add(comment);
        Touch(p);
        await _db.SaveChangesAsync();
    }

    // 본문의 '[이미지:첨부Id]'(CommentText)가 모두 이 과제의 이미지 첨부인지. 다른 과제의 첨부를 끌어오거나 지운 첨부를 가리키지 않게
    private async Task RequireImagesAsync(int projectId, string text)
    {
        var ids = CommentText.ImageIds(text);
        if (ids.Count == 0) return;
        var found = await _db.Attachments.AsNoTracking().Where(a => a.ProjectId == projectId && ids.Contains(a.Id))
            .Select(a => new { a.Id, a.ContentType }).ToListAsync();
        var missing = ids.Where(id => found.All(a => a.Id != id)).ToList();
        if (missing.Count > 0)
            throw new RuleException($"본문이 가리키는 이미지 첨부({string.Join(", ", missing)})를 이 과제에서 찾을 수 없음. 이미지를 다시 넣기", "text");
        var notImage = found.Where(a => !a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).Select(a => a.Id).ToList();
        if (notImage.Count > 0)
            throw new RuleException($"첨부 {string.Join(", ", notImage)}는 이미지가 아니라 본문에 그림으로 넣을 수 없음", "text");
    }

    // 댓글이 가리키는 단계·작업이 그 과제 것인지 (다른 과제의 단계·작업 Id 로 남기면 그 과제의 활동 탭·작업 진행 내용에 섞인다).
    // 둘 다 주면 작업이 그 단계에 있어야 한다
    private async Task RequireOwnedAsync(int projectId, int? stageId, int? workId)
    {
        if (stageId != null && !await _db.Stages.AnyAsync(s => s.Id == stageId.Value && s.ProjectId == projectId))
            throw new RuleException("단계를 찾을 수 없음. 화면 새로고침", "stageId");
        if (workId != null)
        {
            var work = await _db.WorkItems.Where(w => w.Id == workId.Value).Select(w => new { w.StageId, w.Stage!.ProjectId }).FirstOrDefaultAsync();
            if (work == null || work.ProjectId != projectId || (stageId != null && work.StageId != stageId.Value))
                throw new RuleException("작업을 찾을 수 없음. 화면 새로고침", "workId");
        }
    }

    // ── 공통 ─────────────────────────────────────────────────────────────

    // 화면이 보낸 버전이 지금과 다르면, 그 사이 다른 사람이 같은 항목을 고친 것이다
    private static void CheckVersion(int? sent, int current, int projectId)
    {
        if (sent != null && sent.Value != current) throw new ConflictException(projectId);
    }

    private void Touch(Project p)
    {
        SyncAutoTargets(p);
        p.UpdatedAt = _clock.UtcNow;
    }

    // 목표일을 작업 일정에 맞추는 단계(Stage.AutoTarget — 규칙 1 의 예외)의 목표일을 작업들의 가장 늦은 목표 종료일로 맞춘다.
    // 과제를 바꾸는 모든 경로가 Touch 를 거치므로 작업 추가·일정 변경·밀기·삭제가 모두 반영된다. 작업이 읽히지 않은 경로(댓글 등)는
    // 작업이 비어 보여 그대로 둔다. 사유는 받지 않고(사람의 결정이 아니다) 연쇄 이동도 하지 않는다 — 이력에는 '작업 일정에 맞춤'으로 남긴다
    private void SyncAutoTargets(Project p)
    {
        Guid? batch = null;
        foreach (var s in p.Stages)
        {
            if (Rules.AutoTargetOf(s) is not { } target || s.TargetDate == target) continue;
            batch ??= Guid.NewGuid();
            if (s.TargetDate == null)
                p.Activities.Add(NewActivity(ActivityType.Edited, $"[{s.Name}] 목표일 설정 {Fmt(target)} (작업 일정에 맞춤)", stageId: s.Id, newValue: Fmt(target), batch: batch));
            else
                p.Activities.Add(NewActivity(ActivityType.TargetChanged, $"[{s.Name}] 목표일 {Fmt(s.TargetDate)} → {Fmt(target)} (작업 일정에 맞춤)", "작업 일정에 맞춤",
                    s.Id, oldValue: Fmt(s.TargetDate), newValue: Fmt(target), batch: batch));
            s.TargetDate = target;
            s.Version++;
        }
    }

    // 자동 상태 전환 활동의 문구. 주간 보고가 사람이 바꾼 상태와 구별해 '과제 완료'로 따로 센다(Reporting.IsAutoState) — 문구를 바꾸면 옛 기록도 함께 봐야 한다
    public const string AutoDoneText = "상태 변경: 진행 → 완료 (모든 단계 완료)";
    public const string AutoReopenText = "상태 변경: 완료 → 진행 (미완료 단계 있음)";

    // 모든 단계가 끝나면 완료로, 완료 과제에 미완료 단계가 생기면 다시 진행으로. 종료일(ClosedOn)도 함께 맞춘다
    private void SyncState(Project p)
    {
        var allDone = Rules.AllStagesDone(p);
        if (p.State == ProjectState.Active && allDone)
        {
            p.State = ProjectState.Done;
            p.Activities.Add(NewActivity(ActivityType.StateChanged, AutoDoneText));
        }
        else if (p.State == ProjectState.Done && !allDone)
        {
            p.State = ProjectState.Active;
            p.Activities.Add(NewActivity(ActivityType.StateChanged, AutoReopenText));
        }
        // 종료일은 상태가 바뀔 때뿐 아니라 완료 상태로 단계 완료일만 고칠 때도 달라진다 — 상태·단계를 바꾸는 모든 경로가 여기를 지난다
        p.ClosedOn = Rules.ClosedOn(p, _clock.Today);
    }

    // 활동은 모두 ActivityLog 한 곳에서 만든다(누가·언제, 그리고 저장할 때 알림을 함께 계산한다)
    // 일정 변경(목표일·작업 일정)에 사유를 남길 때는 이 요청에서 고른 사유 분류(UseReasonCodeAsync)도 함께 남긴다
    public Activity NewActivity(ActivityType type, string text, string? reason = null, int? stageId = null, int? workId = null,
                                string? oldValue = null, string? newValue = null, Guid? batch = null)
    {
        var a = _log.New(type, text, reason, stageId, workId, oldValue, newValue, batch);
        if (reason != null && _reasonCode != null && type is ActivityType.TargetChanged or ActivityType.WorkPlanChanged) a.ReasonCode = _reasonCode;
        return a;
    }

    public static string Fmt(DateOnly? d) => d == null ? "미정" : d.Value.ToString("yyyy-MM-dd");

    // 입력 문자열 정리: 공백 제거, 빈 값은 null, 길이 검사
    private static string? Text(string? value, int max, string label, string field, bool required = false)
    {
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (value == null)
        {
            if (required) throw new RuleException($"{label} 입력", field);
            return null;
        }
        if (value.Length > max) throw new RuleException($"{label}은(는) {max}자 이내로 입력", field);
        return value;
    }
}
