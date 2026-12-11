using GanttScheduler.Domain;
using GanttScheduler.Services;
using Microsoft.EntityFrameworkCore;

namespace GanttScheduler.Data;

public static class DbInitializer
{
    public static async Task InitAsync(IServiceProvider sp)
    {
        var db = sp.GetRequiredService<AppDb>();
        var cfg = sp.GetRequiredService<IConfiguration>();
        var clock = sp.GetRequiredService<IClock>();
        var env = sp.GetRequiredService<IHostEnvironment>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer");

        // 두 DB 모두 마이그레이션으로 구조를 올린다 (SQL Server: Data/Migrations, SQLite: Data/Migrations/Sqlite — SqliteAppDb 가 고른다).
        // SQLite 는 마이그레이션을 도입(0.6.0)하기 전에 EnsureCreated 로 만든 DB 가 있을 수 있어 먼저 적용 이력을 맞춘다
        if (!db.Database.IsSqlServer()) await BaselineLegacySqliteAsync(db, cfg, env, clock, log);
        await db.Database.MigrateAsync();

        await Seeder.SeedMastersAsync(db);
        if (cfg.GetValue<bool>("Seed:Demo")) await Seeder.SeedDemoAsync(db, clock);
        // 제품군을 모든 법인 공통으로 바꾸기 전(0.10.2)에 법인마다 따로 넣은 제품군: 빠진 법인에 같은 이름을 채운다(멱등 — 지우거나 합치지 않는다)
        var groups = await GanttScheduler.Services.MasterService.SyncCommonGroupsAsync(db);
        if (groups > 0) log.LogInformation("제품군 법인 공통: 법인별로 빠진 제품군 {Count}개를 채움", groups);
        // 계획 일정 차수 이력이 생기기 전에 확정한 과제에 1차를 만든다(멱등 — 이미 차수가 있으면 건너뛴다)
        var migrated = await GanttScheduler.Services.BaselineHistory.EnsureFirstRoundsAsync(db);
        if (migrated > 0) log.LogInformation("계획 일정 차수 이력: 과제 {Count}건의 기존 계획 일정을 1차로 옮김", migrated);
        // 종료일 열이 생기기 전에 끝난(완료·중단) 과제의 종료일을 한 번 채운다(멱등 — 값이 있으면 건너뛴다)
        var closed = await GanttScheduler.Services.ClosedDates.FillAsync(db, clock.Today);
        if (closed > 0) log.LogInformation("과제 종료일: 완료·중단 과제 {Count}건의 종료일을 채움", closed);
    }

    // 마이그레이션 도입 전 SQLite DB(마이그레이션 이력 표가 없는데 내용이 있는 파일) 처리.
    // 옆의 gantt.db.schema 가 그때 모델의 해시(SqliteAppDb.LegacySchemaHash)와 같으면 첫 마이그레이션을 적용된 것으로 표시해 그대로 이어 쓴다.
    // 다르면 그보다 오래된 구조라 올릴 방법이 없다 — 개발 환경은 지우고(샘플뿐), 그 밖에서는 지우지 않고 옆에 남긴 뒤 새로 만든다
    private static async Task BaselineLegacySqliteAsync(AppDb db, IConfiguration cfg, IHostEnvironment env, IClock clock, ILogger log)
    {
        var path = AppPaths.Sqlite(cfg, env.ContentRootPath);
        var marker = path + ".schema";
        // 비어 있지 않은 파일인데 적용된 마이그레이션이 없다 = 도입 전 DB (이력 표가 없으면 EF 는 빈 목록을 준다)
        var legacy = File.Exists(path) && new FileInfo(path).Length > 0 && !(await db.Database.GetAppliedMigrationsAsync()).Any();
        if (legacy)
        {
            var hash = File.Exists(marker) ? (await File.ReadAllTextAsync(marker)).Trim() : null;
            if (hash == SqliteAppDb.LegacySchemaHash)
            {
                var first = db.Database.GetMigrations().First();
                var product = typeof(DbContext).Assembly.GetName().Version?.ToString(3) ?? "10.0.0";
                // EF 가 만드는 것과 같은 이력 표 (Microsoft.EntityFrameworkCore.Sqlite 의 HistoryRepository)
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);");
                await db.Database.ExecuteSqlRawAsync("INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({0}, {1});", new object[] { first, product });
                log.LogInformation("마이그레이션 도입 전에 만든 SQLite DB 를 그대로 이어 씀 (적용 표시 {Migration})", first);
            }
            else if (env.IsDevelopment())
            {
                log.LogWarning("모델이 바뀌어 SQLite DB 를 새로 만듦 (기존 미리보기 데이터는 삭제됨)");
                await db.Database.EnsureDeletedAsync();
            }
            else
            {
                // 적용 이력을 읽느라 연 연결(풀)이 옛 파일을 계속 가리키지 않게 먼저 닫는다 (Windows 는 열린 파일을 옮기지 못한다)
                await db.Database.CloseConnectionAsync();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                var backup = SetAside(path, clock.UtcNow);
                log.LogWarning("마이그레이션 도입 전의 SQLite DB 구조를 알 수 없어 새로 만듦. 기존 DB 는 {Backup} 로 옮겨 둠", backup);
            }
        }
        // 구조 표시 파일은 더 쓰지 않는다 (구조는 마이그레이션 이력으로 본다)
        if (File.Exists(marker)) File.Delete(marker);
    }

    public static string SchemaHash(string script) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script)));

    // SQLite 파일(그리고 WAL 보조 파일)을 gantt.db.<시각>.bak 으로 옮긴다. 옮긴 이름을 돌려준다.
    // 옮기지 못하면(다른 프로그램이 잡고 있음) 지우지 않고 시작을 멈춘다 — 데이터를 잃는 것보다 낫다
    internal static string SetAside(string path, DateTime utcNow)
    {
        var backup = $"{path}.{utcNow:yyyyMMddHHmmss}.bak";
        if (File.Exists(path)) File.Move(path, backup);
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (File.Exists(path + suffix)) File.Move(path + suffix, backup + suffix);
        return backup;
    }
}

