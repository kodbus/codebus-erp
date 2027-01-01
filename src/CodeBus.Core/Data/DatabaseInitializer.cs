using Microsoft.EntityFrameworkCore;
using CodeBus.Core.Domain;

namespace CodeBus.Core.Data;

public static class DatabaseInitializer
{
    /// <summary>ينشئ قاعدة البيانات والجداول إن لم تكن موجودة، ويضبط إعدادات SQLite للأداء والتزامن.</summary>
    public static async Task InitializeAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        await db.Database.EnsureCreatedAsync(ct);

        // عطب ٢٨ ديسمبر (حيّ): كتلتا تعريف جدولَي الإطارات والوقائية وقعتا في فرع SQLite فلم تُنفَّذا على SQL Server،
        // فسقطت الشاشتان بخطأ ٢٠٨. صار تعريفهما في مكان واحد يُنادى هنا أولًا لكل مزوّد، وتناديه الخدمتان عند أول استخدام.
        await EnsureFleetMaintenanceTablesAsync(db, ct);

        // محو رسائل اختبار الوكيل الثلاث (أمر المالك ٢٩ ديسمبر): حذف كامل من الجدول، وقيد واحد في سجل التغييرات.
        // لا يمسّ هذا أي رسالة كتبها إنسان: الشرط ثلاثة معرّفات بعينها + أنها محذوفة بنص فارغ.
        try
        {
            var testRows = await db.ChatMessages
                .Where(m => (m.Id == 1 || m.Id == 2 || m.Id == 3) && m.DeletedAtUtc != null && m.AuthorName.Contains("@"))
                .ToListAsync(ct);
            if (testRows.Count > 0)
            {
                var ids = string.Join("، ", testRows.Select(r => r.Id));
                db.ChatMessages.RemoveRange(testRows);
                db.AuditLogs.Add(new CodeBus.Core.Domain.AuditLog
                {
                    OccurredAtUtc = DateTime.UtcNow,
                    UserName = "الوكيل",
                    RoleName = "نظام",
                    Action = "حذف",
                    EntityType = "ChatMessage",
                    EntityId = string.Join(",", testRows.Select(r => r.Id)),
                    Details = $"محو كامل لرسائل اختبار أنشأها الوكيل في الغرفة العامة بتاريخ ٢٨/١٢ (أرقام {ids}) — أمر المالك ٢٩ ديسمبر."
                });
                await db.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // فكرة المالك ٦ (٢٨ ديسمبر): المسافة الفعلية من جهاز التتبّع على الرحلة — عمودان يُضافان أولًا قبل أي قراءة.
        foreach (var (col, type) in new[]
        {
            ("GpsStartKm", db.Database.IsSqlServer() ? "decimal(18,2) NULL" : "TEXT NULL"),
            ("GpsActualKm", db.Database.IsSqlServer() ? "decimal(18,2) NULL" : "TEXT NULL")
        })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] {type};"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" {type};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // أمر المالك ٢:٠٥ ص (١ يناير): مجموعة الرحلة تُشتق من مجموعة المكتب وتُحفظ معها، ثم تُملأ الرحلات
        // القائمة مرة واحدة — فلا يبقى «—» في عمود المجموعة، ومن لا ينتمي لمجموعة يظهر «غير محددة».
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Trips] ADD [Group] nvarchar(20) NULL;"
                : "ALTER TABLE \"Trips\" ADD COLUMN \"Group\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        // أمر المالك ٢:١٨ ص: مجموعة الخط تُشتق من مدينة الانطلاق بقوائم المالك، والرحلة ترث مجموعة خطها.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Routes] ADD [Group] nvarchar(20) NULL;"
                : "ALTER TABLE \"Routes\" ADD COLUMN \"Group\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            var stationNames = await db.Stations.AsNoTracking().Select(s => new { s.Id, s.Name }).ToListAsync(ct);
            var nameOf = stationNames.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First().Name);
            var routes = await db.Routes.ToListAsync(ct);
            var routesChanged = false;
            foreach (var r in routes)
            {
                if (!string.IsNullOrWhiteSpace(r.Group)) continue;
                var derived = TripGroupRules.Derive(nameOf.TryGetValue(r.FromStationId, out var fromName) ? fromName : null);
                if (derived is null) continue;
                r.Group = derived;
                routesChanged = true;
            }
            if (routesChanged) await db.SaveChangesAsync(ct);

            var groupByPair = routes.Where(r => !string.IsNullOrWhiteSpace(r.Group))
                .GroupBy(r => (r.FromStationId, r.ToStationId))
                .ToDictionary(g => g.Key, g => g.First().Group);
            var idByName = stationNames.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First().Id);
            var tripsWithoutGroup = await db.Trips.Where(t => t.Group == null || t.Group == "").ToListAsync(ct);
            var tripsChanged = false;
            foreach (var t in tripsWithoutGroup)
            {
                if (!idByName.TryGetValue(t.OriginCity ?? string.Empty, out var fid)) continue;
                if (!idByName.TryGetValue(t.DestinationCity ?? string.Empty, out var tid)) continue;
                if (!groupByPair.TryGetValue((fid, tid), out var g) || string.IsNullOrWhiteSpace(g)) continue;
                t.Group = g;
                tripsChanged = true;
            }
            if (tripsChanged) await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "UPDATE t SET t.[Group] = o.[Group] FROM [Trips] t JOIN [Offices] o ON o.[Id] = t.[OfficeId] WHERE (t.[Group] IS NULL OR t.[Group] = '') AND o.[Group] IS NOT NULL;"
                : "UPDATE \"Trips\" SET \"Group\" = (SELECT o.\"Group\" FROM \"Offices\" o WHERE o.\"Id\" = \"Trips\".\"OfficeId\") WHERE (\"Group\" IS NULL OR \"Group\" = '');", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أجزاء الخط (أمر المالك ٣٠ ديسمبر): القيد الفريد على التذاكر السارية كان (الرحلة، الكرسي) فيمنع
        // بيع الكرسي لجزئين لا يتقاطعان. يُستبدل بقيد يضم جزأي التذكرة. لا يمسّ أي صف قائم.
        try
        {
            if (db.Database.IsSqlServer())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Tickets_Trip_Seat_Active') " +
                    "DROP INDEX [UX_Tickets_Trip_Seat_Active] ON [Tickets];", ct);
                await db.Database.ExecuteSqlRawAsync(
                    "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Tickets_Trip_Seat_Active_Segment') " +
                    "CREATE UNIQUE INDEX [UX_Tickets_Trip_Seat_Active_Segment] ON [Tickets]([TripId],[SeatNumber],[BoardStationId],[AlightStationId]) WHERE [Status] = 1;", ct);
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"UX_Tickets_Trip_Seat_Active\";", ct);
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE UNIQUE INDEX IF NOT EXISTS \"UX_Tickets_Trip_Seat_Active_Segment\" " +
                    "ON \"Tickets\"(\"TripId\",\"SeatNumber\",\"BoardStationId\",\"AlightStationId\") WHERE \"Status\" = 1;", ct);
            }
        }
        catch (Exception)
        {
            // تبديل القيد لا يوقف الموقع: لو فشل يبقى القيد القديم، ويعمل البرنامج كما قبل اليوم.
        }

        // أجزاء الخط (أمر المالك ٣٠ ديسمبر): القيد الفريد القديم (الرحلة، الكرسي) يمنع بيع الكرسي لجزئين،
        // فيُستبدل بقيد على (الرحلة، الكرسي، من محطة، إلى محطة). لا يمسّ أي صف قائم.
        try
        {
            if (db.Database.IsSqlServer())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SeatAllocations_TripId_SeatNumber') " +
                    "DROP INDEX [IX_SeatAllocations_TripId_SeatNumber] ON [SeatAllocations];", ct);
                await db.Database.ExecuteSqlRawAsync(
                    "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SeatAllocations_TripId_SeatNumber_FromStationId_ToStationId') " +
                    "CREATE UNIQUE INDEX [IX_SeatAllocations_TripId_SeatNumber_FromStationId_ToStationId] " +
                    "ON [SeatAllocations]([TripId],[SeatNumber],[FromStationId],[ToStationId]);", ct);
            }
            else
            {
                await db.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_SeatAllocations_TripId_SeatNumber\";", ct);
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_SeatAllocations_TripId_SeatNumber_FromStationId_ToStationId\" " +
                    "ON \"SeatAllocations\"(\"TripId\",\"SeatNumber\",\"FromStationId\",\"ToStationId\");", ct);
            }
        }
        catch (Exception)
        {
            // كما فوق: فشل تبديل القيد على تخصيص المقاعد لا يوقف الموقع.
        }

        // أجزاء الخط (أمر المالك ٣٠ ديسمبر): جزء الخط على تخصيص المقعد — يُضاف قبل أي فحص إتاحة يقرأه.
        foreach (var (col, type) in new[]
        {
            ("FromStationId", db.Database.IsSqlServer() ? "int NULL" : "INTEGER NULL"),
            ("ToStationId", db.Database.IsSqlServer() ? "int NULL" : "INTEGER NULL")
        })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [SeatAllocations] ADD [{col}] {type};"
                    : $"ALTER TABLE \"SeatAllocations\" ADD COLUMN \"{col}\" {type};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // الشحنات على الرحلات (أمر المالك ٣٠ ديسمبر): ثلاثة أعمدة تُضاف هنا أولًا قبل أي شاشة تقرأها.
        foreach (var (col, type) in new[]
        {
            ("TripId", db.Database.IsSqlServer() ? "int NULL" : "INTEGER NULL"),
            ("PayerKind", db.Database.IsSqlServer() ? "nvarchar(20) NULL" : "TEXT NULL"),
            ("Fare", db.Database.IsSqlServer() ? "decimal(18,2) NULL" : "TEXT NULL")
        })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Shipments] ADD [{col}] {type};"
                    : $"ALTER TABLE \"Shipments\" ADD COLUMN \"{col}\" {type};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // طلب المالك ٢٦ ديسمبر: عمود المفضلة — يُضاف هنا أولًا قبل أي شاشة تقرأه (قاعدة قائمة لا يعدّلها EnsureCreated).
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Users] ADD [FavoritesJson] nvarchar(max) NULL;"
                : "ALTER TABLE \"Users\" ADD COLUMN \"FavoritesJson\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // طلب المالك ٢٦ ديسمبر: درجة حجم خط الواجهة لكل مستخدم.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Users] ADD [FontScale] int NULL;"
                : "ALTER TABLE \"Users\" ADD COLUMN \"FontScale\" INTEGER NOT NULL DEFAULT 1;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // طلب المالك ٢٦ ديسمبر: حالة فتح/طوي أقسام القائمة لكل مستخدم.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Users] ADD [NavClosedJson] nvarchar(max) NULL;"
                : "ALTER TABLE \"Users\" ADD COLUMN \"NavClosedJson\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // طلب المالك ٢٦ ديسمبر: القيامات المتعددة — موعد ثانٍ وثالث ورابع وخامس لكل محطة.
        foreach (var col in new[] { "Time2", "Time3", "Time4", "Time5" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Stations] ADD [{col}] nvarchar(10) NULL;"
                    : $"ALTER TABLE \"Stations\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // طلب المالك ٢٦ ديسمبر: التكلفة الفعلية للرحلة الخارجية — المسافة والاستهلاك وسعر اللتر والإكرامية والكارتات.
        foreach (var col in new[] { "ExtDistanceKm", "ExtConsumptionL100", "ExtDieselPrice", "ExtTip", "ExtCards" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] decimal(18,2) NULL;"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // طلب المالك ٢٧ ديسمبر (الدفعة الثانية): الجهة المتعاقدة والعربون والمبيت ورسوم الطريق ووقت العودة والانتظار.
        foreach (var col in new[] { "ExtDeposit", "ExtDriverLodging", "ExtSupervisorLodging", "ExtParking", "ExtGates", "ExtPermits", "ExtWaitHours", "ExtWaitRate" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] decimal(18,2) NULL;"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        foreach (var col in new[] { "ExtClientName", "ExtClientPhone", "ExtContractNo" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] nvarchar(120) NULL;"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Trips] ADD [ExtStayNights] int NULL;"
                : "ALTER TABLE \"Trips\" ADD COLUMN \"ExtStayNights\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        foreach (var col in new[] { "ExtDepartedActualUtc", "ExtReturnedActualUtc" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] datetime2 NULL;"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // طلب المالك ٢٧ ديسمبر: الرحلة الخارجية بسعر رحلة كاملة — ذهاب وعودة، عمولة وكيل، هامش الربح، سعر البيع.
        foreach (var col in new[] { "ExtAgentCommission", "ExtMarginPercent", "ExtSalePrice" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Trips] ADD [{col}] decimal(18,2) NULL;"
                    : $"ALTER TABLE \"Trips\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        // قاعدة صارمة تعلّمناها من انقطاع ١:١١ ص: SQL Server يرفض إضافة عمود NOT NULL إلى جدول غير فارغ (خطأ 4901)،
        // وصيغة WITH VALUES لم تُقبل على الخادم الحيّ. الطريقة المضمونة: يُضاف العمود nullable، ثم تُملأ القيم،
        // ولا يبقى أي NULL — والكود يعتبر الفراغ «ذهاب فقط» احتياطًا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Trips] ADD [ExtRoundTrip] bit NULL;"
                : "ALTER TABLE \"Trips\" ADD COLUMN \"ExtRoundTrip\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "UPDATE [Trips] SET [ExtRoundTrip] = 0 WHERE [ExtRoundTrip] IS NULL;"
                : "UPDATE \"Trips\" SET \"ExtRoundTrip\" = 0 WHERE \"ExtRoundTrip\" IS NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        // تشخيص انقطاع ١:٢٠ ص: على قاعدة الإنتاج وُجد العمود بنوع نصّي (nvarchar) لا bit، فكانت كل قراءة رحلة
        // ترمي InvalidCastException (String → Boolean) وتُسقط شاشتي الرئيسية والرحلات. هنا يُحوَّل النوع إلى bit
        // مرة واحدة وبأمان: تُطبَّع القيم أولًا، والتحويل لا يمسّ أي بيانات أخرى.
        if (db.Database.IsSqlServer())
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(@"
IF EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON c.user_type_id = t.user_type_id
           WHERE c.object_id = OBJECT_ID('Trips') AND c.name = 'ExtRoundTrip'
             AND t.name IN ('nvarchar','varchar','nchar','char','text','ntext'))
BEGIN
    UPDATE [Trips] SET [ExtRoundTrip] = CASE WHEN LTRIM(RTRIM(CAST([ExtRoundTrip] AS nvarchar(20)))) IN ('1','true','True','TRUE') THEN '1' ELSE '0' END;
    ALTER TABLE [Trips] ALTER COLUMN [ExtRoundTrip] bit NULL;
END", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // طلب المالك ٢٦ ديسمبر: بيانات الدفع الإلكتروني لكل مكتب + رمز الرابط العام (QR).
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [WalletNumber] nvarchar(60) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"WalletNumber\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [InstaPayAddress] nvarchar(120) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"InstaPayAddress\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [PayToken] nvarchar(40) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"PayToken\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        // أمر المالك ٢:٣٢ ص: رابط صورة QR فودافون كاش للتاجر.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [HasPayQr] bit NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"HasPayQr\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [PayLinkUrl] nvarchar(400) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"PayLinkUrl\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [VodafoneQrUrl] nvarchar(400) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"VodafoneQrUrl\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [Offices] ADD [InstaPayLink] nvarchar(300) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"InstaPayLink\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // طلب المالك ٢٦ ديسمبر (البند ١١): عمود إثبات تسليم النقدية.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [TreasuryTransactions] ADD [ProofPath] nvarchar(max) NULL;"
                : "ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"ProofPath\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ═══ قاعدة SQL Server (قرار المالك ٢٥ ديسمبر): EnsureCreated يبني المخطط كاملًا من النموذج،
        // فلا تُشغَّل أي أوامر DDL بصيغة SQLite على SQL Server — تُحصر كلها في مسار SQLite أدناه.
        if (!db.Database.IsSqlite())
        {
            if (db.Database.IsSqlServer())
            {
                await ApplySqlServerConstraintsAsync(db, ct);
                await ApplySqlServerColumnUpgradesAsync(db, ct);
                await ApplySqlServerMissingColumnsAsync(db, ct);
                await ApplySqlServerMissingTablesAsync(db, ct);
                // عطب ٢٨ ديسمبر: أعمدة عشرية مخزَّنة نصًّا على SQL Server تُقرأ فتُسقط الشاشة
                // (InvalidCastException String→Decimal). التصحيح يمشي على كل كيانات النموذج.
                await SqlServerSchemaFix.NormalizeDecimalColumnsAsync(db, ct);
                // نفس الفخ للتواريخ: عمود تاريخ مخزَّن نصًّا يُسقط أي شاشة تقرأه (String→DateTime).
                await SqlServerSchemaFix.NormalizeDateColumnsAsync(db, ct);
            }
            await SeedBaselineAsync(db, ct);
            return;
        }

        // ترقية آمنة: عمود بريد الدخول يُضاف لقاعدة قائمة بلا فقدان بيانات (EnsureCreated لا يعدّل جدولًا موجودًا).
        try
        {
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN \"Email\" TEXT NULL;", ct);
            else if (db.Database.IsSqlServer())
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE [Users] ADD [Email] nvarchar(200) NULL;", ct);
            else
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Users\" ADD COLUMN \"Email\" text NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: عمود مجموعة المكتب (صعيد/قاهرة) لقاعدة قائمة.
        try
        {
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Offices\" ADD COLUMN \"Group\" TEXT NULL;", ct);
            else
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Offices\" ADD COLUMN \"Group\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: جدول نقاط الراكب — يُنشأ عند التشغيل قبل أي شاشة تقرأه.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS LoyaltyPoints (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Phone TEXT NOT NULL DEFAULT '',
  CustomerId INTEGER NULL, TicketId INTEGER NULL, Points INTEGER NOT NULL DEFAULT 0,
  Kind TEXT NOT NULL DEFAULT 'earn', Reason TEXT NULL, AtUtc TEXT NOT NULL, UserId INTEGER NOT NULL DEFAULT 0);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ═══ شدّ القاعدة (أمر main ٢٥ ديسمبر): الفحص أولًا أظهر صفر مخالفات، والآن تُمنع المخالفة من القاعدة نفسها.
        // SQLite لا يضيف CHECK/FK لجدول قائم، فتُفرض بقواعد القاعدة (فهرس فريد مفلتر + Triggers) وهي تُرفض بـABORT.
        // تُبنى مرة واحدة عند تغيّر إصدار المخطط (PRAGMA user_version) لا عند كل تشغيل — أمر main ٢٥ ديسمبر.
        const int schemaVersion = 2;

        var seedCodes = string.Join(",", CodeBus.Core.Services.AccountService.Seed.Select(a => "'" + a.Code + "'"));
        var currentVersion = 0;
        if (db.Database.IsSqlite())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var versionCmd = conn.CreateCommand();
            versionCmd.CommandText = "PRAGMA user_version;";
            currentVersion = Convert.ToInt32(await versionCmd.ExecuteScalarAsync(ct) ?? 0);
        }
        if (db.Database.IsSqlite() && currentVersion < schemaVersion)
        {
            foreach (var sql in new[]
                     {
                         // 1) تذكرة سارية واحدة لكل (رحلة، مقعد) — والملغاة لا تمنع مشاركة المقعد.
                         "CREATE UNIQUE INDEX IF NOT EXISTS UX_Tickets_Trip_Seat_Active_Segment ON \"Tickets\"(\"TripId\",\"SeatNumber\",\"BoardStationId\",\"AlightStationId\") WHERE \"Status\" = 1;",
                         // 2) مبلغ حركة الخزينة موجب دائمًا.
                         @"DROP TRIGGER IF EXISTS TR_Treasury_Amount_Positive_Ins;",
                         @"CREATE TRIGGER TR_Treasury_Amount_Positive_Ins BEFORE INSERT ON ""TreasuryTransactions""
                           WHEN CAST(NEW.""Amount"" AS REAL) <= 0 BEGIN SELECT RAISE(ABORT, 'treasury_amount_must_be_positive'); END;",
                         @"DROP TRIGGER IF EXISTS TR_Treasury_Amount_Positive_Upd;",
                         @"CREATE TRIGGER TR_Treasury_Amount_Positive_Upd BEFORE UPDATE ON ""TreasuryTransactions""
                           WHEN CAST(NEW.""Amount"" AS REAL) <= 0 BEGIN SELECT RAISE(ABORT, 'treasury_amount_must_be_positive'); END;",
                         // 3) حركة الخزينة لها مكتب موجود.
                         @"DROP TRIGGER IF EXISTS TR_Treasury_Office_FK_Ins;",
                         @"CREATE TRIGGER TR_Treasury_Office_FK_Ins BEFORE INSERT ON ""TreasuryTransactions""
                           WHEN NEW.""OfficeId"" IS NOT NULL AND NEW.""OfficeId"" > 0
                         AND NOT EXISTS (SELECT 1 FROM ""Offices"" o WHERE o.""Id"" = NEW.""OfficeId"")
                           BEGIN SELECT RAISE(ABORT, 'treasury_office_not_found'); END;",
                         // 4) سطر القيد: طرف واحد فقط غير صفري، والحساب موجود، والقيد الأب موجود.
                         @"DROP TRIGGER IF EXISTS TR_JournalLine_Sides_Ins;",
                         @"CREATE TRIGGER TR_JournalLine_Sides_Ins BEFORE INSERT ON ""JournalLines""
                           WHEN (CAST(NEW.""Debit"" AS REAL) > 0 AND CAST(NEW.""Credit"" AS REAL) > 0)
                             OR (CAST(NEW.""Debit"" AS REAL) < 0 OR CAST(NEW.""Credit"" AS REAL) < 0)
                             OR (CAST(NEW.""Debit"" AS REAL) = 0 AND CAST(NEW.""Credit"" AS REAL) = 0)
                           BEGIN SELECT RAISE(ABORT, 'journal_line_one_positive_side_required'); END;",
                         // 5) الحساب: من دليل الحسابات (الدليل الجاهز أو جدول Accounts) أو حساب فرعي لمكتب أصله موجود.
                         @"DROP TRIGGER IF EXISTS TR_JournalLine_Account_FK_Ins;",
                         $@"CREATE TRIGGER TR_JournalLine_Account_FK_Ins BEFORE INSERT ON ""JournalLines""
                           WHEN (NEW.""AccountCode"" IS NULL OR TRIM(NEW.""AccountCode"") = '')
                             OR (CASE WHEN instr(NEW.""AccountCode"", '-') > 0
                                      THEN substr(NEW.""AccountCode"", 1, instr(NEW.""AccountCode"", '-') - 1)
                                      ELSE NEW.""AccountCode"" END) NOT IN ({seedCodes})
                                AND NOT EXISTS (SELECT 1 FROM ""Accounts"" a WHERE a.""Code"" = NEW.""AccountCode""
                                                OR a.""Code"" = CASE WHEN instr(NEW.""AccountCode"", '-') > 0
                                                                    THEN substr(NEW.""AccountCode"", 1, instr(NEW.""AccountCode"", '-') - 1)
                                                                    ELSE NEW.""AccountCode"" END)
                           BEGIN SELECT RAISE(ABORT, 'journal_line_account_not_found'); END;",
                         // 6) سطر القيد له قيد أب.
                         @"DROP TRIGGER IF EXISTS TR_JournalLine_Parent_FK_Ins;",
                         @"CREATE TRIGGER TR_JournalLine_Parent_FK_Ins BEFORE INSERT ON ""JournalLines""
                           WHEN NOT EXISTS (SELECT 1 FROM ""JournalEntries"" e WHERE e.""Id"" = NEW.""JournalEntryId"")
                           BEGIN SELECT RAISE(ABORT, 'journal_line_parent_not_found'); END;",
                         $"PRAGMA user_version = {schemaVersion};"
                     })
            {
                try { await db.Database.ExecuteSqlRawAsync(sql, ct); }
                catch (Exception ex) { Console.WriteLine($"[schema-guard] تعذّر تطبيق قاعدة: {ex.Message}"); }
            }
            Console.WriteLine($"[schema-guard] بُنيت قيود القاعدة — إصدار المخطط {schemaVersion}.");
        }

        // أمر main ٢٥ ديسمبر: جدول طلبات الإجازة — يُنشأ عند التشغيل قبل أي شاشة تقرأه.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS LeaveRequests (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  Number TEXT NOT NULL DEFAULT '', EmployeeId INTEGER NOT NULL, EmployeeName TEXT NOT NULL DEFAULT '',
  Kind TEXT NOT NULL DEFAULT 'annual', FromUtc TEXT NOT NULL, ToUtc TEXT NOT NULL, Days INTEGER NOT NULL DEFAULT 1,
  Reason TEXT NULL, Status INTEGER NOT NULL DEFAULT 1,
  ManagerAtUtc TEXT NULL, ManagerByUserId INTEGER NULL, OwnerAtUtc TEXT NULL, OwnerByUserId INTEGER NULL,
  DecisionNote TEXT NULL, OfficeId INTEGER NOT NULL DEFAULT 0, CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  CreatedAtUtc TEXT NOT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر main ٢٥ ديسمبر: جدول الخصومات والجزاءات — يُنشأ عند التشغيل قبل أي شاشة تقرأه
        // (غيابه هنا جعل /Payroll/Deductions يردّ 500، وهو ما يلتقطه حارس المخطط).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS EmployeeDeductions (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
  EmployeeId INTEGER NOT NULL,
  Amount TEXT NOT NULL DEFAULT '0',
  Reason TEXT NOT NULL DEFAULT '',
  Period TEXT NULL,
  AtUtc TEXT NOT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0,
  AppliedInItemId INTEGER NULL,
  Kind TEXT NOT NULL DEFAULT 'deduction');", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: سلف الموظفين بالأقساط والرصيد المتبقي — تُضاف لقاعدة قائمة عند التشغيل
        // (غيابها هنا سبب خطأ 500 في شاشة السلف، كما حدث مع TrackToken).
        foreach (var col in new[] { ("Installments", "INTEGER NOT NULL DEFAULT 1"),
                                    ("MonthlyAmount", "TEXT NOT NULL DEFAULT '0'"),
                                    ("Remaining", "TEXT NOT NULL DEFAULT '0'"),
                                    ("StartPeriod", "TEXT NULL") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"EmployeeAdvances\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"EmployeeAdvances\" SET \"Remaining\" = \"Amount\" WHERE \"Remaining\" = '0' AND \"DeductedInItemId\" IS NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: ضمان قطع الغيار — مدة الضمان على الصنف وتاريخ انتهائه على سطر الصرف.
        try
        {
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Parts\" ADD COLUMN \"WarrantyMonths\" INTEGER NOT NULL DEFAULT 0;", ct);
            else
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Parts\" ADD COLUMN \"WarrantyMonths\" integer NOT NULL DEFAULT 0;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            if (db.Database.IsSqlite())
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"MaintenanceTicketParts\" ADD COLUMN \"WarrantyUntilUtc\" TEXT NULL;", ct);
            else
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"MaintenanceTicketParts\" ADD COLUMN \"WarrantyUntilUtc\" text NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: إحداثيات المكتب وخريطته (صفحة تقييم الراكب).
        foreach (var col in new[] { "Latitude", "Longitude" })
        {
            try { await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Offices\" ADD COLUMN \"{col}\" TEXT NULL;", ct); }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Offices\" ADD COLUMN \"MapUrl\" TEXT NULL;", ct); }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: بنود صفحة التقييم الخمسة (موظف الحجز · السائق · الشكوى · هوية من قيّم).
        foreach (var col in new (string Name, string Def)[]
        {
            ("EmployeeRating", "INTEGER NOT NULL DEFAULT 0"),
            ("EmployeeNote", "TEXT NULL"),
            ("EmployeeRatedAtUtc", "TEXT NULL"),
            ("DriverNote", "TEXT NULL"),
            ("DriverRatedAtUtc", "TEXT NULL"),
            ("ReviewerName", "TEXT NULL"),
            ("ReviewerPhone", "TEXT NULL"),
            ("ComplaintText", "TEXT NULL"),
            ("ComplaintPhoto", "TEXT NULL"),
            ("ComplaintAtUtc", "TEXT NULL")
        })
        {
            try { await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"TripReviews\" ADD COLUMN \"{col.Name}\" {col.Def};", ct); }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // أمر المالك ٢٥ ديسمبر: وقت الانطلاق الفعلي للرحلة (مؤشر التزام السائق).
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Trips\" ADD COLUMN \"DepartedAtUtc\" TEXT NULL;", ct); }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٩ ديسمبر: استبعاد تعبئة بتروآب («ليست تبع كود باص») — عمود يُضاف هنا أولًا.
        foreach (var (col, type) in new[]
        {
            ("ExcludedAtUtc", db.Database.IsSqlServer() ? "datetime2 NULL" : "TEXT NULL"),
            ("ExcludedByUserId", "int NULL"),
            ("ExcludedReason", db.Database.IsSqlServer() ? "nvarchar(200) NULL" : "TEXT NULL")
        })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [PetroAppFills] ADD [{col}] {type};"
                    : $"ALTER TABLE \"PetroAppFills\" ADD COLUMN \"{col}\" {type};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // أمر main ٢٨ ديسمبر: قراءة عدّاد التعبئة من ملف بتروآب — أساس حساب لتر/١٠٠كم الحقيقي.
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"PetroAppFills\" ADD COLUMN \"OdometerKm\" INTEGER NULL;", ct); }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر main ٢٨ ديسمبر: وقت الوصول الفعلي للرحلة (يُسجّله المشرف أو المدير، ويُمنع قبل الإقلاع).
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Trips\" ADD COLUMN \"ArrivedAtUtc\" TEXT NULL;", ct); }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // قرار المالك ٢٥ ديسمبر: حساب ضريبة القيمة المضافة المستحقة في دليل الحسابات — يُضاف مرة واحدة فقط.
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss");
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Accounts\" (\"Code\",\"Name\",\"Type\",\"Nature\",\"IsActive\",\"CreatedAtUtc\") " +
                "SELECT '2030','ضريبة القيمة المضافة المستحقة','liab','cr',1,'" + stamp + "' " +
                "WHERE NOT EXISTS (SELECT 1 FROM \"Accounts\" WHERE \"Code\" = '2030') " +
                "AND NOT EXISTS (SELECT 1 FROM \"Accounts\" WHERE \"Name\" LIKE '%ضريبة القيمة المضافة%');", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٥ ديسمبر: قائمة انتظار المقاعد (EnsureCreated لا يضيف جدولًا لقاعدة قائمة).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""SeatWaitlists"" (
    ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SeatWaitlists"" PRIMARY KEY AUTOINCREMENT,
    ""TripId"" INTEGER NOT NULL,
    ""OfficeId"" INTEGER NOT NULL,
    ""PassengerName"" TEXT NOT NULL,
    ""PassengerPhone"" TEXT NOT NULL,
    ""Seats"" INTEGER NOT NULL DEFAULT 1,
    ""Status"" TEXT NOT NULL DEFAULT 'waiting',
    ""Note"" TEXT NULL,
    ""OfferedSeat"" INTEGER NULL,
    ""OfferedAtUtc"" TEXT NULL,
    ""TicketId"" INTEGER NULL,
    ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0,
    ""CreatedAtUtc"" TEXT NOT NULL,
    ""ClosedAtUtc"" TEXT NULL,
    ""CloseReason"" TEXT NULL
);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // جدول فواتير المشتريات: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا
        // (بدونه كانت شاشتا «الموردون» و«فواتير المشتريات» تُرجعان خطأ 500).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""PurchaseInvoices"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PurchaseInvoices"" PRIMARY KEY AUTOINCREMENT,
  ""SupplierId"" INTEGER NOT NULL,
  ""Number"" TEXT NOT NULL DEFAULT '',
  ""Date"" TEXT NOT NULL DEFAULT '',
  ""Kind"" TEXT NULL,
  ""AccountCode"" TEXT NOT NULL DEFAULT '',
  ""Total"" TEXT NOT NULL DEFAULT '0',
  ""Note"" TEXT NULL,
  ""Posted"" INTEGER NOT NULL DEFAULT 0,
  ""Cancelled"" INTEGER NOT NULL DEFAULT 0,
  ""CancelledAtUtc"" TEXT NULL,
  ""CancelledByUserId"" INTEGER NULL,
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""CreatedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0);", ct);
            await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_PurchaseInvoices_SupplierId"" ON ""PurchaseInvoices"" (""SupplierId"");", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: ربط التذكرة بموافقة الخصم التي أُصدرت بموجبها.
        foreach (var col in new[] { ("DiscountApprovalId", "INTEGER NULL"), ("DiscountApprovedBy", "TEXT NULL") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // «المتصلون الآن»: جدول الحضور (SQLite).
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS \"UserPresences\" (\"UserId\" INTEGER NOT NULL CONSTRAINT \"PK_UserPresences\" PRIMARY KEY, \"LoginAtUtc\" TEXT NOT NULL, \"LastSeenUtc\" TEXT NOT NULL, \"Device\" TEXT NULL, \"Ip\" TEXT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة (بند ٨ — وللمدير): مكتب الحدث في الإشعارات.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"OwnerNotifications\" ADD COLUMN \"OfficeId\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أمر المالك ٢٨ ديسمبر: مرجع الحدث في التنبيه (يُفتح بضغطة) — عمودان قابلان للفراغ.
        foreach (var col in new[] { ("RefType", "TEXT NULL"), ("RefId", "INTEGER NULL") })
        {
            try { await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"OwnerNotifications\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct); }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة: نطاق المكاتب وتجاوزات الصلاحيات على المستخدم (فارغة = سلوك الدور كما هو).
        foreach (var col in new[] { ("OfficeScope", "TEXT NULL"), ("PermOverrides", "TEXT NULL"), ("MustChangePassword", "INTEGER NOT NULL DEFAULT 0") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Users\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (الحماية ١): قفل الحساب بعد خمس محاولات دخول فاشلة.
        foreach (var (col, sqliteDef, sqlDef) in new[]
                 {
                     ("FailedLoginCount", "INTEGER NOT NULL DEFAULT 0", "int NOT NULL DEFAULT 0"),
                     ("LockedUntilUtc", "TEXT NULL", "datetime2 NULL")
                 })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [Users] ADD [{col}] {sqlDef};"
                    : $"ALTER TABLE \"Users\" ADD COLUMN \"{col}\" {sqliteDef};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٦٨): ربط سجل السائق/المشرف بحساب المستخدم لعرض «رحلاتي».
        foreach (var table in new[] { "Drivers", "Supervisors" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{table}\" ADD COLUMN \"UserId\" INTEGER NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٦٦): كود الكوبون وقيمته على التذكرة.
        foreach (var col in new[] { ("CouponCode", "TEXT NULL"), ("CouponDiscount", "REAL NOT NULL DEFAULT 0") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٦٥): رحلة خاصة مستقلة عن الخارجية + الجهة المستأجرة. القيمة الافتراضية 0 = رحلة عادية.
        foreach (var col in new[] { ("IsCharter", "INTEGER NOT NULL DEFAULT 0"), ("CharterEntity", "TEXT NULL"), ("FamilySeatsEnabled", "INTEGER NOT NULL DEFAULT 0"), ("FamilySeats", "TEXT NULL")})
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Trips\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٦٤): حالة الشحنة وأمانة البضاعة على بوليصة الشحن.
        foreach (var col in new[] { ("Status", "TEXT NULL"), ("LoadedAtUtc", "TEXT NULL"), ("LoadedBy", "TEXT NULL"),
                                    ("DeliveredAtUtc", "TEXT NULL"), ("DeliveredBy", "TEXT NULL"),
                                    ("StatusUndoneAtUtc", "TEXT NULL"), ("StatusUndoneReason", "TEXT NULL"), ("TrustAmount", "REAL NULL"),
                                    // أمر المالك ٢٥ ديسمبر: رمز التتبع العام. غيابه هنا سبب خطأ 500 في /Shipments على قاعدة قائمة.
                                    ("TrackToken", "TEXT NULL"),
                                    // طلب المالك ٢٦ ديسمبر: رحلة التحميل، ومن استلم فعلًا عند التسليم.
                                    ("LoadTripId", "INTEGER NULL"), ("ReceivedByName", "TEXT NULL"), ("ReceivedByPhone", "TEXT NULL"),
                                    // طلب المالك ٢٧ ديسمبر: إبطال البوليصة بدل حذفها — تبقى أثرًا وتخرج من القوائم والعدّاد.
                                    ("VoidedAtUtc", "TEXT NULL"), ("VoidedByUserId", "INTEGER NULL"), ("VoidReason", "TEXT NULL"),
                                    // أمر المالك ٣٠ ديسمبر: وصول الشحنة ومشكلاتها بسبب مكتوب.
                                    ("ArrivedAtUtc", "TEXT NULL"), ("ArrivedBy", "TEXT NULL"),
                                    ("ProblemAtUtc", "TEXT NULL"), ("ProblemBy", "TEXT NULL"),
                                    ("ProblemNote", "TEXT NULL"), ("ProblemPrevStatus", "TEXT NULL") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Shipments\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٦٣): أعمدة صعود الراكب بالمسح على التذكرة.
        foreach (var col in new[] { ("BoardedAtUtc", "TEXT NULL"), ("BoardedBy", "TEXT NULL"), ("BoardUndoneAtUtc", "TEXT NULL"), ("BoardUndoneReason", "TEXT NULL") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة: عمودا الخصم والملاحظة على التذكرة (القديمة: s_disc / s_nt).
        foreach (var col in new[] { ("Discount", "REAL NOT NULL DEFAULT 0"), ("Note", "TEXT NULL") })
        {
            try
            {
                if (db.Database.IsSqlite())
                    await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
                else
                    await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col.Item1}\" {(col.Item1 == "Discount" ? "decimal(18,2) NOT NULL DEFAULT 0" : "text NULL")};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٤٥): تتبع الصنف — نوع التتبع وتاريخ الصلاحية ورقم الدفعة.
        foreach (var col in new[] { ("TrackingType", "TEXT NOT NULL DEFAULT 'none'"), ("ExpiryDate", "TEXT NULL"), ("BatchNumber", "TEXT NULL"), ("Barcode", "TEXT NULL") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Parts\" ADD COLUMN \"{col.Item1}\" {col.Item2};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة (البند ٤٥): جدول الأرقام التسلسلية — يُنشأ إن لم يكن موجودًا، ولا يمسّ أي بيانات.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS \"PartSerials\" (\"Id\" INTEGER PRIMARY KEY AUTOINCREMENT, \"PartId\" INTEGER NOT NULL, \"Serial\" TEXT NOT NULL, \"Status\" TEXT NOT NULL DEFAULT 'available', \"Note\" TEXT NULL, \"AddedAtUtc\" TEXT NOT NULL DEFAULT '0001-01-01T00:00:00');", ct);
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS \"IX_PartSerials_PartId\" ON \"PartSerials\" (\"PartId\");", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: عمود مركز التكلفة على قيود اليومية (حافلة/خط).
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"JournalEntries\" ADD COLUMN \"CostCenter\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: عمود «المدفوع» على التذكرة لقاعدة قائمة، ويُملأ بسعر التذكرة للتذاكر القديمة.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Tickets\" ADD COLUMN \"PaidAmount\" TEXT NULL;", ct);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Tickets\" SET \"PaidAmount\" = \"Price\" WHERE \"PaidAmount\" IS NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // توحيد أسماء الحسابات على القائمة النهائية التي أمر بها المالك (٢٤ ديسمبر):
        // 5040 إيجار · 5050 مصروفات مرتبات · 1020 بنك (و1012 خزينة مكتب طهطا لا البنك).
        // تصحيح أسماء فقط، بلا مساس بأي مبلغ أو قيد؛ ويُعاد بأمان في كل تشغيل.
        foreach (var row in new[]
                 {
                     ("1010", "نقدية"),
                     ("1012", "خزينة مكتب طهطا"),
                     ("1020", "بنك"),
                     ("1030", "محفظة إلكترونية"),
                     ("1100", "ذمم مدينة (عملاء)"),
                     ("1130", "مخزون قطع الغيار"),
                     ("1200", "الحافلات"),
                     ("1290", "مجمع إهلاك الحافلات"),
                     ("2010", "موردون (دائنون)"),
                     ("2020", "تأمينات اجتماعية مستحقة"),
                     ("3010", "رأس المال"),
                     ("3020", "أرباح مرحّلة"),
                     ("4010", "إيراد تذاكر"),
                     ("4020", "إيراد شحن"),
                     ("5010", "وقود"),
                     ("5020", "صيانة مركبات"),
                     ("5030", "قطع غيار"),
                     ("5040", "إيجار"),
                     ("5050", "مصروفات مرتبات"),
                     ("5060", "مصروفات إدارية"),
                     ("5070", "مردودات")
                 })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE \"Accounts\" SET \"Name\" = {0} WHERE \"Code\" = {1};", row.Item2, row.Item1);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة: ربط حساب المستخدم بالموظف (شاشة الموظفين).
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Employees\" ADD COLUMN \"UserId\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: أربع خانات للدفع حسب طريقة الدفع (نقدي/محفظة/إنستاباي/اشتراك).
        foreach (var col in new[] { "PaidCash", "PaidWallet", "PaidInsta", "PaidSub" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col}\" decimal(18,2) NOT NULL DEFAULT 0;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        try
        {
            // ترحيل القائم مرة واحدة: كل تذكرة قديمة تُنسب طريقة دفعها المعروفة إلى خانتها.
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"Tickets\" SET \"PaidCash\" = \"PaidAmount\" WHERE \"PaidCash\" = 0 AND \"PaidWallet\" = 0 AND \"PaidInsta\" = 0 AND \"PaidSub\" = 0 AND (\"PayMethod\" IS NULL OR lower(\"PayMethod\") IN ('cash','sub',''));", ct);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"Tickets\" SET \"PaidWallet\" = \"PaidAmount\" WHERE \"PaidWallet\" = 0 AND \"PaidCash\" = 0 AND \"PaidInsta\" = 0 AND \"PaidSub\" = 0 AND lower(\"PayMethod\") = 'wallet';", ct);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"Tickets\" SET \"PaidInsta\" = \"PaidAmount\" WHERE \"PaidInsta\" = 0 AND \"PaidCash\" = 0 AND \"PaidWallet\" = 0 AND \"PaidSub\" = 0 AND lower(\"PayMethod\") = 'insta';", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: حقول «الموعد السابق» و«من غيّره ومتى» على التذكرة (تغيير الميعاد).
        foreach (var col in new[] { "PreviousDepartureAtUtc", "ScheduleChangedAtUtc", "ScheduleChangedBy", "BoardingTime" })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Tickets\" ADD COLUMN \"{col}\" TEXT NULL;", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة: رابط موقع المحطة (طلب المالك 23 ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Stations\" ADD COLUMN \"MapUrl\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: الشنط ورقم المحوّل ولون مقعد البنت (طلب المالك 23 ديسمبر).
        foreach (var sql in new[]
                 {
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"BagAmount\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"WalletLast4\" TEXT NULL;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"IsFemale\" INTEGER NOT NULL DEFAULT 0;"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* العمود موجود */ }
        }

        // أرصدة بتروآب (أمر المالك ٣٠ ديسمبر): قراءة في كل دورة جالب، إضافة فقط بلا محو.
        if (db.Database.IsSqlServer())
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "IF OBJECT_ID(N'PetroAppBalances', N'U') IS NULL " +
                    "CREATE TABLE PetroAppBalances (Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PetroAppBalances PRIMARY KEY, " +
                    "AtUtc datetime2 NOT NULL, MainBalance decimal(18,3) NULL, TotalBalance decimal(18,3) NULL, TotalSource nvarchar(120) NULL, " +
                    "SubscriptionName nvarchar(120) NULL, SubscriptionExpiry datetime2 NULL, RawJson nvarchar(max) NULL, " +
                    "Ok bit NOT NULL DEFAULT 0, ErrorCode nvarchar(120) NULL);", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        else
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TABLE IF NOT EXISTS PetroAppBalances (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, AtUtc TEXT NOT NULL, " +
                    "MainBalance TEXT NULL, TotalBalance TEXT NULL, TotalSource TEXT NULL, SubscriptionName TEXT NULL, SubscriptionExpiry TEXT NULL, " +
                    "RawJson TEXT NULL, Ok INTEGER NOT NULL DEFAULT 0, ErrorCode TEXT NULL);", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // شاشة الكاميرات (أمر المالك ٣٠ ديسمبر): جدول مستقل، أسماؤه في القاعدة.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS Cameras (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL DEFAULT '', " +
                "Url TEXT NULL, Sort INTEGER NOT NULL DEFAULT 0, IsActive INTEGER NOT NULL DEFAULT 1, CreatedAtUtc TEXT NOT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // شاشة الكاميرات (أمر المالك ٣١ ديسمبر): صورة الرمز وعدد الكاميرات — إضافة عمودين لا جدول جديد.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Cameras\" ADD COLUMN \"QrImage\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Cameras\" ADD COLUMN \"CameraCount\" INTEGER NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // الحجز الإلكتروني الذاتي (قرار المالك ٣١ ديسمبر): جدول مستقل.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS OnlineBookings (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL DEFAULT '', " +
                "TripId INTEGER NOT NULL DEFAULT 0, SeatNumber INTEGER NOT NULL DEFAULT 0, PassengerName TEXT NOT NULL DEFAULT '', " +
                "Phone TEXT NOT NULL DEFAULT '', Amount TEXT NOT NULL DEFAULT '0', PaymentRef TEXT NULL, Status TEXT NOT NULL DEFAULT 'awaiting_payment', " +
                "HoldId INTEGER NULL, CreatedAtUtc TEXT NOT NULL, PaidAtUtc TEXT NULL, ConfirmedAtUtc TEXT NULL, ConfirmedByUserId INTEGER NULL, " +
                "ConfirmedBy TEXT NULL, RejectReason TEXT NULL, TicketId INTEGER NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // علامة الطباعة (قرار المالك ٣١ ديسمبر): عمودان على التذاكر.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Tickets\" ADD COLUMN \"PrintedAtUtc\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Tickets\" ADD COLUMN \"PrintCount\" INTEGER NOT NULL DEFAULT 0;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // رقم عملية فريد (قرار المالك ٣١ ديسمبر): جدول مفاتيح يمنع الكتابة المكرَّرة.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE IF NOT EXISTS IdempotencyKeys (Key TEXT NOT NULL PRIMARY KEY, Scope TEXT NOT NULL, CreatedAtUtc TEXT NOT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // وكيل المكتب (أمر المالك ٣١ ديسمبر): آخر صورة ووقتها — إضافة عمودين.
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Cameras\" ADD COLUMN \"LiveImage\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Cameras\" ADD COLUMN \"LiveAtUtc\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }
        try
        {
            await db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE \"Cameras\" ADD COLUMN \"StreamUrl\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // كاميرات المكتب (أمر المالك ٣٠ ديسمبر): عنوان يُحرَّر من شاشة المكتب، ويُترك فارغًا الآن.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "IF COL_LENGTH('Offices','CamerasUrl') IS NULL ALTER TABLE [Offices] ADD [CamerasUrl] nvarchar(500) NULL;"
                : "ALTER TABLE \"Offices\" ADD COLUMN \"CamerasUrl\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // البند ١٠ (أمر المالك ٣٠ ديسمبر): جدول إشعار الركاب بتأخر الرحلة.
        // يُنشأ هنا أولًا كما تقضي القاعدة، ويعمل على سكول سيرفر وسكوليت معًا.
        if (db.Database.IsSqlServer())
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "IF OBJECT_ID(N'PassengerDelayNotices', N'U') IS NULL " +
                    "CREATE TABLE PassengerDelayNotices (Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PassengerDelayNotices PRIMARY KEY, " +
                    "TripId int NOT NULL DEFAULT 0, TripCode nvarchar(50) NULL, LineName nvarchar(200) NULL, TicketId int NOT NULL DEFAULT 0, " +
                    "SeatNumber int NOT NULL DEFAULT 0, PassengerName nvarchar(200) NULL, Phone nvarchar(50) NULL, DelayMinutes int NOT NULL DEFAULT 0, " +
                    "Message nvarchar(1000) NULL, AtUtc datetime2 NOT NULL, NotifiedAtUtc datetime2 NULL, NotifiedByName nvarchar(100) NULL, " +
                    "ByUserId int NOT NULL DEFAULT 0, ByName nvarchar(100) NULL);", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        else
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TABLE IF NOT EXISTS PassengerDelayNotices (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, TripId INTEGER NOT NULL DEFAULT 0, " +
                    "TripCode TEXT NULL, LineName TEXT NULL, TicketId INTEGER NOT NULL DEFAULT 0, SeatNumber INTEGER NOT NULL DEFAULT 0, " +
                    "PassengerName TEXT NULL, Phone TEXT NULL, DelayMinutes INTEGER NOT NULL DEFAULT 0, Message TEXT NULL, AtUtc TEXT NOT NULL, " +
                    "NotifiedAtUtc TEXT NULL, NotifiedByName TEXT NULL, ByUserId INTEGER NOT NULL DEFAULT 0, ByName TEXT NULL);", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // ترقية آمنة: عمود «تذكرة مجانية» لقاعدة قائمة.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Tickets\" ADD COLUMN \"IsFree\" INTEGER NOT NULL DEFAULT 0;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }


        // ترقية آمنة: سجل البنوك وطرق الدفع وفئات العملاء وقوائم الأسعار (شاشات عصب — طلب المالك ٢٤ ديسمبر).
        foreach (var sql in new[]
                 {
                     @"ALTER TABLE ""Parts"" ADD COLUMN ""Unit"" TEXT NULL;",
                     @"ALTER TABLE ""Parts"" ADD COLUMN ""Category"" TEXT NULL;",
                     @"ALTER TABLE ""Parts"" ADD COLUMN ""Brand"" TEXT NULL;",
                     @"CREATE TABLE IF NOT EXISTS ""TaxTypes"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TaxTypes"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL DEFAULT '', ""RatePercent"" TEXT NOT NULL DEFAULT '0', ""AccountCode"" TEXT NOT NULL DEFAULT '', ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""LettersOfGuarantee"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_LettersOfGuarantee"" PRIMARY KEY AUTOINCREMENT, ""Bank"" TEXT NOT NULL DEFAULT '', ""Number"" TEXT NOT NULL DEFAULT '', ""Beneficiary"" TEXT NOT NULL DEFAULT '', ""Amount"" TEXT NOT NULL DEFAULT '0', ""IssuedAt"" TEXT NOT NULL, ""ExpiresAt"" TEXT NOT NULL, ""AccountCode"" TEXT NULL, ""Notes"" TEXT NULL, ""ReleasedAt"" TEXT NULL, ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0);",
                     @"CREATE TABLE IF NOT EXISTS ""Budgets"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Budgets"" PRIMARY KEY AUTOINCREMENT, ""Month"" TEXT NOT NULL, ""AccountCode"" TEXT NOT NULL, ""PlannedAmount"" TEXT NOT NULL DEFAULT '0', ""Note"" TEXT NULL, ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0);",
                     @"CREATE TABLE IF NOT EXISTS ""Companies"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Companies"" PRIMARY KEY AUTOINCREMENT, ""Code"" TEXT NOT NULL DEFAULT 'MAIN', ""Name"" TEXT NOT NULL DEFAULT 'الشركة', ""IsBase"" INTEGER NOT NULL DEFAULT 0, ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"ALTER TABLE ""JournalEntries"" ADD COLUMN ""CompanyId"" INTEGER NOT NULL DEFAULT 0;",
                     @"CREATE TABLE IF NOT EXISTS ""Currencies"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Currencies"" PRIMARY KEY AUTOINCREMENT, ""Code"" TEXT NOT NULL DEFAULT 'EGP', ""Name"" TEXT NOT NULL DEFAULT 'جنيه مصري', ""IsBase"" INTEGER NOT NULL DEFAULT 0, ""RateToBase"" TEXT NOT NULL DEFAULT '1', ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""FixedAssets"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FixedAssets"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL, ""Category"" TEXT NOT NULL DEFAULT 'bus', ""Cost"" TEXT NOT NULL DEFAULT '0', ""RegisteredAtUtc"" TEXT NOT NULL, ""OfficeId"" INTEGER NOT NULL DEFAULT 0, ""LastDepreciatedMonth"" TEXT NULL, ""AccumulatedDepreciation"" TEXT NOT NULL DEFAULT '0', ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0);",
                     @"CREATE TABLE IF NOT EXISTS ""BankAccounts"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_BankAccounts"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL, ""AccountNumber"" TEXT NULL, ""AccountCode"" TEXT NULL, ""Notes"" TEXT NULL, ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""PaymentMethods"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PaymentMethods"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL, ""BaseKind"" TEXT NOT NULL DEFAULT 'cash', ""Sort"" INTEGER NOT NULL DEFAULT 0, ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""CustomerCategories"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_CustomerCategories"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL, ""DiscountPercent"" TEXT NOT NULL DEFAULT '0', ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""PriceLists"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PriceLists"" PRIMARY KEY AUTOINCREMENT, ""Name"" TEXT NOT NULL, ""CustomerCategoryId"" INTEGER NULL, ""CustomerId"" INTEGER NULL, ""DiscountPercent"" TEXT NOT NULL DEFAULT '0', ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL);",
                     "ALTER TABLE \"Customers\" ADD COLUMN \"CategoryId\" INTEGER NULL;",
                     @"CREATE TABLE IF NOT EXISTS ""PreTripChecks"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PreTripChecks"" PRIMARY KEY AUTOINCREMENT, ""TripId"" INTEGER NOT NULL DEFAULT 0, ""BusId"" INTEGER NOT NULL DEFAULT 0, ""OfficeId"" INTEGER NOT NULL DEFAULT 0, ""CheckedByName"" TEXT NULL, ""CheckedByUserId"" INTEGER NOT NULL DEFAULT 0, ""StartedAtUtc"" TEXT NOT NULL, ""CompletedAtUtc"" TEXT NULL, ""Status"" TEXT NOT NULL DEFAULT 'draft', ""NotesCount"" INTEGER NOT NULL DEFAULT 0, ""FaultsCount"" INTEGER NOT NULL DEFAULT 0, ""Summary"" TEXT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""PreTripCheckItems"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PreTripCheckItems"" PRIMARY KEY AUTOINCREMENT, ""CheckId"" INTEGER NOT NULL DEFAULT 0, ""Key"" TEXT NOT NULL DEFAULT '', ""Label"" TEXT NOT NULL DEFAULT '', ""Status"" TEXT NOT NULL DEFAULT 'pending', ""Note"" TEXT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""OfficeMessages"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_OfficeMessages"" PRIMARY KEY AUTOINCREMENT, ""FromOfficeId"" INTEGER NOT NULL DEFAULT 0, ""FromOfficeName"" TEXT NULL, ""FromUserId"" INTEGER NOT NULL DEFAULT 0, ""FromUserName"" TEXT NOT NULL DEFAULT '', ""ToOfficeId"" INTEGER NULL, ""ToOfficeName"" TEXT NULL, ""ToGroup"" TEXT NULL, ""Kind"" TEXT NOT NULL DEFAULT 'message', ""TripId"" INTEGER NULL, ""BusId"" INTEGER NULL, ""Body"" TEXT NOT NULL DEFAULT '', ""SentAtUtc"" TEXT NOT NULL, ""Status"" TEXT NOT NULL DEFAULT 'sent', ""CanceledAtUtc"" TEXT NULL, ""CanceledByName"" TEXT NULL, ""CancelReason"" TEXT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""ChatMessages"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ChatMessages"" PRIMARY KEY AUTOINCREMENT, ""RoomKey"" TEXT NOT NULL DEFAULT 'general', ""AuthorUserId"" INTEGER NOT NULL DEFAULT 0, ""AuthorName"" TEXT NOT NULL DEFAULT '', ""OfficeId"" INTEGER NULL, ""OfficeName"" TEXT NULL, ""Body"" TEXT NOT NULL DEFAULT '', ""AtUtc"" TEXT NOT NULL, ""DeletedAtUtc"" TEXT NULL, ""DeletedByUserId"" INTEGER NULL, ""DeletedByName"" TEXT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""ChatReadStates"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ChatReadStates"" PRIMARY KEY AUTOINCREMENT, ""RoomKey"" TEXT NOT NULL DEFAULT 'general', ""UserId"" INTEGER NOT NULL DEFAULT 0, ""LastReadMessageId"" INTEGER NOT NULL DEFAULT 0, ""UpdatedAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""OfficeMessageReads"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_OfficeMessageReads"" PRIMARY KEY AUTOINCREMENT, ""MessageId"" INTEGER NOT NULL DEFAULT 0, ""OfficeId"" INTEGER NOT NULL DEFAULT 0, ""UserId"" INTEGER NOT NULL DEFAULT 0, ""UserName"" TEXT NULL, ""ReadAtUtc"" TEXT NOT NULL);",
                     @"CREATE TABLE IF NOT EXISTS ""SeatRequests"" (""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SeatRequests"" PRIMARY KEY AUTOINCREMENT, ""TripId"" INTEGER NOT NULL DEFAULT 0, ""TripCode"" TEXT NULL, ""FromOfficeId"" INTEGER NOT NULL DEFAULT 0, ""FromOfficeName"" TEXT NULL, ""ToOfficeId"" INTEGER NOT NULL DEFAULT 0, ""ToOfficeName"" TEXT NULL, ""Count"" INTEGER NOT NULL DEFAULT 0, ""PassengerName"" TEXT NULL, ""Note"" TEXT NULL, ""Status"" TEXT NOT NULL DEFAULT 'pending', ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0, ""CreatedByName"" TEXT NULL, ""DecidedAtUtc"" TEXT NULL, ""DecidedByName"" TEXT NULL, ""DecisionNote"" TEXT NULL, ""TicketNumbers"" TEXT NULL, ""Amount"" TEXT NOT NULL DEFAULT '0', ""SettledAtUtc"" TEXT NULL, ""SettledByName"" TEXT NULL, ""SettlementRef"" TEXT NULL);"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* موجود */ }


        }

        // ترقية آمنة: حقول جدول الرحلات الناقصة عن القديمة (مشرف · مقاعد · أجر السائق · أجر المشرف) — ٢٤ ديسمبر.
        foreach (var sql in new[]
                 {
                     "ALTER TABLE \"TripSchedules\" ADD COLUMN \"SupervisorId\" INTEGER NULL;",
                     "ALTER TABLE \"TripSchedules\" ADD COLUMN \"SeatCapacity\" INTEGER NOT NULL DEFAULT 0;",
                     "ALTER TABLE \"TripSchedules\" ADD COLUMN \"DriverPay\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"TripSchedules\" ADD COLUMN \"SupervisorPay\" TEXT NOT NULL DEFAULT '0';"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); } catch { /* العمود موجود */ }
        }

        // ترقية آمنة: الخزائن المتعددة داخل المكتب (طلب المالك ٢٤ ديسمبر) — جدول جديد وعمود ربط على حركة الخزينة.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""CashBoxes"" (
                ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_CashBoxes"" PRIMARY KEY AUTOINCREMENT,
                ""OfficeId"" INTEGER NOT NULL,
                ""Name"" TEXT NOT NULL,
                ""OpeningBalance"" TEXT NOT NULL DEFAULT '0',
                ""AccountCode"" TEXT NULL,
                ""IsActive"" INTEGER NOT NULL DEFAULT 1,
                ""CreatedAtUtc"" TEXT NOT NULL);", ct);
        }
        catch { /* الجدول موجود */ }
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"CashBoxId\" INTEGER NULL;", ct);
        }
        catch { /* العمود موجود */ }
        // خزنة افتراضية واحدة لكل مكتب قائم باسمه، بلا رصيد افتتاحي وبلا ربط حساب — تُنشأ مرة واحدة فقط.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"INSERT INTO ""CashBoxes"" (""OfficeId"",""Name"",""OpeningBalance"",""AccountCode"",""IsActive"",""CreatedAtUtc"")
                SELECT o.""Id"", 'خزنة ' || o.""Name"", '0', NULL, 1, datetime('now')
                FROM ""Offices"" o
                WHERE NOT EXISTS (SELECT 1 FROM ""CashBoxes"" b WHERE b.""OfficeId"" = o.""Id"");", ct);
        }
        catch { /* تعذّر الإنشاء الأولي — لا يمنع التشغيل */ }

        // ترقية آمنة: طريقة القبض على حركة الخزينة (حساب المحفظة الإلكترونية 1011) — طلب المالك ٢٤ ديسمبر.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"Method\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: عمود «رحلة خارجية» لقاعدة قائمة.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Trips\" ADD COLUMN \"IsExternal\" INTEGER NOT NULL DEFAULT 0;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // ترقية آمنة: أعمدة القيد العكسي على حركات الخزينة والمصروفات لقاعدة قائمة (كل عمود في محاولة مستقلة).
        foreach (var sql in new[]
                 {
                     "ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"ReversalOfTransactionId\" INTEGER NULL;",
                     "ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"ReversedAtUtc\" TEXT NULL;",
                     "ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"ReversalReason\" TEXT NULL;",
                     "ALTER TABLE \"Expenses\" ADD COLUMN \"ReversedAtUtc\" TEXT NULL;",
                     "ALTER TABLE \"Expenses\" ADD COLUMN \"ReversalReason\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"Model\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"LicenceExpiry\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"InsuranceExpiry\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"OdometerKm\" INTEGER NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"KmLastMaintenance\" INTEGER NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"PlateNumber\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"CostCenter\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"TrackingProviderId\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"TrackingProvider\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"TrackingLinkedAtUtc\" TEXT NULL;",
                     "ALTER TABLE \"Buses\" ADD COLUMN \"PetroappBusId\" TEXT NULL;",
                     "ALTER TABLE \"FuelLogs\" ADD COLUMN \"Commission\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"FuelLogs\" ADD COLUMN \"SupplierId\" INTEGER NULL;",
                     "ALTER TABLE \"FuelLogs\" ADD COLUMN \"ExternalRef\" TEXT NULL;",
                     "ALTER TABLE \"Drivers\" ADD COLUMN \"LicenceExpiry\" TEXT NULL;",
                     "ALTER TABLE \"Drivers\" ADD COLUMN \"NationalId\" TEXT NULL;",
                     "ALTER TABLE \"Drivers\" ADD COLUMN \"HireDate\" TEXT NULL;",
                     "ALTER TABLE \"Drivers\" ADD COLUMN \"Address\" TEXT NULL;",
                     "ALTER TABLE \"Drivers\" ADD COLUMN \"DefaultPay\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"ScheduleId\" INTEGER NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"DriverPay\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"SupervisorPay\" TEXT NOT NULL DEFAULT '0';",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"SupervisorId\" INTEGER NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"SupervisorName\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"SeatAllocJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"SharedOfficesJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"IntermediateStationsJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"BoardStationsJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"AlightStationsJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"BoardWavesJson\" TEXT NULL;",
                     "ALTER TABLE \"Trips\" ADD COLUMN \"Bookable\" INTEGER NOT NULL DEFAULT 0;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"Group\" TEXT NULL;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"BoardStationId\" INTEGER NULL;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"AlightStationId\" INTEGER NULL;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"BagCount\" INTEGER NOT NULL DEFAULT 0;",
                     "ALTER TABLE \"Tickets\" ADD COLUMN \"PayMethod\" TEXT NULL;"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); }
            catch { /* العمود موجود بالفعل أو الجدول لم يُنشأ بعد */ }
        }

        // خزينة الموظف (طلب المالك ٢٤ ديسمبر): الحائز وإثبات التسليم على حركات الخزينة، وتوافق خلفي empId = by.
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"EmployeeId\" INTEGER NULL;", ct);
        }
        catch { /* العمود موجود بالفعل */ }
        try
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TreasuryTransactions\" ADD COLUMN \"TransferId\" TEXT NULL;", ct);
        }
        catch { /* العمود موجود بالفعل */ }
        try
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE \"TreasuryTransactions\" SET \"EmployeeId\" = \"UserId\" WHERE \"EmployeeId\" IS NULL;", ct);
        }
        catch { /* لا شيء */ }

        // جدول طلبات إلغاء الحجز المدفوع (أمر المالك ٢٤ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""CancellationRequests"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_CancellationRequests"" PRIMARY KEY AUTOINCREMENT,
  ""TicketId"" INTEGER NOT NULL DEFAULT 0,
  ""TicketNumber"" TEXT NOT NULL DEFAULT '',
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedOfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedByName"" TEXT NOT NULL DEFAULT '',
  ""RequestedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""Status"" TEXT NOT NULL DEFAULT 'pending_approval',
  ""Amount"" TEXT NOT NULL DEFAULT '0',
  ""PayoutMethod"" TEXT NOT NULL DEFAULT 'cash',
  ""PayoutToEmployeeId"" INTEGER NULL,
  ""Reason"" TEXT NULL,
  ""Reference"" TEXT NOT NULL DEFAULT '',
  ""ApproverUserId"" INTEGER NULL,
  ""ApproverName"" TEXT NULL,
  ""ApprovedAtUtc"" TEXT NULL,
  ""DecisionNote"" TEXT NULL,
  ""PaidAtUtc"" TEXT NULL,
  ""PaidByUserId"" INTEGER NULL,
  ""PayoutTransactionId"" INTEGER NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // جدول تقييم الركاب (قرار المالك ٢٥ ديسمبر): رمز لكل تذكرة، تقييم واحد لكل رمز.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TripReviews"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TripReviews"" PRIMARY KEY AUTOINCREMENT,
  ""Token"" TEXT NOT NULL DEFAULT '',
  ""TicketId"" INTEGER NOT NULL DEFAULT 0,
  ""TicketNumber"" TEXT NOT NULL DEFAULT '',
  ""TripId"" INTEGER NOT NULL DEFAULT 0,
  ""TripLine"" TEXT NOT NULL DEFAULT '',
  ""DriverId"" INTEGER NULL,
  ""DriverName"" TEXT NULL,
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""OfficeName"" TEXT NOT NULL DEFAULT '',
  ""CreatedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""SubmittedAtUtc"" TEXT NULL,
  ""TripRating"" INTEGER NOT NULL DEFAULT 0,
  ""DriverRating"" INTEGER NOT NULL DEFAULT 0,
  ""OfficeRating"" INTEGER NOT NULL DEFAULT 0,
  ""Note"" TEXT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // جدول سوق المقاعد بين المكاتب (قرار المالك ٢٥ ديسمبر): فتح كرسي محدد لمكتب آخر وإعادته.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""SeatDelegations"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SeatDelegations"" PRIMARY KEY AUTOINCREMENT,
  ""TripId"" INTEGER NOT NULL DEFAULT 0,
  ""SeatNumber"" INTEGER NOT NULL DEFAULT 0,
  ""FromOfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""FromOfficeName"" TEXT NOT NULL DEFAULT '',
  ""ToOfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""ToOfficeName"" TEXT NOT NULL DEFAULT '',
  ""Status"" TEXT NOT NULL DEFAULT 'open',
  ""OpenedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""OpenedByName"" TEXT NOT NULL DEFAULT '',
  ""OpenedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""ReturnedByUserId"" INTEGER NULL,
  ""ReturnedByName"" TEXT NULL,
  ""ReturnedAtUtc"" TEXT NULL,
  ""Note"" TEXT NULL,
  ""Reference"" TEXT NOT NULL DEFAULT '');", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // جدول تسويات فرق المطابقة (قرار المالك ٢٥ ديسمبر): لا يُرحَّل قيده إلا بموافقة المالك.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ReconSettlements"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ReconSettlements"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""OfficeName"" TEXT NOT NULL DEFAULT '',
  ""Amount"" TEXT NOT NULL DEFAULT '0',
  ""DebitAccount"" TEXT NOT NULL DEFAULT '1010',
  ""CreditAccount"" TEXT NOT NULL DEFAULT '3020',
  ""Reason"" TEXT NOT NULL DEFAULT '',
  ""Status"" TEXT NOT NULL DEFAULT 'pending',
  ""Reference"" TEXT NOT NULL DEFAULT '',
  ""RequestedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedByName"" TEXT NOT NULL DEFAULT '',
  ""RequestedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""DecidedByUserId"" INTEGER NULL,
  ""DecidedByName"" TEXT NULL,
  ""DecidedAtUtc"" TEXT NULL,
  ""DecisionNote"" TEXT NULL,
  ""JournalEntryId"" INTEGER NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // أعمدة أرقام المرتجع في طلبات الإلغاء (أمر المالك ٢٥ ديسمبر): تُضاف لقاعدة قائمة بلا فقدان بيانات.
        foreach (var col in new[]
        {
            "ALTER TABLE \"CancellationRequests\" ADD COLUMN \"PaidAmount\" TEXT NOT NULL DEFAULT '0';",
            "ALTER TABLE \"CancellationRequests\" ADD COLUMN \"FeePercent\" INTEGER NOT NULL DEFAULT 0;",
            "ALTER TABLE \"CancellationRequests\" ADD COLUMN \"FeeAmount\" TEXT NOT NULL DEFAULT '0';",
            "ALTER TABLE \"CancellationRequests\" ADD COLUMN \"QuotedAtUtc\" TEXT NULL;"
        })
        {
            try { await db.Database.ExecuteSqlRawAsync(col, ct); } catch { /* العمود موجود بالفعل */ }
        }
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ApprovalRequests"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ApprovalRequests"" PRIMARY KEY AUTOINCREMENT,
  ""Kind"" TEXT NOT NULL DEFAULT 'disbursement',
  ""Title"" TEXT NOT NULL DEFAULT '',
  ""Amount"" TEXT NOT NULL DEFAULT '0',
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""RequestedByName"" TEXT NOT NULL DEFAULT '',
  ""RequestedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""Status"" TEXT NOT NULL DEFAULT 'pending',
  ""RequiredLevels"" INTEGER NOT NULL DEFAULT 1,
  ""ApprovalsCount"" INTEGER NOT NULL DEFAULT 0,
  ""Note"" TEXT NULL,
  ""DecisionNote"" TEXT NULL,
  ""Reference"" TEXT NOT NULL DEFAULT '',
  ""TreasuryTransactionId"" INTEGER NULL,
  ""PostedAtUtc"" TEXT NULL);", ct);
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""ApprovalSteps"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ApprovalSteps"" PRIMARY KEY AUTOINCREMENT,
  ""RequestId"" INTEGER NOT NULL,
  ""Level"" INTEGER NOT NULL DEFAULT 1,
  ""ApproverUserId"" INTEGER NOT NULL DEFAULT 0,
  ""ApproverName"" TEXT NOT NULL DEFAULT '',
  ""Decision"" TEXT NOT NULL DEFAULT 'approved',
  ""DecidedAtUtc"" TEXT NOT NULL DEFAULT '',
  ""Note"" TEXT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // جدول دليل الحسابات: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""Accounts"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Accounts"" PRIMARY KEY AUTOINCREMENT,
  ""Code"" TEXT NOT NULL DEFAULT '',
  ""Name"" TEXT NOT NULL DEFAULT '',
  ""Type"" TEXT NOT NULL DEFAULT 'asset',
  ""Nature"" TEXT NOT NULL DEFAULT 'dr',
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""CreatedAtUtc"" TEXT NOT NULL DEFAULT '0001-01-01 00:00:00');", ct);
        }
        catch { /* الجدول موجود */ }

        // جدول الجدول الأسبوعي: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TripSchedules"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TripSchedules"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL,
  ""Title"" TEXT NOT NULL DEFAULT '',
  ""OriginCity"" TEXT NOT NULL DEFAULT '',
  ""DestinationCity"" TEXT NOT NULL DEFAULT '',
  ""LineName"" TEXT NOT NULL DEFAULT '',
  ""DepartureTime"" TEXT NOT NULL DEFAULT '08:00',
  ""DurationMinutes"" INTEGER NOT NULL DEFAULT 120,
  ""BusId"" INTEGER NOT NULL DEFAULT 0,
  ""DriverId"" INTEGER NOT NULL DEFAULT 0,
  ""DaysMask"" INTEGER NOT NULL DEFAULT 0,
  ""TicketPrice"" TEXT NOT NULL DEFAULT '0',
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0);", ct);
        }
        catch { /* الجدول موجود */ }

        // جدولا الصيانة والوقود: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشآن هنا.
        foreach (var sql in new[]
                 {
                     @"CREATE TABLE IF NOT EXISTS ""BusMaintenances"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_BusMaintenances"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL,
  ""OfficeId"" INTEGER NOT NULL,
  ""Date"" TEXT NOT NULL,
  ""Type"" TEXT NOT NULL DEFAULT 'عام',
  ""Cost"" TEXT NOT NULL DEFAULT '0',
  ""OdometerKm"" INTEGER NULL,
  ""NextDate"" TEXT NULL,
  ""NextKm"" INTEGER NULL,
  ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0);",
                     @"CREATE TABLE IF NOT EXISTS ""FuelLogs"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FuelLogs"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL,
  ""OfficeId"" INTEGER NOT NULL,
  ""Date"" TEXT NOT NULL,
  ""Litres"" TEXT NOT NULL DEFAULT '0',
  ""Cost"" TEXT NOT NULL DEFAULT '0',
  ""OdometerKm"" INTEGER NULL,
  ""TripId"" INTEGER NULL,
  ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0);"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); }
            catch { /* الجدول موجود */ }
        }

        // تذاكر الصيانة وسطور قطعها (البند ١٣): EnsureCreated لا يضيف جدولًا لقاعدة قائمة.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""MaintenanceTickets"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_MaintenanceTickets"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL,
  ""FaultType"" TEXT NOT NULL DEFAULT 'عام', ""Description"" TEXT NULL,
  ""TechnicianName"" TEXT NULL, ""TechnicianAtUtc"" TEXT NULL, ""OdometerKm"" INTEGER NULL,
  ""LaborCost"" TEXT NOT NULL DEFAULT '0', ""PartsCost"" TEXT NOT NULL DEFAULT '0',
  ""Status"" INTEGER NOT NULL DEFAULT 1, ""OpenedAtUtc"" TEXT NOT NULL, ""ClosedAtUtc"" TEXT NULL,
  ""ClosedByUserId"" INTEGER NULL, ""Note"" TEXT NULL, ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""MaintenanceTicketParts"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_MaintenanceTicketParts"" PRIMARY KEY AUTOINCREMENT,
  ""TicketId"" INTEGER NOT NULL, ""PartId"" INTEGER NOT NULL, ""PartName"" TEXT NOT NULL,
  ""Quantity"" INTEGER NOT NULL, ""UnitPrice"" TEXT NOT NULL DEFAULT '0',
  ""AtUtc"" TEXT NOT NULL, ""UserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_MaintenanceTickets_Number"" ON ""MaintenanceTickets"" (""Number"");", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_MaintenanceTickets_Bus"" ON ""MaintenanceTickets"" (""BusId"", ""Status"");", ct);
        // البند ١٤: مستندات التكلفة (فواتير صيانة ومصاريف) المرتبطة بالتذكرة + عمود تكلفتها على التذكرة.
        try { await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""DocsCost"" TEXT NOT NULL DEFAULT '0';", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        // البند ١٥: الصيانة الدورية (نوع + موافقة + قيد تلقائي بمركز تكلفة المركبة).
        foreach (var ddl in new[]
                 {
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""IsScheduled"" INTEGER NOT NULL DEFAULT 0;",
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""MaintType"" TEXT NULL;",
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""ApprovalStatus"" INTEGER NOT NULL DEFAULT 0;",
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""ApprovedByUserId"" INTEGER NULL;",
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""ApprovedAtUtc"" TEXT NULL;",
                     @"ALTER TABLE ""MaintenanceTickets"" ADD COLUMN ""JournalEntryId"" INTEGER NULL;"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(ddl, ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""MaintenanceCostDocs"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_MaintenanceCostDocs"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""Kind"" TEXT NOT NULL DEFAULT 'invoice', ""DocDate"" TEXT NOT NULL,
  ""TicketId"" INTEGER NULL, ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL,
  ""SupplierId"" INTEGER NULL, ""SupplierName"" TEXT NULL, ""Amount"" TEXT NOT NULL DEFAULT '0',
  ""AccountCode"" TEXT NOT NULL DEFAULT '5020', ""PaidNow"" INTEGER NOT NULL DEFAULT 1,
  ""JournalEntryId"" INTEGER NULL, ""Note"" TEXT NULL, ""CreatedAtUtc"" TEXT NOT NULL,
  ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE UNIQUE INDEX IF NOT EXISTS ""IX_MaintenanceCostDocs_Number"" ON ""MaintenanceCostDocs"" (""Number"");", ct);
        // البند ٢٢: طلبات تجديد الرخص والتأمين.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""FleetRenewalRequests"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FleetRenewalRequests"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL, ""DocumentId"" INTEGER NULL,
  ""Kind"" TEXT NOT NULL DEFAULT 'رخصة حافلة', ""CurrentExpiry"" TEXT NULL,
  ""Status"" INTEGER NOT NULL DEFAULT 1, ""RequestedAtUtc"" TEXT NOT NULL, ""RequestedByUserId"" INTEGER NOT NULL,
  ""DoneAtUtc"" TEXT NULL, ""DoneByUserId"" INTEGER NULL, ""NewExpiry"" TEXT NULL, ""Note"" TEXT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_FleetRenewalRequests_Bus"" ON ""FleetRenewalRequests"" (""BusId"", ""Status"");", ct);
        // البند ٢١: وثائق التأمين وأقساطها.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""FleetInsurancePolicies"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FleetInsurancePolicies"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL, ""Company"" TEXT NOT NULL,
  ""PolicyNumber"" TEXT NULL, ""StartDate"" TEXT NOT NULL, ""EndDate"" TEXT NOT NULL,
  ""TotalPremium"" TEXT NOT NULL DEFAULT '0', ""InstallmentCount"" INTEGER NOT NULL DEFAULT 1,
  ""Note"" TEXT NULL, ""CreatedAtUtc"" TEXT NOT NULL, ""UserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""FleetInsuranceInstallments"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FleetInsuranceInstallments"" PRIMARY KEY AUTOINCREMENT,
  ""PolicyId"" INTEGER NOT NULL, ""Seq"" INTEGER NOT NULL, ""DueDate"" TEXT NOT NULL,
  ""Amount"" TEXT NOT NULL DEFAULT '0', ""PaidAtUtc"" TEXT NULL, ""PaidAmount"" TEXT NULL,
  ""ExpenseId"" INTEGER NULL, ""PaidByUserId"" INTEGER NULL, ""Note"" TEXT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_FleetInsuranceInstallments_Policy"" ON ""FleetInsuranceInstallments"" (""PolicyId"", ""DueDate"");", ct);
        // البند ٢٣: الحوادث والتعويضات.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""FleetAccidents"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FleetAccidents"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL, ""DriverId"" INTEGER NULL,
  ""OccurredAtUtc"" TEXT NOT NULL, ""Location"" TEXT NULL, ""Description"" TEXT NOT NULL, ""OtherParty"" TEXT NULL,
  ""PoliceReportNo"" TEXT NULL, ""Fault"" INTEGER NOT NULL DEFAULT 0,
  ""DamageCost"" TEXT NOT NULL DEFAULT '0', ""CompensationDue"" TEXT NOT NULL DEFAULT '0', ""CompensationPaid"" TEXT NOT NULL DEFAULT '0',
  ""Status"" INTEGER NOT NULL DEFAULT 1, ""ExpenseId"" INTEGER NULL, ""ClosedAtUtc"" TEXT NULL, ""ClosedByUserId"" INTEGER NULL,
  ""Note"" TEXT NULL, ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_FleetAccidents_Bus"" ON ""FleetAccidents"" (""BusId"", ""Status"");", ct);
        // البند ٢٦: الشيكات الواردة والصادرة وتحصيلها.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""Cheques"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Cheques"" PRIMARY KEY AUTOINCREMENT,
  ""Direction"" INTEGER NOT NULL DEFAULT 1, ""BankId"" INTEGER NULL, ""BankName"" TEXT NOT NULL,
  ""Number"" TEXT NOT NULL, ""Party"" TEXT NOT NULL, ""Amount"" TEXT NOT NULL DEFAULT '0', ""DueDate"" TEXT NOT NULL,
  ""Status"" INTEGER NOT NULL DEFAULT 1, ""CollectedAtUtc"" TEXT NULL, ""OfficeId"" INTEGER NULL, ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_Cheques_Due"" ON ""Cheques"" (""Direction"", ""Status"", ""DueDate"");", ct);
        // البند ٣٨: متابعة العملاء والعملاء المحتملين.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""CustomerFollowUps"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_CustomerFollowUps"" PRIMARY KEY AUTOINCREMENT,
  ""CustomerId"" INTEGER NULL, ""Name"" TEXT NOT NULL, ""Phone"" TEXT NOT NULL, ""Stage"" TEXT NOT NULL DEFAULT 'lead',
  ""AssignedUserId"" INTEGER NULL, ""AssignedName"" TEXT NULL, ""NextActionAtUtc"" TEXT NULL, ""NextAction"" TEXT NULL,
  ""Note"" TEXT NULL, ""CreatedAtUtc"" TEXT NOT NULL, ""LastTouchedAtUtc"" TEXT NULL,
  ""CreatedByUserId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_CustomerFollowUps_Stage"" ON ""CustomerFollowUps"" (""Stage"", ""NextActionAtUtc"");", ct);
        // البند ٣٢: إشعارات دائنة ومدينة.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""CreditNotes"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_CreditNotes"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""Kind"" TEXT NOT NULL DEFAULT 'credit', ""InvoiceId"" INTEGER NULL,
  ""CustomerName"" TEXT NOT NULL, ""Amount"" TEXT NOT NULL DEFAULT '0', ""Reason"" TEXT NOT NULL,
  ""IssuedAtUtc"" TEXT NOT NULL, ""Status"" TEXT NOT NULL DEFAULT 'issued', ""CancelledAtUtc"" TEXT NULL,
  ""CancelReason"" TEXT NULL, ""OfficeId"" INTEGER NOT NULL, ""CreatedBy"" TEXT NOT NULL,
  ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        // البند ٣٧: عروض الأسعار (لا تُحرّك مالًا، وتُحوَّل إلى فاتورة عند القبول).
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""Quotes"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Quotes"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""IssuedAtUtc"" TEXT NOT NULL, ""ValidUntil"" TEXT NOT NULL, ""OfficeId"" INTEGER NOT NULL,
  ""CustomerName"" TEXT NOT NULL, ""CustomerPhone"" TEXT NULL,
  ""TaxPercent"" TEXT NOT NULL DEFAULT '0', ""SubTotal"" TEXT NOT NULL DEFAULT '0', ""TaxTotal"" TEXT NOT NULL DEFAULT '0',
  ""GrandTotal"" TEXT NOT NULL DEFAULT '0', ""Status"" TEXT NOT NULL DEFAULT 'open', ""InvoiceId"" INTEGER NULL,
  ""Note"" TEXT NULL, ""CreatedBy"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""QuoteLines"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_QuoteLines"" PRIMARY KEY AUTOINCREMENT,
  ""QuoteId"" INTEGER NOT NULL, ""Description"" TEXT NOT NULL, ""Quantity"" TEXT NOT NULL DEFAULT '1',
  ""UnitPrice"" TEXT NOT NULL DEFAULT '0', ""Discount"" TEXT NOT NULL DEFAULT '0', ""LineTotal"" TEXT NOT NULL DEFAULT '0');", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_QuoteLines_Quote"" ON ""QuoteLines"" (""QuoteId"");", ct);
        // البند ٣١: فاتورة بيع ضريبية مستقلة عن التذكرة.
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""SalesInvoices"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SalesInvoices"" PRIMARY KEY AUTOINCREMENT,
  ""Number"" TEXT NOT NULL, ""IssuedAtUtc"" TEXT NOT NULL, ""OfficeId"" INTEGER NOT NULL,
  ""CustomerName"" TEXT NOT NULL, ""CustomerTaxNumber"" TEXT NULL, ""CustomerPhone"" TEXT NULL,
  ""TaxPercent"" TEXT NOT NULL DEFAULT '0', ""SubTotal"" TEXT NOT NULL DEFAULT '0', ""TaxTotal"" TEXT NOT NULL DEFAULT '0',
  ""GrandTotal"" TEXT NOT NULL DEFAULT '0', ""TripId"" INTEGER NULL, ""TicketId"" INTEGER NULL, ""Note"" TEXT NULL,
  ""CreatedBy"" TEXT NOT NULL, ""CreatedByUserId"" INTEGER NOT NULL);", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""SalesInvoiceLines"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SalesInvoiceLines"" PRIMARY KEY AUTOINCREMENT,
  ""InvoiceId"" INTEGER NOT NULL, ""Description"" TEXT NOT NULL, ""Quantity"" TEXT NOT NULL DEFAULT '1',
  ""UnitPrice"" TEXT NOT NULL DEFAULT '0', ""Discount"" TEXT NOT NULL DEFAULT '0',
  ""LineTotal"" TEXT NOT NULL DEFAULT '0', ""TaxAmount"" TEXT NOT NULL DEFAULT '0');", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_SalesInvoiceLines_Invoice"" ON ""SalesInvoiceLines"" (""InvoiceId"");", ct);
        await db.Database.ExecuteSqlRawAsync(@"CREATE INDEX IF NOT EXISTS ""IX_SalesInvoices_Number"" ON ""SalesInvoices"" (""Number"");", ct);
        // البند ٩: مرفق البلاغ (صورة/صوت) واسم المُبلِّغ على تذكرة الصيانة.
        foreach (var (col, sql) in new[]
        {
            ("ReportMediaPath", db.Database.IsSqlServer() ? "nvarchar(200) NULL" : "TEXT NULL"),
            ("ReportedByName", db.Database.IsSqlServer() ? "nvarchar(160) NULL" : "TEXT NULL")
        })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [MaintenanceTickets] ADD [{col}] {sql};"
                    : $"ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"{col}\" {sql};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }

        // البند ٤ من منظومة الصيانة: عمود الورشة على تذكرة الصيانة (للمقارنة بين الورش).
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? "ALTER TABLE [MaintenanceTickets] ADD [Workshop] nvarchar(160) NULL;"
                : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"Workshop\" TEXT NULL;", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // عطب ٢٨ ديسمبر: جدول قوائم الأسعار كان يُنشأ على SQLite فقط، فسقطت شاشة الفواتير على SQL Server
        // بخطأ «Invalid object name 'PriceLists'». يُنشأ هنا لكلا المزوّدين قبل أي قراءة.
        try
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                ? @"IF OBJECT_ID('PriceLists','U') IS NULL
CREATE TABLE PriceLists (
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PriceLists PRIMARY KEY,
  Name nvarchar(200) NOT NULL,
  CustomerCategoryId int NULL,
  CustomerId int NULL,
  DiscountPercent decimal(18,2) NOT NULL CONSTRAINT DF_PriceLists_Pct DEFAULT 0,
  IsActive bit NOT NULL CONSTRAINT DF_PriceLists_Active DEFAULT 1,
  CreatedAtUtc datetime2 NOT NULL CONSTRAINT DF_PriceLists_Created DEFAULT SYSUTCDATETIME());"
                : @"CREATE TABLE IF NOT EXISTS ""PriceLists"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PriceLists"" PRIMARY KEY AUTOINCREMENT,
  ""Name"" TEXT NOT NULL, ""CustomerCategoryId"" INTEGER NULL, ""CustomerId"" INTEGER NULL,
  ""DiscountPercent"" TEXT NOT NULL DEFAULT '0', ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""CreatedAtUtc"" TEXT NOT NULL);", ct);
        }
        catch (Exception ex) { if (!Benign(ex)) throw; }

        // البند ٣ (قوائم أسعار لكل عميل): ربط الفاتورة بالعميل وقائمة أسعاره — عمودان اختياريان.
        foreach (var (col, sqlType) in new[] { ("CustomerId", "INTEGER NULL"), ("PriceListId", "INTEGER NULL"), ("PriceListDiscount", "TEXT NOT NULL DEFAULT '0'") })
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer()
                    ? $"ALTER TABLE [SalesInvoices] ADD [{col}] {(col == "PriceListDiscount" ? "decimal(18,2) NOT NULL DEFAULT 0" : "int NULL")};"
                    : $"ALTER TABLE \"SalesInvoices\" ADD COLUMN \"{col}\" {sqlType};", ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
        // جدول المرتبات (أمر المالك ٢٥ ديسمبر): البدلات على الموظف، والبدلات وأيام الغياب على سطر المرتب.
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Employees\" ADD COLUMN \"Allowances\" TEXT NOT NULL DEFAULT '0';", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"PayrollItems\" ADD COLUMN \"Allowances\" TEXT NOT NULL DEFAULT '0';", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"PayrollItems\" ADD COLUMN \"AbsenceDays\" INTEGER NOT NULL DEFAULT 0;", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        // البند ٢٦ (قرار المالك ٢٥ ديسمبر): التحصيل يُقبض على خزنة يختارها المستخدم — عمودان لقاعدة قائمة.
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Cheques\" ADD COLUMN \"CashBoxId\" INTEGER NULL;", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Cheques\" ADD COLUMN \"TreasuryTransactionId\" INTEGER NULL;", ct); } catch (Exception ex) { if (!Benign(ex)) throw; }


        // جدول مستندات الأسطول: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""FleetDocuments"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_FleetDocuments"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL,
  ""OwnerType"" TEXT NOT NULL DEFAULT 'bus',
  ""OwnerId"" INTEGER NOT NULL DEFAULT 0,
  ""Kind"" TEXT NOT NULL DEFAULT 'أخرى',
  ""Number"" TEXT NULL,
  ""ExpiresAt"" TEXT NULL,
  ""Url"" TEXT NULL,
  ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0);", ct);
        }
        catch { /* الجدول موجود */ }

        // جدولا الاشتراكات والباقات: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشآن هنا.
        foreach (var sql in new[]
                 {
                     @"CREATE TABLE IF NOT EXISTS ""SubscriptionPackages"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_SubscriptionPackages"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL,
  ""Name"" TEXT NOT NULL DEFAULT '',
  ""Months"" INTEGER NOT NULL DEFAULT 1,
  ""Price"" TEXT NOT NULL DEFAULT '0',
  ""Trips"" INTEGER NOT NULL DEFAULT 0,
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0);",
                     @"CREATE TABLE IF NOT EXISTS ""Subscriptions"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Subscriptions"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL,
  ""CustomerName"" TEXT NOT NULL DEFAULT '',
  ""Phone"" TEXT NOT NULL DEFAULT '',
  ""PackageId"" INTEGER NULL,
  ""PackageName"" TEXT NOT NULL DEFAULT '',
  ""Months"" INTEGER NOT NULL DEFAULT 1,
  ""Price"" TEXT NOT NULL DEFAULT '0',
  ""Trips"" INTEGER NOT NULL DEFAULT 0,
  ""Used"" INTEGER NOT NULL DEFAULT 0,
  ""StartDate"" TEXT NOT NULL,
  ""EndDate"" TEXT NOT NULL,
  ""Status"" TEXT NOT NULL DEFAULT 'active',
  ""Terms"" TEXT NULL,
  ""PaymentMethod"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""UserId"" INTEGER NOT NULL DEFAULT 0,
  ""CancelledAtUtc"" TEXT NULL,
  ""RefundAmount"" TEXT NOT NULL DEFAULT '0',
  ""TreasuryTransactionId"" INTEGER NULL);"
                 })
        {
            try { await db.Database.ExecuteSqlRawAsync(sql, ct); }
            catch { /* الجدول موجود */ }
        }

        // جدول تتبّع الحافلة: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""TripLocations"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TripLocations"" PRIMARY KEY AUTOINCREMENT,
  ""TripId"" INTEGER NOT NULL,
  ""OfficeId"" INTEGER NOT NULL,
  ""Latitude"" REAL NOT NULL DEFAULT 0,
  ""Longitude"" REAL NOT NULL DEFAULT 0,
  ""AccuracyMeters"" REAL NULL,
  ""UpdatedAtUtc"" TEXT NOT NULL,
  ""IsSharing"" INTEGER NOT NULL DEFAULT 0,
  ""UserId"" INTEGER NOT NULL DEFAULT 0,
  ""StoppedAtUtc"" TEXT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        // جدول التحصيل من الموظفين: EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS ""EmployeeRemittances"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_EmployeeRemittances"" PRIMARY KEY AUTOINCREMENT,
  ""TripId"" INTEGER NOT NULL,
  ""OfficeId"" INTEGER NOT NULL,
  ""UserId"" INTEGER NOT NULL,
  ""Amount"" TEXT NOT NULL DEFAULT '0',
  ""Method"" TEXT NOT NULL DEFAULT 'نقدي',
  ""Kind"" TEXT NOT NULL DEFAULT 't',
  ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""TreasuryTransactionId"" INTEGER NOT NULL DEFAULT 0);", ct);
        }
        catch { /* الجدول موجود */ }

        // جدول سطور الأخطاء لبطاقة «حال النظام» (طلب المالك ٢٧ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""ErrorLogs"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ErrorLogs"" PRIMARY KEY AUTOINCREMENT,
  ""AtUtc"" TEXT NOT NULL,
  ""UserName"" TEXT NULL,
  ""Path"" TEXT NOT NULL DEFAULT '',
  ""Method"" TEXT NOT NULL DEFAULT 'GET',
  ""StatusCode"" INTEGER NOT NULL DEFAULT 500,
  ""Message"" TEXT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        // تنبيهات الحركات الحساسة (الفكرة ٢، أمر المالك ٢٧ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""OwnerAlerts"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_OwnerAlerts"" PRIMARY KEY AUTOINCREMENT,
  ""AtUtc"" TEXT NOT NULL,
  ""Kind"" TEXT NOT NULL DEFAULT 'discount',
  ""Title"" TEXT NOT NULL DEFAULT '',
  ""Detail"" TEXT NOT NULL DEFAULT '',
  ""RefType"" TEXT NULL,
  ""RefId"" TEXT NULL,
  ""ActorName"" TEXT NOT NULL DEFAULT '',
  ""IsRead"" INTEGER NOT NULL DEFAULT 0);", ct);
        }
        catch { /* الجدول موجود */ }

        // قفل اليوم بعد التقفيل (الفكرة ٤، أمر المالك ٢٧ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""DayLocks"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_DayLocks"" PRIMARY KEY AUTOINCREMENT,
  ""Day"" TEXT NOT NULL,
  ""LockedAtUtc"" TEXT NOT NULL,
  ""LockedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""LockedByName"" TEXT NOT NULL DEFAULT '',
  ""UnlockedAtUtc"" TEXT NULL,
  ""UnlockedByUserId"" INTEGER NULL,
  ""UnlockedByName"" TEXT NULL,
  ""UnlockReason"" TEXT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        // وضع القراءة فقط التلقائي (البند ٣، أمر المالك ٣١ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""OfficeReadOnlys"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_OfficeReadOnlys"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""OfficeName"" TEXT NOT NULL DEFAULT '',
  ""Day"" TEXT NOT NULL DEFAULT '',
  ""DiffAmount"" TEXT NOT NULL DEFAULT '0',
  ""Reason"" TEXT NOT NULL DEFAULT '',
  ""Source"" TEXT NOT NULL DEFAULT 'auto',
  ""ActivatedAtUtc"" TEXT NOT NULL,
  ""ActivatedByUserId"" INTEGER NULL,
  ""ActivatedByName"" TEXT NOT NULL DEFAULT '',
  ""ShiftOpenAtActivation"" INTEGER NOT NULL DEFAULT 0,
  ""ReleasedAtUtc"" TEXT NULL,
  ""ReleasedByUserId"" INTEGER NULL,
  ""ReleasedByName"" TEXT NULL,
  ""ReleaseReason"" TEXT NULL);", ct);
        }
        catch { /* الجدول موجود */ }
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""OfficeReadOnlyChecks"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_OfficeReadOnlyChecks"" PRIMARY KEY AUTOINCREMENT,
  ""OfficeId"" INTEGER NOT NULL DEFAULT 0,
  ""Day"" TEXT NOT NULL DEFAULT '',
  ""DiffFirst"" TEXT NOT NULL DEFAULT '0',
  ""DiffSecond"" TEXT NOT NULL DEFAULT '0',
  ""Agreed"" INTEGER NOT NULL DEFAULT 0,
  ""CheckedAtUtc"" TEXT NOT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        // أجهزة تتبّع eTrack (أمر المالك ٢٧ ديسمبر): الربط والمزامنة وآخر قراءة.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""TrackingDevices"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TrackingDevices"" PRIMARY KEY AUTOINCREMENT,
  ""Imei"" TEXT NOT NULL DEFAULT '',
  ""Label"" TEXT NOT NULL DEFAULT '',
  ""BusNumber"" TEXT NULL,
  ""VehicleId"" INTEGER NULL,
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""LinkedAtUtc"" TEXT NOT NULL,
  ""LinkedBy"" TEXT NULL,
  ""LastSyncUtc"" TEXT NULL,
  ""GpsTimeUtc"" TEXT NULL,
  ""Latitude"" REAL NULL,
  ""Longitude"" REAL NULL,
  ""SpeedKmh"" INTEGER NULL,
  ""Course"" INTEGER NULL,
  ""AccStatus"" INTEGER NULL,
  ""Battery"" INTEGER NULL,
  ""DataStatus"" INTEGER NULL,
  ""MileageM"" INTEGER NULL,
  ""TodayMileageM"" INTEGER NULL,
  ""FuelLiters"" TEXT NULL,
  ""LastError"" TEXT NULL,
  ""PortalDeviceId"" TEXT NULL,
  ""LiveStatus"" TEXT NULL,
  ""StartOdometerKm"" REAL NULL);", ct);
        }
        catch { /* الجدول موجود */ }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TrackingDevices\" ADD COLUMN \"StartOdometerKm\" REAL NULL;", ct); }
        catch { /* العمود موجود */ }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TrackingDevices\" ADD COLUMN \"LiveStatus\" TEXT NULL;", ct); }
        catch { /* العمود موجود */ }
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"TrackingDevices\" ADD COLUMN \"PortalDeviceId\" TEXT NULL;", ct); }
        catch { /* العمود موجود */ }

        // مسودات الحجز (البند ١٩، أمر المالك ٢٧ ديسمبر).
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""BookingDrafts"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_BookingDrafts"" PRIMARY KEY AUTOINCREMENT,
  ""UserId"" INTEGER NOT NULL DEFAULT 0,
  ""TripId"" INTEGER NOT NULL DEFAULT 0,
  ""PassengerName"" TEXT NOT NULL DEFAULT '',
  ""PassengerPhone"" TEXT NULL,
  ""Seats"" TEXT NULL,
  ""Paid"" TEXT NULL,
  ""Note"" TEXT NULL,
  ""SavedAtUtc"" TEXT NOT NULL,
  ""ExpiresAtUtc"" TEXT NOT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        // عمود «مصروفات أخرى» للرحلة الخارجية (طلب المالك ٢٧ ديسمبر).
        try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Trips\" ADD COLUMN \"ExtOtherCost\" TEXT NULL;", ct); }
        catch { /* العمود موجود */ }

        // قوالب الخط (طلب main ٢٧ ديسمبر): EnsureCreated لا يضيف جدولًا لقاعدة قائمة، فيُنشأ هنا.
        try
        {
            await db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ""LineTemplates"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_LineTemplates"" PRIMARY KEY AUTOINCREMENT,
  ""Name"" TEXT NOT NULL DEFAULT '',
  ""OriginCity"" TEXT NOT NULL DEFAULT '',
  ""DestinationCity"" TEXT NOT NULL DEFAULT '',
  ""DepartureTime"" TEXT NOT NULL DEFAULT '08:00',
  ""TicketPrice"" TEXT NOT NULL DEFAULT '0',
  ""OfficeId"" INTEGER NULL,
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""CreatedAtUtc"" TEXT NOT NULL,
  ""CreatedByUserId"" INTEGER NOT NULL DEFAULT 0,
  ""VoidedAtUtc"" TEXT NULL,
  ""VoidedByUserId"" INTEGER NULL,
  ""VoidReason"" TEXT NULL);", ct);
        }
        catch { /* الجدول موجود */ }

        if (db.Database.IsSqlite())
        {
            // WAL يسمح بالقراءة أثناء الكتابة، ومهلة الانتظار تمنع خطأ "قاعدة البيانات مشغولة" عند التزاحم.
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=30000;", ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;", ct);
        }
    }

    /// <summary>
    /// بذر أساسي محايد المزوّد (يعمل على SQL Server وأي محرك): دليل الحسابات كما في القديمة،
    /// بلا SQL خام وبلا صيغة خاصة بمحرك. لا يلمس حسابًا موجودًا.
    /// </summary>
    /// <summary>
    /// ترقيات أعمدة على SQL Server (عطل ٢٥ ديسمبر ١١:٤٨ م): `EnsureCreated` لا يعدّل جدولًا موجودًا،
    /// وكل أوامر ALTER الأخرى في هذا الملف محصورة في مسار SQLite بعد return مبكر — فعمود جديد في النموذج
    /// كان يبقى غائبًا عن قاعدة الحيّة ويقتل الإقلاع عند أول استعلام للمستخدمين.
    /// كل أمر هنا محميّ بفحص وجود العمود، فلا يلمس عمودًا قائمًا ولا يمسّ بيانات.
    /// </summary>
    /// <summary>
    /// يحوّل نوع خاصية في النموذج إلى تعريف عمود SQL Server. دالة نقية (نص يدخل ونص يخرج) لتُختبر وحدها.
    /// </summary>
    public static string SqlServerColumnDefinition(Type clrType, bool nullable)
    {
        var t = Nullable.GetUnderlyingType(clrType) ?? clrType;
        string sql;
        if (t == typeof(string)) sql = "nvarchar(max)";
        else if (t == typeof(int)) sql = "int";
        else if (t == typeof(long)) sql = "bigint";
        else if (t == typeof(short)) sql = "smallint";
        else if (t == typeof(bool)) sql = "bit";
        else if (t == typeof(decimal)) sql = "decimal(18,2)";
        else if (t == typeof(double)) sql = "float";
        else if (t == typeof(float)) sql = "real";
        else if (t == typeof(DateTime)) sql = "datetime2";
        else if (t == typeof(DateTimeOffset)) sql = "datetimeoffset";
        else if (t == typeof(TimeSpan)) sql = "time";
        else if (t == typeof(Guid)) sql = "uniqueidentifier";
        else if (t == typeof(byte[])) sql = "varbinary(max)";
        else sql = "nvarchar(max)";

        if (nullable) return sql + " NULL";
        // غير قابل للعدم: يُضاف بقيمة افتراضية حتى لا يفشل على صفوف قائمة.
        var def = t == typeof(string) ? "N''"
            : t == typeof(bool) ? "0"
            : t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(Guid) ? null
            : t == typeof(byte[]) ? "0x"
            : "0";
        return def is null ? sql + " NULL" : sql + " NOT NULL DEFAULT " + def;
    }

    /// <summary>
    /// شبكة الأمان العامة: أي عمود في النموذج غير موجود في قاعدة SQL Server يُضاف تلقائيًا.
    /// السبب: العمود اليدوي في قائمة ثابتة كان ينسى كل عمود جديد فيقتل الإقلاع (عطل ٢٥ ديسمبر ٥٠٠٫٣٠).
    /// </summary>
    /// <summary>
    /// جداول النموذج الغائبة عن قاعدة SQL Server القائمة: EnsureCreated لا يعدّل قاعدة موجودة، وأوامر DDL
    /// بصيغة SQLite لا تُنفَّذ على SQL Server (فرع SQLite يعود قبلها). تُنشأ هنا بصيغة SQL Server صريحة.
    /// عطب ٢٩ ديسمبر: غياب ChatMessages/ChatReadStates جعل /Chat يردّ 500.
    /// </summary>
    private static async Task ApplySqlServerMissingTablesAsync(CodeBusDbContext db, CancellationToken ct)
    {
        var ddls = new[]
        {
            @"IF OBJECT_ID(N'[dbo].[PetroAppBalances]', N'U') IS NULL CREATE TABLE [dbo].[PetroAppBalances] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PetroAppBalances] PRIMARY KEY, [AtUtc] DATETIME2 NOT NULL, [MainBalance] DECIMAL(18,3) NULL, [TotalBalance] DECIMAL(18,3) NULL, [TotalSource] NVARCHAR(120) NULL, [SubscriptionName] NVARCHAR(120) NULL, [SubscriptionExpiry] DATETIME2 NULL, [RawJson] NVARCHAR(MAX) NULL, [Ok] BIT NOT NULL DEFAULT 0, [ErrorCode] NVARCHAR(120) NULL);",
            @"IF OBJECT_ID(N'[dbo].[PassengerDelayNotices]', N'U') IS NULL CREATE TABLE [dbo].[PassengerDelayNotices] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PassengerDelayNotices] PRIMARY KEY, [TripId] INT NOT NULL DEFAULT 0, [TripCode] NVARCHAR(50) NULL, [LineName] NVARCHAR(200) NULL, [TicketId] INT NOT NULL DEFAULT 0, [SeatNumber] INT NOT NULL DEFAULT 0, [PassengerName] NVARCHAR(200) NULL, [Phone] NVARCHAR(50) NULL, [DelayMinutes] INT NOT NULL DEFAULT 0, [Message] NVARCHAR(1000) NULL, [AtUtc] DATETIME2 NOT NULL, [NotifiedAtUtc] DATETIME2 NULL, [NotifiedByName] NVARCHAR(100) NULL, [ByUserId] INT NOT NULL DEFAULT 0, [ByName] NVARCHAR(100) NULL);",
            @"IF OBJECT_ID(N'[dbo].[ChatMessages]', N'U') IS NULL CREATE TABLE [dbo].[ChatMessages] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_ChatMessages] PRIMARY KEY, [RoomKey] NVARCHAR(32) NOT NULL DEFAULT N'general', [AuthorUserId] INT NOT NULL DEFAULT 0, [AuthorName] NVARCHAR(200) NOT NULL DEFAULT N'', [OfficeId] INT NULL, [OfficeName] NVARCHAR(200) NULL, [Body] NVARCHAR(2000) NOT NULL DEFAULT N'', [AtUtc] DATETIME2 NOT NULL, [DeletedAtUtc] DATETIME2 NULL, [DeletedByUserId] INT NULL, [DeletedByName] NVARCHAR(200) NULL);",
            @"IF OBJECT_ID(N'[dbo].[ChatReadStates]', N'U') IS NULL CREATE TABLE [dbo].[ChatReadStates] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_ChatReadStates] PRIMARY KEY, [RoomKey] NVARCHAR(32) NOT NULL DEFAULT N'general', [UserId] INT NOT NULL DEFAULT 0, [LastReadMessageId] INT NOT NULL DEFAULT 0, [UpdatedAtUtc] DATETIME2 NOT NULL);",
            @"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ChatMessages_Room_At') CREATE INDEX [IX_ChatMessages_Room_At] ON [dbo].[ChatMessages] ([RoomKey], [AtUtc]);",
            @"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ChatReadStates_Room_User') CREATE UNIQUE INDEX [IX_ChatReadStates_Room_User] ON [dbo].[ChatReadStates] ([RoomKey], [UserId]);"
            ,@"IF OBJECT_ID(N'[dbo].[Announcements]', N'U') IS NULL CREATE TABLE [dbo].[Announcements] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Announcements] PRIMARY KEY, [Title] NVARCHAR(200) NOT NULL DEFAULT N'', [Body] NVARCHAR(2000) NOT NULL DEFAULT N'', [Audience] NVARCHAR(40) NOT NULL DEFAULT N'all', [AuthorUserId] INT NOT NULL DEFAULT 0, [AuthorName] NVARCHAR(200) NOT NULL DEFAULT N'', [CreatedAtUtc] DATETIME2 NOT NULL, [HiddenAtUtc] DATETIME2 NULL, [HiddenByUserId] INT NULL, [HiddenByName] NVARCHAR(200) NULL);"
            ,@"IF OBJECT_ID(N'[dbo].[AnnouncementReads]', N'U') IS NULL CREATE TABLE [dbo].[AnnouncementReads] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_AnnouncementReads] PRIMARY KEY, [AnnouncementId] INT NOT NULL DEFAULT 0, [UserId] INT NOT NULL DEFAULT 0, [UserName] NVARCHAR(200) NOT NULL DEFAULT N'', [OfficeId] INT NULL, [OfficeName] NVARCHAR(200) NULL, [ReadAtUtc] DATETIME2 NOT NULL);"
            ,@"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AnnouncementReads_Ann_User') CREATE UNIQUE INDEX [IX_AnnouncementReads_Ann_User] ON [dbo].[AnnouncementReads] ([AnnouncementId], [UserId]);"
            ,@"IF OBJECT_ID(N'[dbo].[TripComments]', N'U') IS NULL CREATE TABLE [dbo].[TripComments] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_TripComments] PRIMARY KEY, [TripId] INT NOT NULL DEFAULT 0, [AuthorUserId] INT NOT NULL DEFAULT 0, [AuthorName] NVARCHAR(200) NOT NULL DEFAULT N'', [OfficeId] INT NULL, [OfficeName] NVARCHAR(200) NULL, [Body] NVARCHAR(1000) NOT NULL DEFAULT N'', [CreatedAtUtc] DATETIME2 NOT NULL, [DeletedAtUtc] DATETIME2 NULL, [DeletedByUserId] INT NULL, [DeletedByName] NVARCHAR(200) NULL);"
            ,@"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TripComments_Trip') CREATE INDEX [IX_TripComments_Trip] ON [dbo].[TripComments] ([TripId], [CreatedAtUtc]);"
            // البند ٧٩: نقاط استلام وتسليم الشحن في المدن.
            ,@"IF OBJECT_ID(N'[dbo].[ShippingPoints]', N'U') IS NULL CREATE TABLE [dbo].[ShippingPoints] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_ShippingPoints] PRIMARY KEY, [Name] NVARCHAR(200) NOT NULL DEFAULT N'', [StationId] INT NULL, [Address] NVARCHAR(300) NULL, [Phone] NVARCHAR(40) NULL, [Hours] NVARCHAR(120) NULL, [ContactName] NVARCHAR(120) NULL, [OfficeId] INT NULL, [IsActive] BIT NOT NULL DEFAULT 1, [CreatedAtUtc] DATETIME2 NOT NULL);"
            ,@"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ShippingPoints_Station') CREATE INDEX [IX_ShippingPoints_Station] ON [dbo].[ShippingPoints] ([StationId], [IsActive]);"
            // البند ٨٠: روابط دفع الحجز التليفوني.
            ,@"IF OBJECT_ID(N'[dbo].[PaymentLinks]', N'U') IS NULL CREATE TABLE [dbo].[PaymentLinks] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PaymentLinks] PRIMARY KEY, [Token] NVARCHAR(40) NOT NULL DEFAULT N'', [TicketId] INT NOT NULL DEFAULT 0, [Amount] DECIMAL(18,2) NOT NULL DEFAULT 0, [OfficeId] INT NULL, [CreatedAtUtc] DATETIME2 NOT NULL, [ExpiresAtUtc] DATETIME2 NOT NULL, [ClaimedAtUtc] DATETIME2 NULL, [ClaimNote] NVARCHAR(300) NULL, [CreatedByUserId] INT NOT NULL DEFAULT 0, [CreatedByName] NVARCHAR(200) NULL);"
            ,@"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PaymentLinks_Token') CREATE UNIQUE INDEX [IX_PaymentLinks_Token] ON [dbo].[PaymentLinks] ([Token]);"
        };
        foreach (var ddl in ddls)
        {
            try { await db.Database.ExecuteSqlRawAsync(ddl, ct); }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
    }

    private static async Task ApplySqlServerMissingColumnsAsync(CodeBusDbContext db, CancellationToken ct)
    {
        try
        {
            var actual = await CodeBus.Core.Data.SchemaGuard.MissingColumnsAsync(db, ct);
            foreach (var miss in actual)
            {
                if (miss.Column == "*") continue;   // جدول كامل غائب: EnsureCreated مسؤوله، لا نُنشئ جدولًا هنا.
                var et = db.Model.GetEntityTypes().FirstOrDefault(e =>
                    string.Equals(e.GetTableName(), miss.Table, StringComparison.OrdinalIgnoreCase));
                var prop = et?.GetProperties().FirstOrDefault(pr =>
                    string.Equals(pr.GetColumnName(), miss.Column, StringComparison.OrdinalIgnoreCase));
                if (prop is null) continue;
                var def = SqlServerColumnDefinition(prop.ClrType, prop.IsNullable);
                try
                {
                    await db.Database.ExecuteSqlRawAsync($"ALTER TABLE [{miss.Table}] ADD [{miss.Column}] {def};", ct);
                }
                catch (Exception ex)
                {
                    LastSqlServerConstraintErrors.Add($"column {miss.Table}.{miss.Column}: " + ex.GetBaseException().Message.Split('\n')[0]);
                }
            }
        }
        catch (Exception ex)
        {
            LastSqlServerConstraintErrors.Add("missing-columns scan: " + ex.GetBaseException().Message.Split('\n')[0]);
        }
    }

    private static async Task ApplySqlServerColumnUpgradesAsync(CodeBusDbContext db, CancellationToken ct)
    {
        var upgrades = new[]
        {
            // شاشة الكاميرات (أمر المالك ٣٠ ديسمبر): الأسماء والروابط في القاعدة لا في الكود.
            @"IF OBJECT_ID(N'[dbo].[Cameras]', N'U') IS NULL CREATE TABLE [dbo].[Cameras] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Cameras] PRIMARY KEY, [Name] NVARCHAR(200) NOT NULL DEFAULT N'', [Url] NVARCHAR(500) NULL, [Sort] INT NOT NULL DEFAULT 0, [IsActive] BIT NOT NULL DEFAULT 1, [CreatedAtUtc] DATETIME2 NOT NULL);",
            // كاميرات المكتب (أمر المالك ٣٠ ديسمبر): عنوان UniEase أو صفحة جهاز التسجيل.
            "IF COL_LENGTH('Offices','CamerasUrl') IS NULL ALTER TABLE [Offices] ADD [CamerasUrl] nvarchar(500) NULL;",
            // شاشة الكاميرات (أمر المالك ٣١ ديسمبر): صورة رمز UniEase المرفوعة، وعدد كاميرات الجهاز.
            "IF COL_LENGTH('Cameras','QrImage') IS NULL ALTER TABLE [Cameras] ADD [QrImage] nvarchar(120) NULL;",
            "IF COL_LENGTH('Cameras','CameraCount') IS NULL ALTER TABLE [Cameras] ADD [CameraCount] int NULL;",
            // وكيل المكتب (أمر المالك ٣١ ديسمبر): آخر صورة تصل من جهاز التسجيل ووقتها.
            "IF COL_LENGTH('Cameras','LiveImage') IS NULL ALTER TABLE [Cameras] ADD [LiveImage] nvarchar(120) NULL;",
            "IF COL_LENGTH('Cameras','LiveAtUtc') IS NULL ALTER TABLE [Cameras] ADD [LiveAtUtc] datetime2 NULL;",
            "IF COL_LENGTH('Cameras','StreamUrl') IS NULL ALTER TABLE [Cameras] ADD [StreamUrl] nvarchar(500) NULL;",
            // الحجز الإلكتروني الذاتي (قرار المالك ٣١ ديسمبر): جدول مستقل.
            @"IF OBJECT_ID(N'[dbo].[OnlineBookings]', N'U') IS NULL CREATE TABLE [dbo].[OnlineBookings] ([Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_OnlineBookings] PRIMARY KEY, [Code] nvarchar(20) NOT NULL DEFAULT N'', [TripId] int NOT NULL DEFAULT 0, [SeatNumber] int NOT NULL DEFAULT 0, [PassengerName] nvarchar(200) NOT NULL DEFAULT N'', [Phone] nvarchar(40) NOT NULL DEFAULT N'', [Amount] decimal(18,2) NOT NULL DEFAULT 0, [PaymentRef] nvarchar(120) NULL, [Status] nvarchar(30) NOT NULL DEFAULT N'awaiting_payment', [HoldId] int NULL, [CreatedAtUtc] datetime2 NOT NULL, [PaidAtUtc] datetime2 NULL, [ConfirmedAtUtc] datetime2 NULL, [ConfirmedByUserId] int NULL, [ConfirmedBy] nvarchar(200) NULL, [RejectReason] nvarchar(300) NULL, [TicketId] int NULL);",
            // علامة الطباعة (قرار المالك ٣١ ديسمبر): التذكرة تُوسم بعد خروج الورقة.
            // موجات الصعود (قرار ٣١ ديسمبر): وقت صعود كل محطة على الرحلة.
            "IF COL_LENGTH('Trips','BoardWavesJson') IS NULL ALTER TABLE [Trips] ADD [BoardWavesJson] nvarchar(max) NULL;",
            "IF COL_LENGTH('Tickets','PrintedAtUtc') IS NULL ALTER TABLE [Tickets] ADD [PrintedAtUtc] datetime2 NULL;",
            "IF COL_LENGTH('Tickets','PrintCount') IS NULL ALTER TABLE [Tickets] ADD [PrintCount] int NOT NULL CONSTRAINT [DF_Tickets_PrintCount] DEFAULT 0;",
            // رقم عملية فريد (قرار المالك ٣١ ديسمبر): منع التذكرة/الخصم المكرَّر عند ضعف النت.
            @"IF OBJECT_ID(N'[dbo].[IdempotencyKeys]', N'U') IS NULL CREATE TABLE [dbo].[IdempotencyKeys] ([Key] nvarchar(120) NOT NULL CONSTRAINT [PK_IdempotencyKeys] PRIMARY KEY, [Scope] nvarchar(40) NOT NULL, [CreatedAtUtc] datetime2 NOT NULL);",
            // الحماية (١): قفل الحساب بعد خمس محاولات فاشلة.
            "IF COL_LENGTH('Users','FailedLoginCount') IS NULL ALTER TABLE [Users] ADD [FailedLoginCount] int NOT NULL CONSTRAINT [DF_Users_FailedLoginCount] DEFAULT 0;",
            "IF COL_LENGTH('Users','LockedUntilUtc') IS NULL ALTER TABLE [Users] ADD [LockedUntilUtc] datetime2 NULL;",
            // الحماية (٢٦ ديسمبر): إلزام تغيير الكلمة التي يضعها المالك.
            "IF COL_LENGTH('Users','MustChangePassword') IS NULL ALTER TABLE [Users] ADD [MustChangePassword] bit NOT NULL CONSTRAINT [DF_Users_MustChangePassword] DEFAULT 0;",
            // قرار المالك ٢٦ ديسمبر: لا إلزام على أي حساب بتغيير كلمة مروره (المالك وحده يغيّر).
            "UPDATE [Users] SET MustChangePassword = 0 WHERE MustChangePassword = 1;",
            // بند الحماية ٤: سجل الدخولات (ملحق فقط).
            @"IF OBJECT_ID('LoginAudits','U') IS NULL
CREATE TABLE LoginAudits (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  UserId int NULL,
  UserName nvarchar(200) NOT NULL,
  AtUtc datetime2 NOT NULL,
  Ip nvarchar(64) NULL,
  Device nvarchar(400) NULL,
  Success bit NOT NULL,
  Outcome nvarchar(64) NOT NULL);",
            // «المتصلون الآن»: آخر ظهور لكل مستخدم (صف واحد يُحدَّث، بلا أسرار).
            @"IF OBJECT_ID('UserPresences','U') IS NULL
CREATE TABLE UserPresences (
  UserId int NOT NULL PRIMARY KEY,
  LoginAtUtc datetime2 NOT NULL,
  LastSeenUtc datetime2 NOT NULL,
  Device nvarchar(400) NULL,
  Ip nvarchar(64) NULL);",
            // بند ٨: تنبيهات المالك والتقرير الليلي (ملحق فقط).
            @"IF OBJECT_ID('OwnerNotifications','U') IS NULL
CREATE TABLE OwnerNotifications (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  AtUtc datetime2 NOT NULL,
  Kind nvarchar(40) NOT NULL,
  Title nvarchar(200) NOT NULL,
  Detail nvarchar(max) NOT NULL,
  Severity nvarchar(20) NOT NULL,
  ReadAtUtc datetime2 NULL);",
            // بند ٨ (وللمدير): مكتب الحدث — فارغ = عام يراه المالك فقط.
            "IF COL_LENGTH('OwnerNotifications','OfficeId') IS NULL ALTER TABLE [OwnerNotifications] ADD [OfficeId] int NULL;",
            "IF COL_LENGTH('OwnerNotifications','RefType') IS NULL ALTER TABLE [OwnerNotifications] ADD [RefType] nvarchar(20) NULL;",
            "IF COL_LENGTH('OwnerNotifications','RefId') IS NULL ALTER TABLE [OwnerNotifications] ADD [RefId] int NULL;",
            // قرار المالك: الإبطال بدل الحذف لحافلة/صيانة/تعبئة — السجل يبقى موسومًا ولا يُحذف.
            "IF COL_LENGTH('FuelLogs','VoidedAtUtc') IS NULL ALTER TABLE [FuelLogs] ADD [VoidedAtUtc] datetime2 NULL;",
            "IF COL_LENGTH('FuelLogs','VoidedByUserId') IS NULL ALTER TABLE [FuelLogs] ADD [VoidedByUserId] int NULL;",
            "IF COL_LENGTH('FuelLogs','VoidReason') IS NULL ALTER TABLE [FuelLogs] ADD [VoidReason] nvarchar(300) NULL;",
            "IF COL_LENGTH('BusMaintenances','VoidedAtUtc') IS NULL ALTER TABLE [BusMaintenances] ADD [VoidedAtUtc] datetime2 NULL;",
            "IF COL_LENGTH('BusMaintenances','VoidedByUserId') IS NULL ALTER TABLE [BusMaintenances] ADD [VoidedByUserId] int NULL;",
            "IF COL_LENGTH('BusMaintenances','VoidReason') IS NULL ALTER TABLE [BusMaintenances] ADD [VoidReason] nvarchar(300) NULL;",
            // سطور الأخطاء لبطاقة «حال النظام» (طلب المالك ٢٧ ديسمبر).
            @"IF OBJECT_ID('ErrorLogs','U') IS NULL
CREATE TABLE ErrorLogs (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  AtUtc datetime2 NOT NULL,
  UserName nvarchar(200) NULL,
  Path nvarchar(400) NOT NULL CONSTRAINT DF_ErrorLogs_Path DEFAULT '',
  Method nvarchar(10) NOT NULL CONSTRAINT DF_ErrorLogs_Method DEFAULT 'GET',
  StatusCode int NOT NULL CONSTRAINT DF_ErrorLogs_Status DEFAULT 500,
  Message nvarchar(1000) NULL);",
            // إبطال بوليصة الشحن بدل حذفها (طلب المالك ٢٧ ديسمبر).
            "IF COL_LENGTH('Shipments','VoidedAtUtc') IS NULL ALTER TABLE [Shipments] ADD [VoidedAtUtc] datetime2 NULL;",
            "IF COL_LENGTH('Shipments','VoidedByUserId') IS NULL ALTER TABLE [Shipments] ADD [VoidedByUserId] int NULL;",
            "IF COL_LENGTH('Shipments','VoidReason') IS NULL ALTER TABLE [Shipments] ADD [VoidReason] nvarchar(300) NULL;",
            // مصروفات أخرى للرحلة الخارجية (طلب المالك ٢٧ ديسمبر).
            "IF COL_LENGTH('Trips','ExtOtherCost') IS NULL ALTER TABLE [Trips] ADD [ExtOtherCost] decimal(18,2) NULL;",
            // قفل اليوم بعد التقفيل (الفكرة ٤، أمر المالك ٢٧ ديسمبر).
            @"IF OBJECT_ID('DayLocks','U') IS NULL
CREATE TABLE DayLocks (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  [Day] nvarchar(10) NOT NULL,
  LockedAtUtc datetime2 NOT NULL,
  LockedByUserId int NOT NULL DEFAULT 0,
  LockedByName nvarchar(120) NOT NULL DEFAULT '',
  UnlockedAtUtc datetime2 NULL,
  UnlockedByUserId int NULL,
  UnlockedByName nvarchar(120) NULL,
  UnlockReason nvarchar(300) NULL);",
            // وضع القراءة فقط التلقائي (البند ٣، أمر المالك ٣١ ديسمبر).
            @"IF OBJECT_ID('OfficeReadOnlys','U') IS NULL
CREATE TABLE OfficeReadOnlys (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  OfficeId int NOT NULL DEFAULT 0,
  OfficeName nvarchar(200) NOT NULL DEFAULT N'',
  [Day] nvarchar(10) NOT NULL DEFAULT N'',
  DiffAmount decimal(18,2) NOT NULL DEFAULT 0,
  Reason nvarchar(1000) NOT NULL DEFAULT N'',
  Source nvarchar(20) NOT NULL DEFAULT N'auto',
  ActivatedAtUtc datetime2 NOT NULL,
  ActivatedByUserId int NULL,
  ActivatedByName nvarchar(200) NOT NULL DEFAULT N'',
  ShiftOpenAtActivation bit NOT NULL DEFAULT 0,
  ReleasedAtUtc datetime2 NULL,
  ReleasedByUserId int NULL,
  ReleasedByName nvarchar(200) NULL,
  ReleaseReason nvarchar(300) NULL);",
            @"IF OBJECT_ID('OfficeReadOnlyChecks','U') IS NULL
CREATE TABLE OfficeReadOnlyChecks (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  OfficeId int NOT NULL DEFAULT 0,
  [Day] nvarchar(10) NOT NULL DEFAULT N'',
  DiffFirst decimal(18,2) NOT NULL DEFAULT 0,
  DiffSecond decimal(18,2) NOT NULL DEFAULT 0,
  Agreed bit NOT NULL DEFAULT 0,
  CheckedAtUtc datetime2 NOT NULL);",
            // أجهزة تتبّع eTrack (أمر المالك ٢٧ ديسمبر).
            @"IF OBJECT_ID('TrackingDevices','U') IS NULL
CREATE TABLE TrackingDevices (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  Imei nvarchar(40) NOT NULL CONSTRAINT DF_TrackingDevices_Imei DEFAULT '',
  Label nvarchar(120) NOT NULL CONSTRAINT DF_TrackingDevices_Label DEFAULT '',
  BusNumber nvarchar(40) NULL,
  VehicleId int NULL,
  IsActive bit NOT NULL CONSTRAINT DF_TrackingDevices_Active DEFAULT 1,
  LinkedAtUtc datetime2 NOT NULL CONSTRAINT DF_TrackingDevices_Linked DEFAULT SYSUTCDATETIME(),
  LinkedBy nvarchar(120) NULL,
  LastSyncUtc datetime2 NULL,
  GpsTimeUtc datetime2 NULL,
  Latitude float NULL,
  Longitude float NULL,
  SpeedKmh int NULL,
  Course int NULL,
  AccStatus int NULL,
  Battery int NULL,
  DataStatus int NULL,
  MileageM bigint NULL,
  TodayMileageM bigint NULL,
  FuelLiters nvarchar(20) NULL,
  LastError nvarchar(300) NULL,
  PortalDeviceId nvarchar(40) NULL,
  LiveStatus nvarchar(40) NULL,
  StartOdometerKm float NULL);",
            "IF COL_LENGTH('TrackingDevices','PortalDeviceId') IS NULL ALTER TABLE [TrackingDevices] ADD [PortalDeviceId] nvarchar(40) NULL;",
            "IF COL_LENGTH('TrackingDevices','LiveStatus') IS NULL ALTER TABLE [TrackingDevices] ADD [LiveStatus] nvarchar(40) NULL;",
            "IF COL_LENGTH('TrackingDevices','StartOdometerKm') IS NULL ALTER TABLE [TrackingDevices] ADD [StartOdometerKm] float NULL;",
            // مسودات الحجز (البند ١٩، أمر المالك ٢٧ ديسمبر).
            @"IF OBJECT_ID('BookingDrafts','U') IS NULL
CREATE TABLE BookingDrafts (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  UserId int NOT NULL DEFAULT 0,
  TripId int NOT NULL DEFAULT 0,
  PassengerName nvarchar(120) NOT NULL CONSTRAINT DF_BookingDrafts_Name DEFAULT '',
  PassengerPhone nvarchar(40) NULL,
  Seats nvarchar(80) NULL,
  Paid decimal(18,2) NULL,
  Note nvarchar(300) NULL,
  SavedAtUtc datetime2 NOT NULL CONSTRAINT DF_BookingDrafts_Saved DEFAULT SYSUTCDATETIME(),
  ExpiresAtUtc datetime2 NOT NULL CONSTRAINT DF_BookingDrafts_Exp DEFAULT SYSUTCDATETIME());",
            // تنبيهات الحركات الحساسة (الفكرة ٢، أمر المالك ٢٧ ديسمبر).
            @"IF OBJECT_ID('OwnerAlerts','U') IS NULL
CREATE TABLE OwnerAlerts (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  AtUtc datetime2 NOT NULL,
  Kind nvarchar(20) NOT NULL CONSTRAINT DF_OwnerAlerts_Kind DEFAULT 'discount',
  Title nvarchar(200) NOT NULL CONSTRAINT DF_OwnerAlerts_Title DEFAULT '',
  Detail nvarchar(500) NOT NULL CONSTRAINT DF_OwnerAlerts_Detail DEFAULT '',
  RefType nvarchar(40) NULL,
  RefId nvarchar(60) NULL,
  ActorName nvarchar(120) NOT NULL CONSTRAINT DF_OwnerAlerts_Actor DEFAULT '',
  IsRead bit NOT NULL CONSTRAINT DF_OwnerAlerts_Read DEFAULT 0);",
            // قوالب الخط (طلب main ٢٧ ديسمبر): جدول جديد لقاعدة الحيّة — EnsureCreated لا يضيفه لقاعدة قائمة.
            @"IF OBJECT_ID('LineTemplates','U') IS NULL
CREATE TABLE LineTemplates (
  Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  Name nvarchar(200) NOT NULL,
  OriginCity nvarchar(120) NOT NULL,
  DestinationCity nvarchar(120) NOT NULL,
  DepartureTime nvarchar(5) NOT NULL,
  TicketPrice decimal(18,2) NOT NULL CONSTRAINT DF_LineTemplates_Price DEFAULT 0,
  OfficeId int NULL,
  IsActive bit NOT NULL CONSTRAINT DF_LineTemplates_Active DEFAULT 1,
  CreatedAtUtc datetime2 NOT NULL,
  CreatedByUserId int NOT NULL CONSTRAINT DF_LineTemplates_By DEFAULT 0,
  VoidedAtUtc datetime2 NULL,
  VoidedByUserId int NULL,
  VoidReason nvarchar(300) NULL);",
        };
        foreach (var sql in upgrades)
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync(sql, ct);
            }
            catch (Exception ex) { if (!Benign(ex)) throw; }
        }
    }

    private static async Task SeedBaselineAsync(CodeBusDbContext db, CancellationToken ct)
    {
        var existing = await db.Accounts.Select(a => a.Code).ToListAsync(ct);
        var have = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var missing = CodeBus.Core.Services.AccountService.Seed
            .Where(a => !have.Contains(a.Code))
            .Select(a => new CodeBus.Core.Domain.Account
            {
                Code = a.Code, Name = a.Name, Type = a.Type, Nature = a.Nature,
                IsActive = true, CreatedAtUtc = DateTime.UtcNow
            })
            .ToList();
        if (missing.Count > 0)
        {
            db.Accounts.AddRange(missing);
            await db.SaveChangesAsync(ct);
            Console.WriteLine($"[schema-guard] بُذر {missing.Count} حسابًا في دليل الحسابات.");
        }
    }


    /// <summary>قيود SQL Server بصيغة المحرك نفسه (فهرس مفلتر + CHECK حقيقية) — تُطبَّق مرة عند الإنشاء.</summary>
    /// <summary>آخر أخطاء تطبيق قيود SQL Server — تُقرأ من صفحة الفحص لبيان سبب أي فشل.</summary>
    public static readonly List<string> LastSqlServerConstraintErrors = new();

    private static async Task ApplySqlServerConstraintsAsync(CodeBusDbContext db, CancellationToken ct)
    {
        // كانت فارغة، فكانت القيود على قاعدة الحيّة قد أُنشئت يدويًا عبر /DbProbe/Setup ولا شيء يعيدها
        // عند استعادة أو نقل استضافة (تقرير المدقّق ٢٦ ديسمبر). كل أمر بفحص وجود مسبق، وأي خطأ يُسجَّل ولا يُسقط الإقلاع.
        LastSqlServerConstraintErrors.Clear();

        async Task<int> CountAsync(string sql)
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var v = await cmd.ExecuteScalarAsync(ct);
            return v is null or System.DBNull ? 0 : Convert.ToInt32(v);
        }

        try
        {
            // ١) فهرس فريد مفلتر: لا تذكرتان ساريتان على نفس المقعد في نفس الرحلة.
            if (await CountAsync("SELECT COUNT(*) FROM sys.indexes WHERE name = 'UX_Tickets_Trip_Seat_Active_Segment'") == 0)
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE UNIQUE INDEX UX_Tickets_Trip_Seat_Active_Segment ON [Tickets]([TripId],[SeatNumber],[BoardStationId],[AlightStationId]) WHERE [Status] = 1;", ct);
            }
        }
        catch (Exception ex)
        {
            LastSqlServerConstraintErrors.Add("index: " + ex.GetBaseException().Message.Split('\n')[0]);
        }

        // ٢) و٣) قيدان حقيقيان: مبلغ خزينة موجب، وسطر قيد بطرف واحد.
        var checks = new (string Name, string Ddl)[]
        {
            ("CK_Treasury_Amount_Positive",
             "ALTER TABLE [TreasuryTransactions] ADD CONSTRAINT CK_Treasury_Amount_Positive CHECK ([Amount] > 0);"),
            ("CK_JournalLine_One_Side",
             "ALTER TABLE [JournalLines] ADD CONSTRAINT CK_JournalLine_One_Side CHECK (([Debit] >= 0 AND [Credit] >= 0) AND (([Debit] > 0 AND [Credit] = 0) OR ([Credit] > 0 AND [Debit] = 0)));")
        };
        foreach (var (name, ddl) in checks)
        {
            try
            {
                if (await CountAsync($"SELECT COUNT(*) FROM sys.check_constraints WHERE name = '{name}'") > 0) continue;
                await db.Database.ExecuteSqlRawAsync(ddl, ct);
            }
            catch (Exception ex)
            {
                LastSqlServerConstraintErrors.Add(name + ": " + ex.GetBaseException().Message.Split('\n')[0]);
            }
        }

        // ٤) القيود التي أُنشئت بلا تحقق من البيانات القديمة تُفحص الآن WITH CHECK (بلا إسقاط).
        foreach (var (name, _) in checks)
        {
            try
            {
                if (await CountAsync($"SELECT COUNT(*) FROM sys.check_constraints WHERE name = '{name}' AND is_not_trusted = 1") > 0)
                    await db.Database.ExecuteSqlRawAsync($"ALTER TABLE [{(name == "CK_Treasury_Amount_Positive" ? "TreasuryTransactions" : "JournalLines")}] WITH CHECK CHECK CONSTRAINT [{name}];", ct);
            }
            catch (Exception ex)
            {
                LastSqlServerConstraintErrors.Add("trust " + name + ": " + ex.GetBaseException().Message.Split('\n')[0]);
            }
        }
    }


    /// <summary>قاعدة مقفولة (حادثة انقطاع ٢:٥٦ م): خطأ ترحيل حقيقي لا يُبتلع — يُرمى ويوقف التشغيل.
    /// تُستثنى فقط أخطاء «موجود بالفعل» لأن الترقيات تُعاد بأمان عند كل تشغيل.</summary>
    internal static bool Benign(Exception ex)
    {
        var m = (ex.GetBaseException().Message ?? "").ToLowerInvariant();
        return m.Contains("already exists") || m.Contains("duplicate column") || m.Contains("duplicate key")
               || m.Contains("already an object named");
    }

    /// <summary>
    /// تعريف جدولَي منظومة الصيانة (الإطارات والوقائية) في مكان واحد لكل مزوّد.
    /// يُنادى في بداية التهيئة، وتناديه الخدمتان عند أول استخدام، فلا يتكرر سقوط «Invalid object name» (عطب ٢٨ ديسمبر).
    /// إنشاء جدول فقط: لا كتابة ولا تعديل لأي بيانات.
    /// </summary>
    public static async Task EnsureFleetMaintenanceTablesAsync(CodeBusDbContext db, CancellationToken ct = default)
    {
        var sqlServer = db.Database.IsSqlServer();

        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('Tires','U') IS NULL
CREATE TABLE Tires (
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Tires PRIMARY KEY,
  BusId int NOT NULL, OfficeId int NOT NULL,
  SerialNumber nvarchar(80) NOT NULL, Position nvarchar(40) NOT NULL,
  Brand nvarchar(80) NULL, Size nvarchar(40) NULL,
  InstalledAtUtc datetime2 NOT NULL, InstalledKm int NOT NULL CONSTRAINT DF_Tires_Km DEFAULT 0,
  TreadDepthMm decimal(5,2) NULL, TreadCheckedAtUtc datetime2 NULL,
  IsActive bit NOT NULL CONSTRAINT DF_Tires_Active DEFAULT 1,
  RemovedAtUtc datetime2 NULL, RemovedKm int NULL, RemovedReason nvarchar(200) NULL,
  Note nvarchar(300) NULL,
  CreatedAtUtc datetime2 NOT NULL CONSTRAINT DF_Tires_Created DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(120) NOT NULL CONSTRAINT DF_Tires_By DEFAULT '');"
            : @"CREATE TABLE IF NOT EXISTS ""Tires"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_Tires"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL,
  ""SerialNumber"" TEXT NOT NULL, ""Position"" TEXT NOT NULL, ""Brand"" TEXT NULL, ""Size"" TEXT NULL,
  ""InstalledAtUtc"" TEXT NOT NULL, ""InstalledKm"" INTEGER NOT NULL DEFAULT 0,
  ""TreadDepthMm"" TEXT NULL, ""TreadCheckedAtUtc"" TEXT NULL,
  ""IsActive"" INTEGER NOT NULL DEFAULT 1,
  ""RemovedAtUtc"" TEXT NULL, ""RemovedKm"" INTEGER NULL, ""RemovedReason"" TEXT NULL, ""Note"" TEXT NULL,
  ""CreatedAtUtc"" TEXT NOT NULL, ""CreatedBy"" TEXT NOT NULL DEFAULT '');", ct);

        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [ReportedByDriverId] int NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"ReportedByDriverId\" INTEGER NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [HiddenAtUtc] datetime2 NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"HiddenAtUtc\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [HiddenBy] nvarchar(120) NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"HiddenBy\" TEXT NULL;", ct);

        // الدفعة ج: أعمدة «تم الإصلاح» من جوال الميكانيكي (ملاحظة + صورة + وقت + مَن).
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [RepairNote] nvarchar(max) NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"RepairNote\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [RepairMediaPath] nvarchar(300) NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"RepairMediaPath\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [RepairedAtUtc] datetime2 NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"RepairedAtUtc\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [MaintenanceTickets] ADD [RepairedByName] nvarchar(120) NULL;"
            : "ALTER TABLE \"MaintenanceTickets\" ADD COLUMN \"RepairedByName\" TEXT NULL;", ct);

        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('PetroAppStates','U') IS NULL CREATE TABLE [PetroAppStates] (
  [Id] int NOT NULL CONSTRAINT [PK_PetroAppStates] PRIMARY KEY,
  [LastSuccessUtc] datetime2 NULL, [LastRead] int NOT NULL DEFAULT 0, [LastNew] int NOT NULL DEFAULT 0,
  [LastDuplicate] int NOT NULL DEFAULT 0, [LastErrorUtc] datetime2 NULL, [LastError] nvarchar(500) NULL,
  [Halted] bit NOT NULL DEFAULT 0, [HaltedReason] nvarchar(300) NULL, [HaltedAtUtc] datetime2 NULL,
  [SessionOk] bit NOT NULL DEFAULT 0);"
            : @"CREATE TABLE IF NOT EXISTS ""PetroAppStates"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PetroAppStates"" PRIMARY KEY,
  ""LastSuccessUtc"" TEXT NULL, ""LastRead"" INTEGER NOT NULL DEFAULT 0, ""LastNew"" INTEGER NOT NULL DEFAULT 0,
  ""LastDuplicate"" INTEGER NOT NULL DEFAULT 0, ""LastErrorUtc"" TEXT NULL, ""LastError"" TEXT NULL,
  ""Halted"" INTEGER NOT NULL DEFAULT 0, ""HaltedReason"" TEXT NULL, ""HaltedAtUtc"" TEXT NULL,
  ""SessionOk"" INTEGER NOT NULL DEFAULT 0);", ct);
        // بتروآب: تعبئات السوّار كما وصلت + سجل الدفعات (منع التكرار برقم الفاتورة بفهرس فريد).
        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('PetroAppFills','U') IS NULL CREATE TABLE [PetroAppFills] (
  [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PetroAppFills] PRIMARY KEY,
  [InvoiceNumber] nvarchar(60) NOT NULL, [Branch] nvarchar(120) NULL, [PlateNumber] nvarchar(40) NULL,
  [InternalNumber] nvarchar(60) NULL, [TripNumber] nvarchar(60) NULL, [FuelType] nvarchar(60) NULL,
  [PricePerLitre] decimal(18,2) NOT NULL DEFAULT 0, [Litres] decimal(18,2) NOT NULL DEFAULT 0,
  [Cost] decimal(18,2) NOT NULL DEFAULT 0, [KmPerLitre] decimal(18,2) NULL,
  [ConsumptionPer100] decimal(18,2) NULL, [ServiceFee] decimal(18,2) NOT NULL DEFAULT 0,
  [DriverName] nvarchar(120) NULL, [MeterImageUrl] nvarchar(400) NULL, [AtUtc] datetime2 NOT NULL,
  [BusId] int NULL, [OfficeId] int NULL, [FuelLogId] int NULL, [ImportedAtUtc] datetime2 NOT NULL,
  [ImportedBy] nvarchar(120) NOT NULL DEFAULT '', [BatchId] nvarchar(40) NULL,
  [ExcludedAtUtc] datetime2 NULL, [ExcludedByUserId] int NULL, [ExcludedReason] nvarchar(200) NULL);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_PetroAppFills_Invoice' AND object_id=OBJECT_ID('PetroAppFills'))
  CREATE UNIQUE INDEX [IX_PetroAppFills_Invoice] ON [PetroAppFills] ([InvoiceNumber]);"
            : @"CREATE TABLE IF NOT EXISTS ""PetroAppFills"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PetroAppFills"" PRIMARY KEY AUTOINCREMENT,
  ""InvoiceNumber"" TEXT NOT NULL, ""Branch"" TEXT NULL, ""PlateNumber"" TEXT NULL,
  ""InternalNumber"" TEXT NULL, ""TripNumber"" TEXT NULL, ""FuelType"" TEXT NULL,
  ""PricePerLitre"" TEXT NOT NULL DEFAULT '0', ""Litres"" TEXT NOT NULL DEFAULT '0',
  ""Cost"" TEXT NOT NULL DEFAULT '0', ""KmPerLitre"" TEXT NULL,
  ""ConsumptionPer100"" TEXT NULL, ""ServiceFee"" TEXT NOT NULL DEFAULT '0',
  ""DriverName"" TEXT NULL, ""MeterImageUrl"" TEXT NULL, ""AtUtc"" TEXT NOT NULL,
  ""BusId"" INTEGER NULL, ""OfficeId"" INTEGER NULL, ""FuelLogId"" INTEGER NULL,
  ""ImportedAtUtc"" TEXT NOT NULL, ""ImportedBy"" TEXT NOT NULL DEFAULT '', ""BatchId"" TEXT NULL,
  ""ExcludedAtUtc"" TEXT NULL, ""ExcludedByUserId"" INTEGER NULL, ""ExcludedReason"" TEXT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PetroAppFills_Invoice"" ON ""PetroAppFills"" (""InvoiceNumber"");", ct);
        // البند ١٢ (أمر المالك ٣٠ ديسمبر): تاريخ حالات الشحنة — إضافة فقط، لا يمسّ أي شحنة قائمة.
        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('ShipmentStatusLogs','U') IS NULL CREATE TABLE [ShipmentStatusLogs] (
  [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_ShipmentStatusLogs] PRIMARY KEY,
  [ShipmentId] int NOT NULL, [Status] nvarchar(24) NOT NULL, [AtUtc] datetime2 NOT NULL,
  [ByUser] nvarchar(120) NOT NULL DEFAULT '', [Note] nvarchar(256) NULL);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_ShipmentStatusLogs_Shipment' AND object_id=OBJECT_ID('ShipmentStatusLogs'))
  CREATE INDEX [IX_ShipmentStatusLogs_Shipment] ON [ShipmentStatusLogs] ([ShipmentId],[AtUtc]);"
            : @"CREATE TABLE IF NOT EXISTS ""ShipmentStatusLogs"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_ShipmentStatusLogs"" PRIMARY KEY AUTOINCREMENT,
  ""ShipmentId"" INTEGER NOT NULL, ""Status"" TEXT NOT NULL, ""AtUtc"" TEXT NOT NULL,
  ""ByUser"" TEXT NOT NULL DEFAULT '', ""Note"" TEXT NULL);
