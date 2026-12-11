using System.Globalization;

namespace GanttScheduler.Services;

// 날짜 칸 달력(wwwroot/js/datepicker.js)이 묻는 가벼운 조회 두 가지.
// 달력은 모든 화면의 날짜 칸에서 뜨므로 화면마다 공휴일을 심지 않고 여기서 연도별로 받아 간다.
// 근무일 수·근무일 맞춤은 WorkCalendar 만 센다(JS 에서 다시 세지 않는다 — CLAUDE.md 계산 규칙)
public static class CalendarApi
{
    // 기간 요약을 셀 수 있는 최대 길이(약 10년). 잘못 고른 날짜로 큰 범위를 묻지 않게 막는다
    public const int MaxSpanDays = 3660;

    public static void MapCalendarApi(this IEndpointRouteBuilder app)
    {
        // 그 해의 공휴일 (관리 > 공휴일). 달력 칸의 회색 바탕·점·이름에 쓴다
        app.MapGet("/api/holidays", async (int? year, ProjectService projects) =>
        {
            if (year is not (>= 1900 and <= 9999)) return Results.Json(new { ok = false, error = "연도 확인" }, statusCode: 400);
            var list = (await projects.HolidaysAsync())
                .Where(h => h.Date.Year == year)
                .Select(h => new { date = Iso(h.Date), name = h.Name });
            return Results.Json(new { ok = true, year, holidays = list });
        });

        // from~to(양 끝 포함)의 달력일·근무일·주말·공휴일 수와, to 를 근무일에 맞춘 날(그날이 쉬는 날이면 직전 근무일).
        // 기간 달력의 요약 줄과 '+1주·+2주·+1달·월말' 단추가 쓴다
        app.MapGet("/api/workdays", async (string? from, string? to, ProjectService projects) =>
        {
            if (!TryDate(from, out var a) || !TryDate(to, out var b))
                return Results.Json(new { ok = false, error = "날짜 확인(yyyy-MM-dd)" }, statusCode: 400);
            if (b < a || b.DayNumber - a.DayNumber >= MaxSpanDays)
                return Results.Json(new { ok = false, error = "기간 확인" }, statusCode: 400);
            var cal = await projects.CalendarAsync();
            var days = b.DayNumber - a.DayNumber + 1;
            var work = cal.WorkingDays(a, b);
            var holidays = cal.WeekdayHolidays(a, b);
            var lastWork = cal.PrevWorkingDay(b);
            return Results.Json(new
            {
                ok = true,
                days,
                workDays = work,
                weekendDays = days - work - holidays,
                holidayDays = holidays,
                // 기간 안에 근무일이 없으면 비운다(맞출 날이 시작일보다 앞)
                endWork = lastWork >= a ? Iso(lastWork) : null,
            });
        });
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool TryDate(string? s, out DateOnly d) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
}