// 설정에서 파일 경로를 푼다 (상대 경로는 앱 폴더 기준)
public static class AppPaths
{
    public static string Sqlite(IConfiguration cfg, string contentRoot) =>
        Resolve(cfg["Database:SqlitePath"] ?? "App_Data/gantt.db", contentRoot);

    public static string Uploads(IConfiguration cfg, string contentRoot) =>
        Resolve(cfg["Storage:Path"] ?? "App_Data/uploads", contentRoot);

    public static string Keys(IConfiguration cfg, string contentRoot) =>
        Resolve(cfg["Storage:KeyPath"] ?? "App_Data/keys", contentRoot);

    public static string Updates(IConfiguration cfg, string contentRoot) =>
        Resolve(cfg["Update:Path"] ?? "App_Data/updates", contentRoot);

    // 메일 요약의 마지막 실행 기록 (하루 한 번만 보내기 위해)
    public static string Notify(IConfiguration cfg, string contentRoot) =>
        Resolve(cfg["Notify:StatePath"] ?? "App_Data/notify.json", contentRoot);

    private static string Resolve(string path, string contentRoot) =>
        Path.IsPathRooted(path) ? path : Path.Combine(contentRoot, path);
}

public static class Seeder
{
    // 기준 정보 기본값 — 테이블이 비어 있을 때만 넣는다 (공휴일은 해마다: 그 해 공휴일이 하나도 없을 때)
    public static async Task SeedMastersAsync(AppDb db)
    {
        if (!await db.Categories.AnyAsync())
        {
            var automation = Cat("물류 자동화", CategoryKind.Automation, 1,
                ("검토", StageKind.Normal), ("품의", StageKind.Normal), ("발주", StageKind.Normal), ("제작", StageKind.Normal),
                ("검수", StageKind.Inspection), ("입고", StageKind.Inbound), ("설치", StageKind.Normal), ("안정화", StageKind.Normal));
            Checks(automation, "검수", "FAT 성적서 확인", "주행 시험 결과 승인", "안전 점검 완료");
            Checks(automation, "입고", "통관 서류 확인", "수량·외관 검수");
            var general = Cat("물류", CategoryKind.General, 2,
                ("검토", StageKind.Normal), ("보고", StageKind.Normal), ("적용", StageKind.Normal));
            var container = Cat("용기", CategoryKind.Container, 3,
                ("검토", StageKind.Normal), ("품의", StageKind.Normal), ("발주", StageKind.Normal), ("제작", StageKind.Normal),
                ("입고", StageKind.Normal), ("적용", StageKind.Normal));
            var simulation = Cat("Simulation", CategoryKind.General, 4,
                ("데이터 수집", StageKind.Normal), ("모델링", StageKind.Normal), ("검증", StageKind.Normal), ("보고", StageKind.Normal));
            // 모델링은 데이터 수집과 동시에 진행한다(선후 관계 없음 — 규칙 23). 샘플에서 동시 진행 단계의 초안·간격을 볼 수 있게
            simulation.StageTemplates.First(t => t.Name == "모델링").Parallel = true;

            // 기본 기간(근무일) — 등록 화면의 목표일 초안. 해외 입고는 법인마다 운송 기간이 달라 비워 두고 추천 입고일(검수일 + 해상 운송)을 쓴다
            Durations(automation, 10, 10, 5, 40, 5, null, 10, 20);
            Durations(general, 10, 5, 15);
            Durations(container, 5, 10, 5, 20, 10, 10);
            Durations(simulation, 10, 15, 10, 5);
            // 유형 템플릿 작업 — 등록할 때 단계마다 함께 만든다(시작·기간은 근무일, 선행은 같은 단계 안)
            Works(container, "검토", ("현장 실사", 0, 3, null), ("용기 사양 검토", 3, 5, "현장 실사"));
            Works(container, "제작", ("시제품 제작", 0, 10, null), ("시제품 검증", 10, 5, "시제품 제작"));

            // 과제명 규칙 — 등록 화면이 고른 기본 정보로 이름을 채운다(비운 유형은 ProjectTitle.DefaultRule)
            automation.TitleRule = "{법인} {제품군} {라인} {기기} {차수} {구분}";
            container.TitleRule = "{법인} {제품군} {용기} {구분}";

            db.Categories.AddRange(automation, general, container, simulation);
        }

        if (!await db.EquipmentTypes.AnyAsync())
        {
            var order = 0;
            foreach (var top in new[] { "AGV", "AMR" })
            {
                var parent = new EquipmentType { Name = top, SortOrder = ++order };
                db.EquipmentTypes.Add(parent);
                var sub = 0;
                foreach (var name in new[] { "ANT", "Belt", "Roller", "상차형" })
                    db.EquipmentTypes.Add(new EquipmentType { Name = name, Parent = parent, SortOrder = ++sub });
            }
            db.EquipmentTypes.Add(new EquipmentType { Name = "컨베이어", SortOrder = ++order });
            db.EquipmentTypes.Add(new EquipmentType { Name = "리프터", SortOrder = ++order });
        }

        if (!await db.ContainerTypes.AnyAsync())
        {
            var order = 0;
            foreach (var name in new[] { "파렛트", "대차", "플라스틱 박스", "철제 랙" })
                db.ContainerTypes.Add(new ContainerType { Name = name, SortOrder = ++order });
        }

        // 과제 구분 — 과제명 규칙의 {구분} 후보
        if (!await db.ProjectPurposes.AnyAsync())
        {
            var order = 0;
            foreach (var name in new[] { "도입", "증설", "교체", "개선", "검토", "표준화" })
                db.ProjectPurposes.Add(new ProjectPurpose { Name = name, SortOrder = ++order });
        }

        // 지연 사유 분류 — 일정 변경 사유 시트의 '분류' 선택과 변경 분석의 원인 파레토(S10)
        if (!await db.DelayReasons.AnyAsync())
        {
            var order = 0;
            foreach (var name in new[] { "자재·납품 지연", "설계·사양 변경", "협력사 일정", "고객·현업 요청", "인력·우선순위", "품질·시험 문제", "기타" })
                db.DelayReasons.Add(new DelayReason { Name = name, SortOrder = ++order });
        }

        // 공휴일은 해마다 따로 본다: 내장 목록의 해 중 그 해 공휴일이 하나도 없는 해만 채운다. 서버는 시작할 때마다 이 일을 하므로
        // 새 릴리스가 다음 해 공휴일을 실어 보내면 운영 중인 서버에도 들어간다(예전에는 표가 비어 있을 때만 넣어 다음 해가 조용히 빠졌다).
        // 관리자가 일부를 지운 해는 다른 날이 남아 있으므로 다시 채우지 않는다. 내장 목록에 없는 해는 관리자 알림(OpsAlerts)이 10월부터 알린다
        var years = (await db.Holidays.AsNoTracking().Select(h => h.Date).ToListAsync()).Select(d => d.Year).ToHashSet();
        foreach (var (date, name) in KoreanHolidays().Where(h => !years.Contains(h.Date.Year)))
            db.Holidays.Add(new Holiday { Date = date, Name = name });

        await db.SaveChangesAsync();
    }