CREATE INDEX IF NOT EXISTS ""IX_ShipmentStatusLogs_Shipment"" ON ""ShipmentStatusLogs"" (""ShipmentId"",""AtUtc"");", ct);
        // البند ١٥ (أمر المالك ٣٠ ديسمبر): محفظة الوكيل — إضافة فقط، ولا تمسّ أي حركة قائمة.
        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('AgentWalletEntries','U') IS NULL CREATE TABLE [AgentWalletEntries] (
  [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_AgentWalletEntries] PRIMARY KEY,
  [AgentId] int NOT NULL, [Kind] nvarchar(16) NOT NULL, [Direction] int NOT NULL DEFAULT 1,
  [Amount] decimal(18,2) NOT NULL DEFAULT 0, [AtUtc] datetime2 NOT NULL,
  [Reference] nvarchar(60) NULL, [Note] nvarchar(256) NULL, [ByUser] nvarchar(120) NOT NULL DEFAULT '',
  [OfficeId] int NULL, [TreasuryTransactionId] int NULL);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_AgentWallet_Agent' AND object_id=OBJECT_ID('AgentWalletEntries'))
  CREATE INDEX [IX_AgentWallet_Agent] ON [AgentWalletEntries] ([AgentId],[AtUtc]);"
            : @"CREATE TABLE IF NOT EXISTS ""AgentWalletEntries"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_AgentWalletEntries"" PRIMARY KEY AUTOINCREMENT,
  ""AgentId"" INTEGER NOT NULL, ""Kind"" TEXT NOT NULL, ""Direction"" INTEGER NOT NULL DEFAULT 1,
  ""Amount"" TEXT NOT NULL DEFAULT '0', ""AtUtc"" TEXT NOT NULL,
  ""Reference"" TEXT NULL, ""Note"" TEXT NULL, ""ByUser"" TEXT NOT NULL DEFAULT '',
  ""OfficeId"" INTEGER NULL, ""TreasuryTransactionId"" INTEGER NULL);
