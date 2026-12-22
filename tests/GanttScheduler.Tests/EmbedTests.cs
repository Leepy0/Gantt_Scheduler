using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.Extensions.Configuration;

namespace GanttScheduler.Tests;

// 임베드 화면(주간 업무 사이트의 iframe): 이번 주 변경 문구, 막대 색 나누기, 넣을 수 있는 출처 설정
public class EmbedTests
{
    private static DateOnly D(int m, int d) => new(2026, m, d);

    [Theory]
    [InlineData(ActivityType.WorkPlanChanged, "[설계 검토] 목표 일정 2026-12-01~2026-12-10 → 2026-12-01~2026-12-12", "2026-12-01~2026-12-10", "2026-12-01~2026-12-12", "설계 검토: 종료 12/10 → 12/12")]
    [InlineData(ActivityType.WorkPlanChanged, "[설계 검토] 목표 일정 2026-12-01~2026-12-10 → 2026-12-03~2026-12-10 (연쇄 이동)", "2026-12-01~2026-12-10", "2026-12-03~2026-12-10", "설계 검토: 시작 12/01 → 12/03")]
    [InlineData(ActivityType.WorkPlanChanged, "[설계 검토] 목표 일정 2026-12-01~2026-12-10 → 2026-12-03~2026-12-12", "2026-12-01~2026-12-10", "2026-12-03~2026-12-12", "설계 검토: 일정 12/01~12/10 → 12/03~12/12")]
    [InlineData(ActivityType.TargetChanged, "[입고] 목표일 2026-12-18 → 2026-12-20 (연쇄 이동)", null, null, "입고: 목표일 12/18 → 12/20")]
    [InlineData(ActivityType.StageCompleted, "[검수] 완료 (2026-12-08)", null, null, "검수: 완료")]
    [InlineData(ActivityType.StageReopened, "[검수] 완료 취소", null, null, "검수: 완료 취소")]
    [InlineData(ActivityType.WorkEdited, "[자재 발주] 진행률 0% → 25%, 실적 시작 2026-12-08", null, null, "자재 발주: 진행 0% → 25%, 착수")]
    [InlineData(ActivityType.WorkEdited, "[자재 발주] 진행률 60% → 100%, 실적 종료 2026-12-08", null, null, "자재 발주: 완료")]
    [InlineData(ActivityType.WorkEdited, "[시운전] 담당 → 이자동, 메모", null, null, "시운전: 담당 → 이자동")]
    [InlineData(ActivityType.WorkEdited, "[시운전] 단계 완료로 닫음: 실적 종료 2026-12-08", null, null, "시운전: 완료")]
    [InlineData(ActivityType.WorkAdded, "[검수] 작업 추가: 주행 시험 (유형 템플릿)", null, null, "주행 시험: 작업 추가")]
    [InlineData(ActivityType.WorkAdded, "[검수] 작업 추가: 주행 시험 (기본 작업)", null, null, "주행 시험: 작업 추가")]
    [InlineData(ActivityType.StageAdded, "단계 추가: 교육 (앞 단계와 동시 진행)", null, null, "교육: 단계 추가")]
    [InlineData(ActivityType.StateChanged, "상태 변경: 진행 → 보류", null, null, "상태 변경: 진행 → 보류")]
    public void 활동을_주간_업무_한_줄로_줄인다(ActivityType type, string text, string? oldValue, string? newValue, string expected) =>
        Assert.Equal(expected, ChangeText.Of(type, text, oldValue, newValue));

    [Theory]
    [InlineData(ActivityType.Comment, "주행 시험 결과 양호")]
    [InlineData(ActivityType.CheckChanged, "[검수] 체크: 서류")]
    [InlineData(ActivityType.AttachmentAdded, "첨부 추가: a.pdf")]
    [InlineData(ActivityType.Edited, "과제 정보 수정: 설명")]
    [InlineData(ActivityType.WorkEdited, "[시운전] 메모")]
    public void 댓글_체크_첨부_과제정보는_싣지_않는다(ActivityType type, string text) =>
        Assert.Null(ChangeText.Of(type, text, null, null));

    private static GroupStage GS(string name, string status) =>
        new(0, name, status, null, null, null, null, null, 0, false, null, null, null);