    private static void Checks(Category category, string stage, params string[] items)
    {
        var template = category.StageTemplates.First(t => t.Name == stage);
        var i = 0;
        foreach (var text in items)
            template.CheckItems.Add(new TemplateCheckItem { Text = text, SortOrder = ++i });
    }

    private static void Works(Category category, string stage, params (string Title, int Offset, int Days, string? After)[] items)
    {
        var template = category.StageTemplates.First(t => t.Name == stage);
        var i = 0;
        foreach (var (title, offset, days, after) in items)
            template.Works.Add(new TemplateWork
            {
                Title = title, OffsetWorkDays = offset, DurationWorkDays = days, SortOrder = ++i,
                PredecessorTemplateWork = after == null ? null : template.Works.First(w => w.Title == after),
            });
    }

    private static void Durations(Category category, params int?[] days)
    {
        var templates = category.StageTemplates.OrderBy(t => t.SortOrder).ToList();
        for (var i = 0; i < templates.Count && i < days.Length; i++) templates[i].DefaultWorkDays = days[i];
    }

    private static Category Cat(string name, CategoryKind kind, int order, params (string Name, StageKind Kind)[] stages)
    {
        var c = new Category { Name = name, Kind = kind, SortOrder = order };
        var i = 0;
        foreach (var s in stages)
            c.StageTemplates.Add(new StageTemplate { Name = s.Name, Kind = s.Kind, SortOrder = ++i });
        return c;
    }

