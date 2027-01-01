using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قواعد مقفولة اتفق عليها المالك في رحلة ٢٦ ديسمبر ٢٠٢٦.
/// كل اختبار هنا يحرس قاعدة واحدة؛ وكسرها يجب أن يمنع النشر.
/// </summary>
public class LockedRulesTests
{
    private static string Repo(string rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CodeBus.Web"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, rel));
    }

    [Fact(DisplayName = "قاعدة مقفولة: خط الهوية Cairo أول خط في body والعناوين والجداول والأزرار والحقول")]
    public void Rule_Cairo_Is_First_Font()
    {
        var css = Repo(Path.Combine("src", "CodeBus.Web", "wwwroot", "css", "site.css"));
        Assert.Contains("font-family:Cairo,", css);
        Assert.Contains("body,h1,h2,h3,h4,h5,h6", css);
        Assert.Contains("button,input,select,textarea,table,a,.btn", css);
    }

    [Fact(DisplayName = "قاعدة مقفولة: إلغاء الرحلة يبقيها في السجل، والإرجاع يعيدها مفتوحة بتذاكرها")]
    public async Task Rule_Cancelled_Trip_Can_Be_Reopened()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LK", Name = "مكتب القفل", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerLK", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerLK", Role.Owner, "اختبار", office.Id);
        var trip = new Trip
        {
            OfficeId = office.Id, Code = "LK-1", LineName = "خط القفل", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "1", DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), Status = TripStatus.Scheduled,
            SeatCapacity = 20, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-LK-1", TripId = trip.Id, OfficeId = office.Id, SeatNumber = 1, PassengerName = "راكب",
            PassengerPhone = "01000000001", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued,
            IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id
        });
        await db.SaveChangesAsync();
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));

        Assert.True((await trips.ChangeStatusAsync(actor, trip.Id, TripStatus.Cancelled)).Succeeded);
        Assert.Equal(1, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued));
        Assert.True((await trips.ReopenTripAsync(actor, trip.Id, "اختبار القاعدة")).Succeeded);
        db.ChangeTracker.Clear();
        Assert.Equal(TripStatus.Scheduled, (await db.Trips.AsNoTracking().FirstAsync(t => t.Id == trip.Id)).Status);
        Assert.Equal(1, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id && t.Status == TicketStatus.Issued));
    }

    [Fact(DisplayName = "قاعدة مقفولة: حذف الرحلة الملغاة يُرفض إن عليها تذكرة سارية، ويُحذف القيد معها إن لم تكن")]
    public async Task Rule_Purge_Respects_Active_Tickets()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LP", Name = "مكتب الحذف", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerLP", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerLP", Role.Owner, "اختبار", office.Id);
        var trip = new Trip
        {
            OfficeId = office.Id, Code = "LP-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "2", DepartureAtUtc = fx.Clock.UtcNow.AddHours(1), Status = TripStatus.Cancelled,
            SeatCapacity = 10, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket
        {
            TicketNumber = "T-LP-1", TripId = trip.Id, OfficeId = office.Id, SeatNumber = 1, PassengerName = "سارية",
            PassengerPhone = "01000000002", Price = 100m, PaidAmount = 100m, Status = TicketStatus.Issued,
            IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id
        });
        await db.SaveChangesAsync();
        var trips = new TripService(db, fx.Clock, new AuditService(db, fx.Clock));
        var res = await trips.PurgeCancelledAsync(actor);
        Assert.True(res.Succeeded, res.Error);
        Assert.Equal(0, res.Value.Deleted);
        Assert.Equal(1, await db.Trips.AsNoTracking().CountAsync(t => t.Id == trip.Id));
    }

    [Fact(DisplayName = "قاعدة مقفولة: حجز بلا اتصال تعارض مقعده يُحفظ معلّقًا للمراجعة ولا يُلغي حجز غيره")]
    public async Task Rule_Offline_Conflict_Goes_Pending_Review()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LO", Name = "مكتب بلا اتصال", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerkLO", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(clerk); await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "clerkLO", Role.BookingClerk, "اختبار", office.Id);
        var trip = new Trip
        {
            OfficeId = office.Id, Code = "LO-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "3", DepartureAtUtc = fx.Clock.UtcNow.AddHours(3), Status = TripStatus.Scheduled,
            SeatCapacity = 10, TicketPrice = 100m, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var queue = new OfflineQueueService(db, new BookingService(db, fx.Clock, audit), audit, fx.Clock);

        var first = await queue.SyncAsync(actor, new[] { new OfflineTicket { ClientId = "A", TripId = trip.Id, SeatNumber = 4, PassengerName = "أول", PassengerPhone = "01000000003", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow.AddMinutes(-10) } });
        var second = await queue.SyncAsync(actor, new[] { new OfflineTicket { ClientId = "B", TripId = trip.Id, SeatNumber = 4, PassengerName = "ثاني", PassengerPhone = "01000000004", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow.AddMinutes(-5) } });

        Assert.Equal(OfflineQueueService.Issued, first[0].Status);
        Assert.Equal(OfflineQueueService.Pending, second[0].Status);
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Tickets.AsNoTracking().CountAsync(t => t.Status == TicketStatus.Issued));
        Assert.Equal(1, await db.Tickets.AsNoTracking().CountAsync(t => t.Status == TicketStatus.PendingReview));
    }

    [Fact(DisplayName = "قاعدة مقفولة: لا حجز بلا اتصال على مقاعد مكتب آخر")]
    public async Task Rule_Offline_Blocks_Other_Office()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var mine = new Office { Code = "L1", Name = "مكتبي", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var other = new Office { Code = "L2", Name = "مكتب آخر", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.AddRange(mine, other); await db.SaveChangesAsync();
        var clerk = new AppUser { UserName = "clerkL1", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = mine.Id };
        db.Users.Add(clerk); await db.SaveChangesAsync();
        var actor = new Actor(clerk.Id, "clerkL1", Role.BookingClerk, "اختبار", mine.Id);
        var trip = new Trip
        {
            OfficeId = other.Id, Code = "L2-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "4", DepartureAtUtc = fx.Clock.UtcNow.AddHours(2), Status = TripStatus.Scheduled,
            SeatCapacity = 10, TicketPrice = 100m, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var audit = new AuditService(db, fx.Clock);
        var queue = new OfflineQueueService(db, new BookingService(db, fx.Clock, audit), audit, fx.Clock);
        var res = await queue.SyncAsync(actor, new[] { new OfflineTicket { ClientId = "X", TripId = trip.Id, SeatNumber = 1, PassengerName = "راكب", PassengerPhone = "01000000005", PaidAmount = 100m, IssuedAtUtc = fx.Clock.UtcNow } });
        Assert.Equal(OfflineQueueService.Rejected, res[0].Status);
        Assert.Contains("خارج نطاق مكتبك", res[0].Message);
        Assert.Equal(0, await db.Tickets.AsNoTracking().CountAsync(t => t.TripId == trip.Id));
    }

    [Fact(DisplayName = "قاعدة مقفولة: مقاسات الطباعة الأربعة موجودة وملف PDF يحترم A4 و٨٠ مم")]
    public void Rule_Print_Sizes_Exist()
    {
        var pdf = Repo(Path.Combine("src", "CodeBus.Web", "Pdf", "CodeBusPdf.cs"));
        Assert.Contains("PageSizes.A4", pdf);
        Assert.Contains("new PageSize(80, 110, Unit.Millimetre)", pdf);
        var view = Repo(Path.Combine("src", "CodeBus.Web", "Views", "Tickets", "View.cshtml"));
        foreach (var size in new[] { "a4", "80", "58", "50" })
            Assert.Contains("asp-route-size=\"" + size + "\"", view);
    }

    [Fact(DisplayName = "قاعدة مقفولة: الموظف لا يصل إلى مكتب آخر — النطاق محفوظ")]
    public void Rule_Employee_Scope_Is_Limited()
    {
        var clerk = new Actor(5, "clerk", Role.BookingClerk, "اختبار", 2);
        Assert.True(clerk.CanAccessOffice(2));
        Assert.False(clerk.CanAccessOffice(3));
        var owner = new Actor(1, "owner", Role.Owner, "اختبار", null);
        Assert.True(owner.CanAccessOffice(3));
    }

    [Fact(DisplayName = "قاعدة مقفولة: زر إعادة تفعيل الرحلة الملغاة موجود في صفحة الرحلة")]
    public void Rule_Reopen_Button_Exists()
    {
        var details = Repo(Path.Combine("src", "CodeBus.Web", "Views", "Trips", "Details.cshtml"));
        Assert.Contains("asp-action=\"Reopen\"", details);
        Assert.Contains("إعادة تفعيل", details);
        Assert.Contains("إلغاء الرحلة", details);
    }

    [Fact(DisplayName = "قاعدة مقفولة: القيد غير المتوازن مرفوض — القيد المزدوج لا يُكسر")]
    public async Task Rule_Unbalanced_Entry_Is_Rejected()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "LB", Name = "مكتب القيد", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerLB", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerLB", Role.Owner, "اختبار", office.Id);
        var accounting = new AccountingService(db, fx.Clock, new AuditService(db, fx.Clock), new SettingsService(db));

        var bad = await accounting.AddEntryAsync(actor, "2026-12-26", "قيد غير متوازن",
            new List<(string, decimal, decimal, string?)> { ("1010", 100m, 0m, null), ("4010", 0m, 50m, null) });
        Assert.False(bad.Succeeded);

        var good = await accounting.AddEntryAsync(actor, "2026-12-26", "قيد متوازن",
            new List<(string, decimal, decimal, string?)> { ("1010", 100m, 0m, null), ("4010", 0m, 100m, null) });
        Assert.True(good.Succeeded, good.Error);
        var lines = await db.JournalLines.AsNoTracking().ToListAsync();
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact(DisplayName = "قاعدة مقفولة: زر تأكيد الحجز يعمل بلا اتصال ويحفظ في الطابور المحلي — ولا يُعطَّل")]
    public void Rule_Sale_Button_Stays_Enabled_Offline()
    {
        var js = Repo(Path.Combine("src", "CodeBus.Web", "wwwroot", "js", "site.js"));
        Assert.Contains("codebusOffline", js);
        Assert.Contains("indexedDB.open", js);
        Assert.Contains("if (f.id === 'tmForm')", js);          // الحجز يُحفظ لا يُمنع
        Assert.DoesNotContain("لا يمكن إصدار تذكرة أو حفظ قبل عودة الشبكة", js);
        Assert.Contains("/Offline/Sync", js);
    }

    [Fact(DisplayName = "قاعدة مقفولة: لافتة الانقطاع تقول الحقيقة — الحجز جائز والمزامنة تلقائية")]
    public void Rule_Offline_Banner_Text()
    {
        var layout = Repo(Path.Combine("src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml"));
        Assert.Contains("يمكنك الحجز على مقاعد مكتبك", layout);
        Assert.Contains("ستُزامن تلقائيًا عند عودة الشبكة", layout);
        Assert.DoesNotContain("البيع متوقف حتى يعود", layout);
        Assert.Contains("netQueueCount", layout);
    }

    [Fact(DisplayName = "قاعدة مقفولة: إلغاء تذكرة يردّ كل ما دُفع عليها لا جزءه (دفعتان ٤٠ ثم ٦٠ ⇒ يُرد ١٠٠)")]
    public async Task Rule_Cancel_Refunds_All_Payments()
    {
        var fx = new TestDb(new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "RF", Name = "مكتب الرد", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office); await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerRF", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner); await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerRF", Role.Owner, "اختبار", office.Id);
        var trip = new Trip
        {
            OfficeId = office.Id, Code = "RF-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب",
            BusNumber = "9", DepartureAtUtc = fx.Clock.UtcNow.AddHours(6), Status = TripStatus.Scheduled,
            SeatCapacity = 20, TicketPrice = 100m, CreatedAtUtc = fx.Clock.UtcNow
        };
        db.Trips.Add(trip); await db.SaveChangesAsync();
        var ticket = new Ticket
        {
            TicketNumber = "T-RF-1", TripId = trip.Id, OfficeId = office.Id, SeatNumber = 2, PassengerName = "راكب دفعتين",
            PassengerPhone = "01000000009", Price = 100m, PaidAmount = 100m, PaidCash = 40m,
            Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, IssuedByUserId = owner.Id
        };
        db.Tickets.Add(ticket); await db.SaveChangesAsync();
        db.SeatAllocations.Add(new SeatAllocation { TripId = trip.Id, SeatNumber = 2, TicketId = ticket.Id, CreatedAtUtc = fx.Clock.UtcNow });
        // دفعتان مسجَّلتان على التذكرة: ٤٠ عند البيع ثم ٦٠ سدادًا
        db.TreasuryTransactions.AddRange(
            new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 40m, Category = "بيع تذاكر", TripId = trip.Id, TicketId = ticket.Id, UserId = owner.Id, OfficeId = office.Id, ReferenceNumber = ticket.TicketNumber },
            new TreasuryTransaction { OccurredAtUtc = fx.Clock.UtcNow, Direction = LedgerDirection.In, Amount = 60m, Category = "سداد", TripId = trip.Id, TicketId = ticket.Id, UserId = owner.Id, OfficeId = office.Id, ReferenceNumber = ticket.TicketNumber });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var booking = new BookingService(db, fx.Clock, audit);
        var res = await booking.CancelTicketAsync(ticket.Id, "اختبار الرد الكامل", actor);
        Assert.True(res.Succeeded, res.Error);

        db.ChangeTracker.Clear();
        var outSum = (await db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.Out)
            .Select(m => m.Amount).ToListAsync()).Sum();
        var inSum = (await db.TreasuryTransactions.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.Direction == LedgerDirection.In)
            .Select(m => m.Amount).ToListAsync()).Sum();
        Assert.Equal(100m, inSum);
        Assert.Equal(100m, outSum);   // لا ٤٠ فقط
        Assert.Equal(0, await db.SeatAllocations.AsNoTracking().CountAsync(a => a.TicketId == ticket.Id));
    }

    [Fact(DisplayName = "قاعدة مقفولة: نقل المقعد له إجراء ينفّذ أو يردّ برسالة، ويحدّث تخصيص المقعد")]
    public void Rule_MoveSeat_Action_Exists()
    {
        var ctrl = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "TripsController.cs"));
        Assert.Contains("public async Task<IActionResult> MoveSeat(", ctrl);
        var svc = Repo(Path.Combine("src", "CodeBus.Core", "Services", "TripService.cs"));
        Assert.Contains("SeatAllocations", svc);
        Assert.Contains("المقعد الجديد محجوز بتذكرة سارية", svc);
    }

    [Fact(DisplayName = "قاعدة مقفولة: رحلة مكتب آخر تردّ برسالة عربية لا بصفحة فارغة")]
    public void Rule_Other_Office_Trip_Shows_Arabic_Message()
    {
        var ctrl = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "TripsController.cs"));
        Assert.Contains("هذه الرحلة لمكتب آخر — لا تملك صلاحية فتحها", ctrl);
    }

    [Fact(DisplayName = "قاعدة مقفولة: لا نشر بلا فحص بعد النشر، وترحيل فاشل يوقف ولا يُبتلع")]
    public void Rule_Deploy_Gate_Has_Post_Deploy_Check()
    {
        var gate = Repo("deploy-gate.sh");
        Assert.Contains("LockedRulesTests", gate);
        Assert.Contains("postdeploy_smoke.js", gate);
    }

    [Fact(DisplayName = "قاعدة مقفولة: فرق الوردية يحتاج سببًا مكتوبًا قبل الإقفال")]
    public void Rule_Shift_Difference_Requires_Reason()
    {
        var svc = Repo(Path.Combine("src", "CodeBus.Core", "Services", "ShiftService.cs"));
        Assert.Contains("يحتاج سببًا مكتوبًا قبل الإقفال", svc);
    }

    [Fact(DisplayName = "قاعدة مقفولة: الخصم فوق السقف يحتاج موافقة المدير")]
    public void Rule_Discount_Over_Cap_Needs_Approval()
    {
        var svc = Repo(Path.Combine("src", "CodeBus.Core", "Services", "BookingService.cs"));
        Assert.Contains("ApprovalId", svc);
        Assert.Contains("موافقة", svc);
    }

    [Fact(DisplayName = "قاعدة مقفولة: ترحيل فاشل يوقف ولا يُبتلع (حادثة انقطاع ٢:٥٦ م)")]
    public void Rule_Migration_Failure_Stops()
    {
        var program = Repo(Path.Combine("src", "CodeBus.Web", "Program.cs"));
        Assert.Contains("throw;", program);
        Assert.Contains("التشغيل يتوقف ولا يُبتلع الخطأ", program);

        var init = Repo(Path.Combine("src", "CodeBus.Core", "Data", "DatabaseInitializer.cs"));
        Assert.DoesNotContain("catch { }", init);
        Assert.Contains("if (!Benign(ex)) throw;", init);
    }


    [Fact(DisplayName = "قاعدة مقفولة: صفحة محمية بلا صلاحية تعرض رسالة عربية لا جسمًا فارغًا")]
    public void Rule_Denied_Page_Not_Empty()
    {
        var program = Repo(Path.Combine("src", "CodeBus.Web", "Program.cs"));
        Assert.Contains("UseStatusCodePagesWithReExecute", program);
        var trips = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "TripsController.cs"));
        Assert.Contains("غير مصرح لك بعرض هذه الرحلة", trips);
        var home = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "HomeController.cs"));
        Assert.Contains("public IActionResult Denied", home);
    }

    [Fact(DisplayName = "قاعدة مقفولة: لا خط رموز في سطر الخطوط — الأرقام تُقرأ نصًا لا مربعًا")]
    public void Rule_NoEmojiFontOnText()
    {
        var css = Repo(Path.Combine("src", "CodeBus.Web", "wwwroot", "css", "site.css"));
        Assert.DoesNotContain("Segoe UI Emoji", css);
        Assert.DoesNotContain("Noto Color Emoji", css);
        Assert.DoesNotContain("Apple Color Emoji", css);
        Assert.DoesNotContain("font-variant-emoji", css);
    }

    [Fact(DisplayName = "قاعدة مقفولة: شاشة «لا صلاحية» ترجع 403 على المسارين ولا 404")]
    public void Rule_DeniedReturns403()
    {
        var home = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "HomeController.cs"));
        Assert.Contains("[Route(\"Denied\")]", home);
        Assert.Contains("[Route(\"Home/Denied\")]", home);
        Assert.Contains("Response.StatusCode = code == 404 ? 404 : 403;", home);
        var account = Repo(Path.Combine("src", "CodeBus.Web", "Controllers", "AccountController.cs"));
        Assert.Contains("StatusCodes.Status403Forbidden", account);
    }

    [Fact(DisplayName = "قاعدة مقفولة: أيقونات القائمة SVG داخلية ولا إيموجي نصي في القائمة")]
    public void Rule_NavIconsAreInlineSvg()
    {
        var layout = Repo(Path.Combine("src", "CodeBus.Web", "Views", "Shared", "_Layout.cshtml"));
        foreach (var ch in layout)
        {
            var o = (int)ch;
            var emoji = (o >= 0x1F000 && o <= 0x1FAFF) || (o >= 0x2600 && o <= 0x27BF);
            Assert.False(emoji, "رمز إيموجي نصي في _Layout: U+" + o.ToString("X4"));
        }
        Assert.Contains("class=\"ico\"", layout);
        Assert.Contains("<svg viewBox=\"0 0 24 24\"", layout);
    }

    [Fact(DisplayName = "قاعدة مقفولة: قائمة انتظار المقاعد فيها زر واتساب وزر نقل يفتح تذكرة البيع")]
    public void Rule_WaitlistRowHasWhatsAppAndTransfer()
    {
        var view = Repo(Path.Combine("src", "CodeBus.Web", "Views", "Trips", "Details.cshtml"));
        Assert.Contains("https://wa.me/", view);
        Assert.Contains("wlSell(", view);
        Assert.Contains("WaitlistHoldJson", view);
        Assert.Contains("wlReleaseIfUnsold", view);
        var css = Repo(Path.Combine("src", "CodeBus.Web", "wwwroot", "css", "site.css"));
        Assert.Contains(".wl-table", css);
        Assert.Contains("@media (max-width:760px)", css);
    }
}