    [Fact]
    public void 프로젝트_임베드는_단계를_이전_진행_다음_세_줄만_보인다()
    {
        var list = new List<GroupStage> { GS("검토", "done"), GS("품의", "done"), GS("발주", "current"), GS("제작", "planned"), GS("설치", "planned") };
        Assert.Equal(new[] { "품의:이전", "발주:진행", "제작:다음" }, EmbedService.AroundCurrent(list).Select(x => x.Stage.Name + ":" + x.Role));
        // 첫 단계 진행 중이면 이전 없음, 모두 완료면 마지막 단계만 이전
        Assert.Equal(new[] { "진행", "다음" }, EmbedService.AroundCurrent(new() { GS("a", "late"), GS("b", "planned") }).Select(x => x.Role));
        Assert.Equal(new[] { "b:이전" }, EmbedService.AroundCurrent(new() { GS("a", "done"), GS("b", "done") }).Select(x => x.Stage.Name + ":" + x.Role));
        Assert.Empty(EmbedService.AroundCurrent(new()));
    }

    [Fact]
    public void 막대는_목표까지_진행_색_넘긴_부분은_지연분이다()
    {
        var today = D(12, 8);
        // 진행 중이고 목표 안
        Assert.Equal(new[] { new Rules.BarPart(D(12, 1), D(12, 10), Rules.Tone.Current) }, Rules.Bar(D(12, 1), D(12, 10), null, true, today));
        // 시작 전·목표 안 → 무색
        Assert.Equal(Rules.Tone.Planned, Rules.Bar(D(12, 9), D(12, 10), null, false, today).Single().Tone);
        // 진행 중인데 목표가 지남 → 목표까지 노랑, 다음 날부터 오늘까지 빨강
        Assert.Equal(new[] { new Rules.BarPart(D(12, 1), D(12, 5), Rules.Tone.Current), new Rules.BarPart(D(12, 6), D(12, 8), Rules.Tone.Late) },
            Rules.Bar(D(12, 1), D(12, 5), null, true, today));
        // 늦게 끝남 → 목표까지 초록, 끝난 날까지 빨강
        Assert.Equal(new[] { new Rules.BarPart(D(11, 20), D(11, 28), Rules.Tone.Done), new Rules.BarPart(D(11, 29), D(11, 30), Rules.Tone.Late) },
            Rules.Bar(D(11, 20), D(11, 28), D(11, 30), true, today));
        // 일찍 끝남 → 끝난 날까지만 초록
        Assert.Equal(new[] { new Rules.BarPart(D(12, 1), D(12, 3), Rules.Tone.Done) }, Rules.Bar(D(12, 1), D(12, 5), D(12, 3), true, today));
    }

    [Fact]
    public void 단계_상태는_네_가지_색이다()
    {
        Assert.Equal(Rules.Tone.Done, Rules.ToneOf(StageStatus.Done));
        Assert.Equal(Rules.Tone.Current, Rules.ToneOf(StageStatus.Current));
        Assert.Equal(Rules.Tone.Late, Rules.ToneOf(StageStatus.Late));
        Assert.Equal(Rules.Tone.Planned, Rules.ToneOf(StageStatus.Planned));
    }

    private static EmbedOptions Options(params (string, string?)[] pairs) =>
        EmbedOptions.From(new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Item1, p.Item2))).Build());

    [Fact]
    public void 허용_출처는_배열과_한_줄_모두_받고_기본은_모든_사이트다()
    {
        Assert.Equal("frame-ancestors 'self' *", Options().Csp);
        Assert.Equal("frame-ancestors 'self' *", new EmbedOptions().Csp);
        Assert.Equal("frame-ancestors 'self'", Options(("Embed:FrameAncestors:0", "self")).Csp);
        Assert.Equal("frame-ancestors 'self'", Options(("Embed:FrameAncestors", "'self'")).Csp);
        Assert.Equal("frame-ancestors 'self' https://weekly.example.local http://10.0.0.5:8080",
            Options(("Embed:FrameAncestors:0", "https://weekly.example.local"), ("Embed:FrameAncestors:1", "http://10.0.0.5:8080")).Csp);
        Assert.Equal("frame-ancestors 'self' https://a.local https://b.local", Options(("Embed:FrameAncestors", "https://a.local, https://b.local")).Csp);
    }

    [Theory]
    [InlineData("weekly.example.local")]
    [InlineData("https://a.local/path")]
    [InlineData("https://a.local'; script-src *")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user@a.local")]
    [InlineData("self, https://a.local")]
    public void 출처_모양이_아니면_시작할_때_멈춘다(string value) =>
        Assert.Throws<InvalidOperationException>(() => Options(("Embed:FrameAncestors:0", value)));
}