    // 내장 공휴일: 정부가 확정 발표한 해(월력요항)만 넣는다 — 2026~2027 (대체공휴일 포함).
    // 2028년 이후는 대체·임시 공휴일이 아직 정해지지 않아 넣지 않는다(틀린 날이 들어가면 조용히 근무일이 틀린다). 그 해는 관리 화면에서
    // 여러 줄 붙여넣기로 넣거나, 발표 뒤의 릴리스가 여기에 더하면 다음 시작 때 채워진다. 기준 정보 시드 외에 시험에서도 쓴다
    internal static IEnumerable<(DateOnly Date, string Name)> KoreanHolidays()
    {
        (int y, int m, int d, string n)[] rows =
        {
            (2026, 1, 1, "신정"), (2026, 2, 16, "설날 연휴"), (2026, 2, 17, "설날"), (2026, 2, 18, "설날 연휴"),
            (2026, 3, 1, "삼일절"), (2026, 3, 2, "대체공휴일(삼일절)"), (2026, 5, 1, "노동절"), (2026, 5, 5, "어린이날"),
            (2026, 5, 24, "부처님오신날"), (2026, 5, 25, "대체공휴일(부처님오신날)"), (2026, 6, 3, "지방선거"),
            (2026, 6, 6, "현충일"), (2026, 7, 17, "제헌절"), (2026, 8, 15, "광복절"), (2026, 8, 17, "대체공휴일(광복절)"),
            (2026, 9, 24, "추석 연휴"), (2026, 9, 25, "추석"), (2026, 9, 26, "추석 연휴"),
            (2026, 10, 3, "개천절"), (2026, 10, 5, "대체공휴일(개천절)"), (2026, 10, 9, "한글날"), (2026, 12, 25, "성탄절"),

            (2027, 1, 1, "신정"), (2027, 2, 6, "설날 연휴"), (2027, 2, 7, "설날"), (2027, 2, 8, "설날 연휴"),
            (2027, 2, 9, "대체공휴일(설날)"), (2027, 3, 1, "삼일절"), (2027, 5, 1, "노동절"), (2027, 5, 3, "대체공휴일(노동절)"),
            (2027, 5, 5, "어린이날"), (2027, 5, 13, "부처님오신날"), (2027, 6, 6, "현충일"),
            (2027, 7, 17, "제헌절"), (2027, 7, 19, "대체공휴일(제헌절)"), (2027, 8, 15, "광복절"), (2027, 8, 16, "대체공휴일(광복절)"),
            (2027, 9, 14, "추석 연휴"), (2027, 9, 15, "추석"), (2027, 9, 16, "추석 연휴"),
            (2027, 10, 3, "개천절"), (2027, 10, 4, "대체공휴일(개천절)"), (2027, 10, 9, "한글날"), (2027, 10, 11, "대체공휴일(한글날)"),
            (2027, 12, 25, "성탄절"), (2027, 12, 27, "대체공휴일(성탄절)"),
        };
        foreach (var r in rows) yield return (new DateOnly(r.y, r.m, r.d), r.n);
    }