CREATE INDEX IF NOT EXISTS ""IX_AgentWallet_Agent"" ON ""AgentWalletEntries"" (""AgentId"",""AtUtc"");", ct);
        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('PetroAppBatches','U') IS NULL CREATE TABLE [PetroAppBatches] (
  [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PetroAppBatches] PRIMARY KEY,
  [BatchKey] nvarchar(40) NOT NULL, [AtUtc] datetime2 NOT NULL, [RequestedBy] nvarchar(120) NOT NULL DEFAULT '',
  [Read] int NOT NULL DEFAULT 0, [New] int NOT NULL DEFAULT 0, [Duplicate] int NOT NULL DEFAULT 0,
  [Unmapped] int NOT NULL DEFAULT 0, [Note] nvarchar(500) NULL);"
            : @"CREATE TABLE IF NOT EXISTS ""PetroAppBatches"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PetroAppBatches"" PRIMARY KEY AUTOINCREMENT,
  ""BatchKey"" TEXT NOT NULL, ""AtUtc"" TEXT NOT NULL, ""RequestedBy"" TEXT NOT NULL DEFAULT '',
  ""Read"" INTEGER NOT NULL DEFAULT 0, ""New"" INTEGER NOT NULL DEFAULT 0,
  ""Duplicate"" INTEGER NOT NULL DEFAULT 0, ""Unmapped"" INTEGER NOT NULL DEFAULT 0, ""Note"" TEXT NULL);", ct);

        // الدفعة هـ: جدول أسعار الموردين (لا يُحذف سطر، يُحدَّث سعره).
        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('PartSupplierPrices') IS NULL CREATE TABLE [PartSupplierPrices] (
  [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PartSupplierPrices] PRIMARY KEY,
  [PartId] int NOT NULL, [SupplierName] nvarchar(160) NOT NULL,
  [UnitPrice] decimal(18,2) NOT NULL DEFAULT 0, [UpdatedAtUtc] datetime2 NOT NULL,
  [UpdatedBy] nvarchar(120) NOT NULL DEFAULT '', [Note] nvarchar(300) NULL);"
            : @"CREATE TABLE IF NOT EXISTS ""PartSupplierPrices"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PartSupplierPrices"" PRIMARY KEY AUTOINCREMENT,
  ""PartId"" INTEGER NOT NULL, ""SupplierName"" TEXT NOT NULL,
  ""UnitPrice"" TEXT NOT NULL DEFAULT '0', ""UpdatedAtUtc"" TEXT NOT NULL,
  ""UpdatedBy"" TEXT NOT NULL DEFAULT '', ""Note"" TEXT NULL);", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [Expenses] ADD [DriverId] int NULL;"
            : "ALTER TABLE \"Expenses\" ADD COLUMN \"DriverId\" INTEGER NULL;", ct);
        await TryAsync(db, sqlServer
            ? "ALTER TABLE [Expenses] ADD [Workshop] nvarchar(160) NULL;"
            : "ALTER TABLE \"Expenses\" ADD COLUMN \"Workshop\" TEXT NULL;", ct);

        await TryAsync(db, sqlServer
            ? "ALTER TABLE [PreTripChecks] ADD [PhotoPath] nvarchar(260) NULL;"
            : "ALTER TABLE \"PreTripChecks\" ADD COLUMN \"PhotoPath\" TEXT NULL;", ct);

        // أمر المالك ٢٨ ديسمبر: سبب الخصم على التذكرة (إلزامي عند أي خصم).
        await TryAsync(db, sqlServer
            ? "IF COL_LENGTH('Tickets','DiscountReason') IS NULL ALTER TABLE [Tickets] ADD [DiscountReason] nvarchar(120) NULL;"
            : "ALTER TABLE \"Tickets\" ADD COLUMN \"DiscountReason\" TEXT NULL;", ct);

        // أمر المالك ٢٨ ديسمبر: توقيع من فحص + صورة لكل بند من البنود الخمسة المصوّرة.
        await TryAsync(db, sqlServer
            ? "IF COL_LENGTH('PreTripChecks','SignaturePath') IS NULL ALTER TABLE [PreTripChecks] ADD [SignaturePath] nvarchar(260) NULL;"
            : "ALTER TABLE \"PreTripChecks\" ADD COLUMN \"SignaturePath\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "IF COL_LENGTH('PreTripChecks','SignedAtUtc') IS NULL ALTER TABLE [PreTripChecks] ADD [SignedAtUtc] datetime2 NULL;"
            : "ALTER TABLE \"PreTripChecks\" ADD COLUMN \"SignedAtUtc\" TEXT NULL;", ct);
        await TryAsync(db, sqlServer
            ? "IF COL_LENGTH('PreTripCheckItems','PhotoPath') IS NULL ALTER TABLE [PreTripCheckItems] ADD [PhotoPath] nvarchar(260) NULL;"
            : "ALTER TABLE \"PreTripCheckItems\" ADD COLUMN \"PhotoPath\" TEXT NULL;", ct);

        await TryAsync(db, sqlServer
            ? "ALTER TABLE [Tires] ADD [PurchasePrice] decimal(18,2) NULL;"
            : "ALTER TABLE \"Tires\" ADD COLUMN \"PurchasePrice\" TEXT NULL;", ct);

        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('TrackingPositions','U') IS NULL
