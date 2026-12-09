using GanttScheduler.Data;
using GanttScheduler.Domain;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Services;

// 계층의 제품군(위치 2단계)은 모든 법인에 공통이다(사용자 요청 — 법인마다 같은 제품군을 따로 넣지 않게).
// DB 구조는 그대로 두고(법인 아래 2단계 항목, 과제가 Id 로 가리킨다) 같은 이름의 제품군을 모든 법인 아래에 맞춰 둔다:
// 추가·이름 바꾸기·사용 중지·순서·삭제는 같은 이름의 모든 법인 항목에 함께 하고, 새 법인에는 공통 제품군을 만든다.
// 라인·층은 법인·제품군마다 따로다. 옛 데이터(법인마다 다른 제품군)는 시작할 때 빠진 이름만 채운다 — 지우거나 합치지 않는다
public partial class MasterService
{
    // 공통 제품군 목록: 이름(공백·대소문자 무시)별로 하나, 순서는 가장 앞선 순서 값
    private static List<(string Name, int Sort, bool Active)> CommonGroups(IEnumerable<Location> all) =>
        all.Where(l => l.Level == 2)
            .GroupBy(l => Key(l.Name))
            .Select(g => (Name: g.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).First().Name, Sort: g.Min(x => x.SortOrder), Active: g.Any(x => x.IsActive)))
            .OrderBy(x => x.Sort).ThenBy(x => x.Name)
            .ToList();

    // 모든 법인에 공통 제품군이 있게 한다(빠진 것만 만든다). 만든 수
    public static int EnsureCommonGroups(AppDb db, List<Location> all)
    {
        var groups = CommonGroups(all);
        var made = 0;
        foreach (var corp in all.Where(l => l.Level == 1).ToList())
        {
            var mine = all.Where(l => l.Level == 2 && (l.ParentId == corp.Id && corp.Id != 0 || ReferenceEquals(l.Parent, corp))).ToList();
            foreach (var g in groups)
            {
                if (mine.Any(m => Same(m.Name, g.Name))) continue;
                var e = new Location { Level = 2, Name = g.Name, SortOrder = g.Sort, IsActive = g.Active };
                if (corp.Id == 0) e.Parent = corp; else e.ParentId = corp.Id;
                db.Locations.Add(e);
                all.Add(e);
                made++;
            }
        }
        return made;
    }

    // 시작할 때 한 번(멱등): 법인마다 빠진 공통 제품군을 채운다
    public static async Task<int> SyncCommonGroupsAsync(AppDb db)
    {
        var all = await db.Locations.ToListAsync();
        var made = EnsureCommonGroups(db, all);
        if (made > 0) await db.SaveChangesAsync();
        return made;
    }

    // 같은 이름의 제품군(모든 법인). name 은 바꾸기 전 이름
    private async Task<List<Location>> SameGroupsAsync(string name)
    {
        var level2 = await _db.Locations.Where(l => l.Level == 2).ToListAsync();
        return level2.Where(l => Same(l.Name, name)).ToList();
    }
}