    // 미리보기·개발용 샘플 과제 — 과제가 하나도 없을 때만 넣는다. 날짜는 오늘 기준 상대값
    public static async Task SeedDemoAsync(AppDb db, IClock clock)
    {
        if (await db.Projects.AnyAsync()) return;

        var today = clock.Today;
        var now = clock.UtcNow;
        DateOnly D(int offset) => today.AddDays(offset);

        // 조직: 그룹 → 파트
        OrgUnit Org(string name, int order, OrgUnit? parent = null)
        {
            var u = new OrgUnit { Name = name, Level = parent == null ? 1 : 2, Parent = parent, SortOrder = order };
            db.OrgUnits.Add(u);
            return u;
        }
        var logistics = Org("운영기술그룹", 1);
        var autoPart = Org("자동화파트", 1, logistics);
        var innoPart = Org("운영혁신파트", 2, logistics);
        var facility = Org("설비그룹", 2);
        var facilityPart = Org("설비파트", 1, facility);

        // 사용자 (접속 IP 없이 담당자로만 등록)
        var kim = new AppUser { Name = "김물류", OrgUnit = autoPart, CreatedAt = now };
        var lee = new AppUser { Name = "이자동", OrgUnit = autoPart, CreatedAt = now };
        var park = new AppUser { Name = "박설비", OrgUnit = facilityPart, CreatedAt = now };
        var choi = new AppUser { Name = "최모델", OrgUnit = innoPart, CreatedAt = now };
        db.Users.AddRange(kim, lee, park, choi);

        // 위치 계층
        Location Corp(string name, string country, int lead, int order)
        {
            var l = new Location { Level = 1, Name = name, Country = country, OceanLeadDays = lead, SortOrder = order };
            db.Locations.Add(l);
            return l;
        }
        Location Child(Location parent, string name, int order)
        {
            var l = new Location { Level = parent.Level + 1, Name = name, Parent = parent, SortOrder = order };
            db.Locations.Add(l);
            return l;
        }

        var hq = Corp("한국", "대한민국", 0, 1);
        hq.ShortName = "본사";     // 과제명 규칙의 {법인}은 약칭을 쓴다
        var regionA = Corp("동남아", "동남아", 12, 2);
        var regionB = Corp("미주", "미주", 35, 3);
        var regionC = Corp("유럽", "유럽", 45, 4);

        var hqA = Child(hq, "A제품", 1);
        var hqB = Child(hq, "B제품", 2);
        var hqA3 = Child(hqA, "3라인", 1);
        var hqA3F1 = Child(hqA3, "1F", 1);
        Child(hqA3, "2F", 2);
        var hqA5 = Child(hqA, "5라인", 2);
        var hqB1 = Child(hqB, "1라인", 1);
        var regionAC = Child(regionA, "C제품", 1);
        var regionAA = Child(regionA, "A제품", 2);
        var regionAC2 = Child(regionAC, "2라인", 1);
        var regionAA1 = Child(regionAA, "1라인", 1);
        var regionBB = Child(regionB, "B제품", 1);
        var regionBA = Child(regionB, "A제품", 2);
        var regionCC = Child(regionC, "C제품", 1);

        foreach (var name in new[] { "A로보틱스", "B오토메이션", "C용기" })
            db.Vendors.Add(new Vendor { Name = name });

        await db.SaveChangesAsync();

        // 컬렉션 두 겹(템플릿 → 체크 항목)은 나눠 읽는 방식을 정해 둔다 (정하지 않으면 EF 가 시작할 때마다 경고한다)
        var cats = await db.Categories.Include(c => c.StageTemplates).ThenInclude(t => t.CheckItems).AsSplitQuery().ToListAsync();

        // 템플릿 묶음 견본 — 기본 단계 대신 고를 수 있는 다른 구성(증설은 검토·품의를 줄이고 설치·안정화 위주)
        if (cats.FirstOrDefault(c => c.Name == "물류 자동화") is { } autoCat && !await db.TemplateSets.AnyAsync())
        {
            db.TemplateSets.Add(new TemplateSet
            {
                CategoryId = autoCat.Id, Name = "AGV 증설", SortOrder = 1,
                Body = string.Join("\n",
                    TemplateSetText.Header,
                    "검토,,,5,,", "검토,현장 실사,0,2,,", "검토,추가 대수 산정,2,3,현장 실사,",
                    "발주,,,5,,", "제작,,,20,,", "제작,제작,0,15,,", "제작,FAT,15,5,제작,",
                    "입고,,,,,", "설치,,,5,,", "설치,기계 설치,0,3,,", "설치,시운전,3,2,기계 설치,",
                    "안정화,,,10,,") + "\n",
            });
            await db.SaveChangesAsync();
        }
        var cal = new WorkCalendar((await db.Holidays.ToListAsync()).Select(h => h.Date));
        var equip = await db.EquipmentTypes.Include(e => e.Parent).ToListAsync();
        var cont = await db.ContainerTypes.ToListAsync();
        Category CatOf(string name) => cats.First(c => c.Name == name);
        EquipmentType Eq(string parent, string name) => equip.First(e => e.Name == name && e.Parent != null && e.Parent.Name == parent);
        ContainerType Ct(string name) => cont.First(c => c.Name == name);

        // 과제 생성: 유형의 단계 템플릿을 복사하고, (목표일 오프셋, 완료일 오프셋)을 순서대로 채운다
        Project Make(string title, string category, Location corp, Location loc, AppUser owner, int startOffset,
                     ProjectState state, params (int? Target, int? Done)[] dates)
        {
            var cat = CatOf(category);
            var p = new Project
            {
                Title = title, CategoryId = cat.Id, CorporationId = corp.Id, LocationId = loc.Id,
                OwnerId = owner.Id, CreatedById = owner.Id, State = state, StartDate = D(startOffset),
                CreatedAt = now.AddDays(startOffset), UpdatedAt = now,
            };
            var i = 0;
            foreach (var t in cat.StageTemplates.OrderBy(t => t.SortOrder))
            {
                var d = i < dates.Length ? dates[i] : (null, null);
                var stage = new Stage
                {
                    Name = t.Name, Kind = t.Kind, SortOrder = t.SortOrder,
                    TargetDate = d.Target == null ? null : D(d.Target.Value),
                    CompletedDate = d.Done == null ? null : D(d.Done.Value),
                };
                // 체크리스트 복사 — 완료한 단계는 모두 체크된 상태로
                foreach (var c in t.CheckItems.OrderBy(c => c.SortOrder))
                {
                    stage.Checks.Add(new CheckItem
                    {
                        Text = c.Text, SortOrder = c.SortOrder, IsDone = d.Done != null,
                        DoneById = d.Done != null ? owner.Id : null,
                        DoneAt = d.Done != null ? now.AddDays(d.Done.Value) : null,
                    });
                }
                p.Stages.Add(stage);
                i++;
            }
            p.Activities.Add(new Activity { Type = ActivityType.Created, Text = "과제 등록", UserId = owner.Id, At = now.AddDays(startOffset) });
            p.ClosedOn = Rules.ClosedOn(p, D(0));
            db.Projects.Add(p);
            return p;
        }

        WorkItem Work(Project p, string stage, string title, AppUser owner, int planStart, int planEnd,
                      int? actualStart = null, int? actualEnd = null, int progress = 0, AppUser? co = null)
        {
            var w = new WorkItem
            {
                Title = title, OwnerId = owner.Id, CoOwnerId = co?.Id,
                PlanStart = D(planStart), PlanEnd = D(planEnd),
                ActualStart = actualStart == null ? null : D(actualStart.Value),
                ActualEnd = actualEnd == null ? null : D(actualEnd.Value),
                Progress = actualEnd != null ? 100 : progress, CreatedAt = now,
            };
            p.Stages.First(s => s.Name == stage).Works.Add(w);
            return w;
        }

        // 계획 일정: 단계별 최초 목표일 오프셋을 순서대로 지정. 작업 계획 일정은 단계가 밀린 만큼 앞당겨 잡는다
        void Baseline(Project p, params int?[] offsets)
        {
            p.BaselineAt = p.CreatedAt.AddDays(1);
            var i = 0;
            foreach (var s in p.Stages.OrderBy(s => s.SortOrder))
            {
                s.BaselineDate = i < offsets.Length && offsets[i] != null ? D(offsets[i]!.Value) : s.TargetDate;
                var slip = s.BaselineDate != null && s.TargetDate != null ? s.TargetDate.Value.DayNumber - s.BaselineDate.Value.DayNumber : 0;
                foreach (var w in s.Works)
                {
                    w.BaselineStart = w.PlanStart.AddDays(-slip);
                    w.BaselineEnd = w.PlanEnd.AddDays(-slip);
                }
                i++;
            }
        }

        // 의존 관계: 서비스와 같은 규칙(Rules.Reschedule)으로 아직 시작하지 않은 후행 작업을 기간을 유지한 채 뒤로 민다
        void Link(Project p, WorkItem from, WorkItem to)
        {
            p.Links.Add(new WorkLink { Predecessor = from, Successor = to });
            foreach (var m in Rules.Reschedule(p, cal, new[] { to }))
            {
                m.Work.PlanStart = m.NewStart;
                m.Work.PlanEnd = m.NewEnd;
            }
        }

        void Note(Project p, ActivityType type, string text, AppUser user, int dayOffset, string? reason = null)
            => p.Activities.Add(new Activity { Type = type, Text = text, Reason = reason, UserId = user.Id, At = now.AddDays(dayOffset) });

        // 1) 정상 진행 — 검수 단계, 세부 작업 있음
        var p1 = Make("본사 A제품 3라인 AGV 도입", "물류 자동화", hq, hqA3F1, kim, -120, ProjectState.Active,
            (-100, -102), (-80, -78), (-60, -60), (-10, -8), (5, null), (12, null), (30, null), (50, null));
        p1.Vendor = "A로보틱스";
        p1.Description = "A제품 3라인 1층 자재 공급을 AGV 12대로 전환";
        p1.Equipments.Add(new ProjectEquipment { EquipmentTypeId = Eq("AGV", "ANT").Id, Quantity = 12 });
        var fat = Work(p1, "검수", "FAT 준비", lee, -7, -3, -6, -3);
        var drive = Work(p1, "검수", "주행 시험", lee, -2, 3, -1, null, 40, park);
        Work(p1, "검수", "검수 문서 검토", kim, 1, 5);
        Link(p1, fat, drive);
        Baseline(p1);
        var firstCheck = p1.Stages.First(s => s.Name == "검수").Checks.First();
        firstCheck.IsDone = true;
        firstCheck.DoneById = lee.Id;
        firstCheck.DoneAt = now.AddDays(-3);
        Note(p1, ActivityType.Comment, "주행 시험 1차 결과 양호. 곡선 구간 속도만 재확인 예정", lee, -1);

        // 2) 지연 — 제작 단계가 목표일을 넘김, 세부 작업도 지연
        var p2 = Make("동남아 C제품 2라인 AMR 확대", "물류 자동화", regionA, regionAC2, lee, -90, ProjectState.Active,
            (-75, -76), (-60, -58), (-45, -40), (-6, null), (10, null), (25, null), (40, null), (60, null));
        p2.Vendor = "B오토메이션";
        p2.Equipments.Add(new ProjectEquipment { EquipmentTypeId = Eq("AMR", "Belt").Id, Quantity = 8 });
        p2.Equipments.Add(new ProjectEquipment { EquipmentTypeId = Eq("AMR", "Roller").Id, Quantity = 4 });
        var frame = Work(p2, "제작", "프레임 제작", park, -38, -24, -38, -21);
        var controller = Work(p2, "제작", "제어기 조립", park, -22, -9, -19, null, 70);
        var shipping = Work(p2, "제작", "출하 검사", lee, -8, -6);
        Link(p2, frame, controller);
        Link(p2, controller, shipping);
        Baseline(p2, -75, -60, -45, -20, -4, 11, 26, 46);   // 제작부터 2주씩 밀린 상태
        Note(p2, ActivityType.TargetChanged, "제작 목표일 변경", lee, -30, "협력사 부품 수급 지연으로 2주 순연");
        Note(p2, ActivityType.Comment, "제어기 보드 입고 완료, 조립 재개", park, -12);

        // 3) 목표일 임박 — 용기
        var p3 = Make("미주 B제품 용기 표준화", "용기", regionB, regionBB, kim, -45, ProjectState.Active,
            (-30, -31), (-12, -12), (3, null), (30, null), (65, null), (80, null));
        p3.Vendor = "C용기";
        p3.Containers.Add(new ProjectContainer { ContainerTypeId = Ct("파렛트").Id, Quantity = 400 });
        p3.Containers.Add(new ProjectContainer { ContainerTypeId = Ct("플라스틱 박스").Id, Quantity = 1200 });

        // 4) Simulation — 모델링 진행 중
        var p4 = Make("본사 2공장 물류 동선 Simulation", "Simulation", hq, hqA5, choi, -30, ProjectState.Active,
            (-14, -15), (7, null), (20, null), (28, null));
        var layout = Work(p4, "모델링", "레이아웃 반영", choi, -14, -8, -14, -9);
        var logic = Work(p4, "모델링", "AGV 로직 구현", choi, -8, 4, -8, null, 55);
        var scenario = Work(p4, "모델링", "시나리오 정의", kim, 2, 7);
        Baseline(p4, -14, 4, 17, 25);
        Link(p4, layout, logic);
        Link(p4, logic, scenario);

        // 5) 지연 — 첫 단계부터 밀림
        Make("유럽 C제품 창고 입출고 개선", "물류", regionC, regionCC, kim, -20, ProjectState.Active,
            (-3, null), (10, null), (30, null));

        // 6) 보류
        var p6 = Make("한국 B제품 1라인 리프터 교체", "물류 자동화", hq, hqB1, park, -60, ProjectState.Hold,
            (-45, -44), (-20, null), (null, null), (null, null), (null, null), (null, null), (null, null), (null, null));
        p6.Equipments.Add(new ProjectEquipment { EquipmentTypeId = equip.First(e => e.Name == "리프터").Id, Quantity = 2 });
        Note(p6, ActivityType.StateChanged, "상태 변경: 진행 → 보류", park, -18, "투자 우선순위 조정으로 내년 재검토");

        // 7) 완료 — 통계용
        Make("동남아 A제품 1라인 AGV 2차 증설", "물류 자동화", regionA, regionAA1, lee, -230, ProjectState.Done,
            (-215, -214), (-195, -196), (-180, -178), (-120, -117), (-105, -104), (-90, -88), (-60, -61), (-30, -28));

        // 8) 완료 — 일반 물류
        Make("본사 A제품 용기 회수 프로세스 개선", "물류", hq, hqA, kim, -100, ProjectState.Done,
            (-80, -82), (-60, -57), (-35, -36));

        // 9) 막 등록 — 목표일 대부분 미정
        Make("미주 A제품 AGV 도입 검토", "물류 자동화", regionB, regionBA, kim, -2, ProjectState.Active,
            (14, null));

        await db.SaveChangesAsync();

        // 10) 프로젝트(과제 묶음) 견본 — 본사 물류 자동화 = 동선 Simulation + AGV 도입 + 용기 회수 개선.
        // Simulation 의 마지막 단계가 끝나야 AGV 의 안정화 단계를 시작하는 과제 간 연결을 하나 둔다(프로젝트 간트의 화살표)
        var group = new ProjectGroup
        {
            Name = "본사 물류 자동화", OwnerId = kim.Id, TargetDate = cal.NextWorkingDay(D(70)), State = ProjectState.Active,
            Description = "A제품 물류 자동화 — 동선 검토 결과로 AGV 운영 로직을 정하고 용기 회수 방식을 맞춘다",
            CreatedAt = now, UpdatedAt = now,
        };
        db.ProjectGroups.Add(group);
        await db.SaveChangesAsync();
        foreach (var gp in new[] { p1, p4 }) gp.GroupId = group.Id;
        if (await db.Projects.FirstOrDefaultAsync(x => x.Title == "본사 A제품 용기 회수 프로세스 개선") is { } p8) p8.GroupId = group.Id;
        var simLast = p4.Stages.OrderBy(x => x.SortOrder).Last();
        var agvLater = p1.Stages.OrderBy(x => x.SortOrder).Skip(7).FirstOrDefault();
        if (agvLater != null)
            db.StageLinks.Add(new StageLink { PredecessorStageId = simLast.Id, SuccessorStageId = agvLater.Id, LagDays = 0, CreatedAt = now });
        await db.SaveChangesAsync();
    }
}
