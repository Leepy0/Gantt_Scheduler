using System.Text.Json;
using GanttScheduler.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace GanttScheduler.Pages;

// 공개 읽기 API 명세(/api/docs). 다른 사이트를 만드는 사람이 이름 등록 없이 본다(UserGate 예외 — PublicApi.IsOpenPath).
// 응답 예는 지금 DB 의 실제 첫 항목을 그대로 보여 준다 — 손으로 적은 예가 실제 형식과 어긋나지 않게
public class ApiDocsModel : PageModel
{
    private readonly PublicApiService _api;
    public ApiDocsModel(PublicApiService api) => _api = api;

    public string BaseUrl { get; private set; } = "";
    public string? ProjectSample { get; private set; }
    public string? GroupSample { get; private set; }

    // 명세 표의 한 줄: 항목 이름, 형식, 설명
    public record Field(string Name, string Type, string Text);

    public static readonly Field[] ProjectFields =
    {
        new("id", "숫자", "과제 번호. 임베드 주소의 ?project= 값"),
        new("title", "글", "과제명"),
        new("corporation", "글", "법인"),
        new("productGroup", "글 · null", "제품군(위치 2단계). 고르지 않았으면 null"),
        new("location", "글 · null", "법인 아래 위치 경로(예: TV · 3라인 · 2F)"),
        new("category", "글", "유형"),
        new("owner", "글", "담당"),
        new("ownerOrg", "글 · null", "담당 소속"),
        new("state", "글", "저장된 상태: active(진행) · hold(보류) · done(완료) · dropped(중단)"),
        new("stateLabel", "글", "화면 표시 상태: 진행 · 지연 · 보류 · 완료 · 중단"),
        new("delayed", "참·거짓", "지연 여부(미완료 단계 목표일 지남)"),
        new("delayDays", "숫자", "지연 일수. 지연 아니면 0"),
        new("currentStage", "글 · null", "현재 단계(첫 미완료 단계). 모두 완료면 null"),
        new("currentStageTarget", "날짜 · null", "현재 단계 목표일"),
        new("progress", "숫자", "진행률 0~100(단계 진행률 평균)"),
        new("startDate", "날짜", "착수일"),
        new("targetEnd", "날짜 · null", "목표 종료일(마지막 단계 목표일)"),
        new("expectedEnd", "날짜 · null", "예상 종료일(지연·작업 일정 반영). 중단이면 null"),
        new("closedOn", "날짜 · null", "실제 종료일. 완료면 마지막 단계 완료일, 중단이면 중단일, 진행·보류는 null"),
        new("endDate", "날짜 · null", "종료일 한 칸: closedOn 있으면 그 값, 없으면 targetEnd"),
        new("group", "객체 · null", "묶인 프로젝트 { id, name }. 없으면 null"),
        new("updatedAt", "시각(UTC)", "마지막 변경 시각"),
        new("url", "주소", "과제 상세 화면 주소"),
        new("embed.gantt", "객체", "프로젝트 일정 임베드(간트 + 이번 주 변경) { url, tag }"),
        new("embed.schedule", "객체", "전체 일정 임베드(단계별 계획·완료 표) { url, tag }"),
    };

    public static readonly Field[] GroupFields =
    {
        new("id", "숫자", "프로젝트 번호. 임베드 주소의 ?group= 값"),
        new("name", "글", "프로젝트 이름"),
        new("owner", "글", "담당"),
        new("state", "글", "active · hold · done · dropped"),
        new("stateLabel", "글", "진행 · 보류 · 완료 · 중단"),
        new("targetDate", "날짜 · null", "완료 목표일"),
        new("progress", "숫자", "진행률 0~100(묶인 과제 평균)"),
        new("expectedEnd", "날짜 · null", "예상 종료일(가장 늦은 과제 예상 종료)"),
        new("slack", "숫자 · null", "완료 목표일까지 여유 근무일. 음수면 초과"),
        new("counts", "객체", "과제 수 { total, active, hold, done, dropped, delayed }"),
        new("projects", "목록", "묶인 과제 { id, title, state, stateLabel, progress }"),
        new("url", "주소", "프로젝트 상세 화면 주소"),
        new("embed.group", "객체", "프로젝트 일정 임베드(과제별 단계 간트 + 이번 주 변경) { url, tag }"),
    };

    public async Task OnGetAsync()
    {
        BaseUrl = PublicApi.BaseUrl(Request);
        var opts = PublicApi.Json;
        var project = (await _api.ProjectsAsync(BaseUrl, state: "open")).FirstOrDefault()
            ?? (await _api.ProjectsAsync(BaseUrl)).FirstOrDefault();
        if (project != null) ProjectSample = JsonSerializer.Serialize(project, opts);
        var group = (await _api.GroupsAsync(BaseUrl)).FirstOrDefault();
        if (group != null) GroupSample = JsonSerializer.Serialize(group, opts);
    }
}