CREATE TABLE TrackingPositions (
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TrackingPositions PRIMARY KEY,
  DeviceId int NOT NULL, AtUtc datetime2 NOT NULL,
  Lat float NOT NULL, Lon float NOT NULL, SpeedKmh int NULL);"
            : @"CREATE TABLE IF NOT EXISTS ""TrackingPositions"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_TrackingPositions"" PRIMARY KEY AUTOINCREMENT,
  ""DeviceId"" INTEGER NOT NULL, ""AtUtc"" TEXT NOT NULL,
  ""Lat"" REAL NOT NULL, ""Lon"" REAL NOT NULL, ""SpeedKmh"" INTEGER NULL);", ct);

        await TryAsync(db, sqlServer
            ? @"IF OBJECT_ID('PreventivePlans','U') IS NULL
CREATE TABLE PreventivePlans (
  Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_PreventivePlans PRIMARY KEY,
  BusId int NOT NULL, OfficeId int NOT NULL,
  ItemType nvarchar(60) NOT NULL,
  KmInterval int NOT NULL CONSTRAINT DF_Prev_Km DEFAULT 0,
  DaysInterval int NOT NULL CONSTRAINT DF_Prev_Days DEFAULT 0,
  LastDoneAtUtc datetime2 NULL, LastDoneKm int NULL,
  IsActive bit NOT NULL CONSTRAINT DF_Prev_Active DEFAULT 1,
  CreatedAtUtc datetime2 NOT NULL CONSTRAINT DF_Prev_Created DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(120) NOT NULL CONSTRAINT DF_Prev_By DEFAULT '');"
            : @"CREATE TABLE IF NOT EXISTS ""PreventivePlans"" (
  ""Id"" INTEGER NOT NULL CONSTRAINT ""PK_PreventivePlans"" PRIMARY KEY AUTOINCREMENT,
  ""BusId"" INTEGER NOT NULL, ""OfficeId"" INTEGER NOT NULL, ""ItemType"" TEXT NOT NULL,
  ""KmInterval"" INTEGER NOT NULL DEFAULT 0, ""DaysInterval"" INTEGER NOT NULL DEFAULT 0,
  ""LastDoneAtUtc"" TEXT NULL, ""LastDoneKm"" INTEGER NULL,
  ""IsActive"" INTEGER NOT NULL DEFAULT 1, ""CreatedAtUtc"" TEXT NOT NULL,
  ""CreatedBy"" TEXT NOT NULL DEFAULT '');", ct);
    }

    private static async Task TryAsync(CodeBusDbContext db, string sql, CancellationToken ct)
    {
        try { await db.Database.ExecuteSqlRawAsync(sql, ct); }
        catch (Exception ex) { if (!Benign(ex)) throw; }
    }
}

