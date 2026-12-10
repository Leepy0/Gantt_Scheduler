using System.Net;
using GanttScheduler.Domain;

namespace GanttScheduler.Tests;

// 날짜 칸 달력(datepicker.js)이 묻는 /api/holidays·/api/workdays
public partial class HttpTests
{
    [Fact]
    public async Task 날짜_달력은_연도별_공휴일과_기간의_근무일_수를_받는다()
    {
        // 다른 시험의 일정에 닿지 않게 먼 해에 넣는다. 2040-05-01(화)·05-05(토, 주말 공휴일)
        using (var s = _factory.Db.NewScope())
        {
            s.Db.Holidays.Add(new Holiday { Date = new DateOnly(2040, 5, 1), Name = "시험 공휴일" });
            s.Db.Holidays.Add(new Holiday { Date = new DateOnly(2040, 5, 5), Name = "시험 주말 공휴일" });
            await s.Db.SaveChangesAsync();
        }
        var client = await RegisteredClientAsync();

        var hol = await OkJsonAsync(await client.GetAsync("/api/holidays?year=2040"));
        var list = hol.GetProperty("holidays").EnumerateArray().Select(h => h.GetProperty("date").GetString()).ToList();
        Assert.Equal(new[] { "2040-05-01", "2040-05-05" }, list);
        Assert.Equal("시험 공휴일", hol.GetProperty("holidays")[0].GetProperty("name").GetString());

        // 04-30(월) ~ 05-06(일): 7일 = 근무일 4 + 주말 2 + 평일 공휴일 1. 끝(일)을 근무일에 맞추면 05-04(금)
        var w = await OkJsonAsync(await client.GetAsync("/api/workdays?from=2040-04-30&to=2040-05-06"));
        Assert.Equal(7, w.GetProperty("days").GetInt32());
        Assert.Equal(4, w.GetProperty("workDays").GetInt32());
        Assert.Equal(2, w.GetProperty("weekendDays").GetInt32());
        Assert.Equal(1, w.GetProperty("holidayDays").GetInt32());
        Assert.Equal("2040-05-04", w.GetProperty("endWork").GetString());

        // 근무일이 없는 기간은 맞출 날이 없다
        var none = await OkJsonAsync(await client.GetAsync("/api/workdays?from=2040-05-05&to=2040-05-06"));
        Assert.Equal(0, none.GetProperty("workDays").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, none.GetProperty("endWork").ValueKind);

        // 잘못된 날짜·거꾸로 된 기간·연도 없음은 400
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/workdays?from=2040-5-1&to=2040-05-06")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/workdays?from=2040-05-06&to=2040-05-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/holidays")).StatusCode);
    }
}
