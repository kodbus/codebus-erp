using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// القوائم المالية (طلب المالك ٢٤ ديسمبر): تُقرأ من القيود المرحّلة فقط،
/// والميزانية تتوازن، والتدفق النقدي يطابق حركة النقدية، وأعمار الديون من التذاكر.
/// </summary>
public class FinancialStatementsTests
{
    private static JournalEntry Entry(string date, string memo, params (string Code, decimal Dr, decimal Cr)[] lines)
    {
        var e = new JournalEntry
        {
            EntryDate = date,
            CreatedAtUtc = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc),
            Memo = memo,
            SourceType = "manual",
            CreatedBy = "اختبار",
            Reference = "JE-T"
        };
        foreach (var (code, dr, cr) in lines)
            e.Lines.Add(new JournalLine { AccountCode = code, Debit = dr, Credit = cr });
        return e;
    }

    [Fact(DisplayName = "قائمة الدخل: الإيراد − المصروف = صافي الربح من القيود المرحّلة")]
    public async Task Income_Statement_Reads_Posted_Entries()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        db.JournalEntries.Add(Entry("2026-12-20", "بيع تذاكر", ("1010", 1000m, 0m), ("4010", 0m, 1000m)));
        db.JournalEntries.Add(Entry("2026-12-21", "مصروف صيانة", ("5070", 300m, 0m), ("1010", 0m, 300m)));
        db.JournalEntries.Add(Entry("2026-12-22", "إلغاء مصروف", ("1010", 100m, 0m), ("5070", 0m, 100m)));
        db.JournalEntries.Add(Entry("2026-11-30", "قيد شهر سابق", ("1010", 500m, 0m), ("4010", 0m, 500m)));
        await db.SaveChangesAsync();

        var svc = new FinancialStatementsService(db, fx.Clock);
        var dec = await svc.IncomeStatementAsync("2026-12-01", "2027-01-01");

        Assert.Equal(1000m, dec.TotalRevenue);
        Assert.Equal(200m, dec.TotalExpenses);
        Assert.Equal(800m, dec.NetProfit);
        Assert.Contains(dec.Revenue, l => l.Code == "4010" && l.Amount == 1000m);
        Assert.Contains(dec.Expenses, l => l.Code == "5070" && l.Amount == 200m);
    }

    [Fact(DisplayName = "الميزانية تتوازن: الأصول = الالتزامات + حقوق الملكية + صافي الربح المرحّل")]
    public async Task Balance_Sheet_Balances()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        db.JournalEntries.Add(Entry("2026-12-20", "بيع تذاكر نقدًا", ("1010", 1000m, 0m), ("4010", 0m, 1000m)));
        db.JournalEntries.Add(Entry("2026-12-20", "بيع تذاكر آجل", ("1100", 400m, 0m), ("4010", 0m, 400m)));
        db.JournalEntries.Add(Entry("2026-12-21", "مصروف", ("5070", 250m, 0m), ("1010", 0m, 250m)));
        db.JournalEntries.Add(Entry("2026-12-22", "رأس المال", ("1010", 5000m, 0m), ("3010", 0m, 5000m)));
        await db.SaveChangesAsync();

        var svc = new FinancialStatementsService(db, fx.Clock);
        var bs = await svc.BalanceSheetAsync("2026-12-31");

        Assert.True(bs.Balanced, $"غير متوازنة: أصول {bs.TotalAssets} مقابل {bs.TotalLiabilitiesAndEquity}");
        Assert.Equal(6150m, bs.TotalAssets);      // 1010 = 1000-250+5000، 1100 = 400
        Assert.Equal(5000m, bs.TotalEquity);
        Assert.Equal(1150m, bs.NetProfit);        // 1400 إيراد − 250 مصروف
    }

    [Fact(DisplayName = "التدفق النقدي: الافتتاحي + الحركة = الرصيد الختامي، ومطابق لرصيد النقدية في الدفتر")]
    public async Task Cash_Flow_Matches_Cash_Balance()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 11, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        db.JournalEntries.Add(Entry("2026-11-28", "رصيد سابق", ("1010", 700m, 0m), ("3010", 0m, 700m)));
        db.JournalEntries.Add(Entry("2026-12-20", "تحصيل تذاكر", ("1010", 900m, 0m), ("4010", 0m, 900m)));
        db.JournalEntries.Add(Entry("2026-12-21", "وقود", ("5070", 200m, 0m), ("1010", 0m, 200m)));
        db.JournalEntries.Add(Entry("2026-12-22", "تحويل لخزينة مكتب", ("1010-28", 150m, 0m), ("1010", 0m, 150m)));
        await db.SaveChangesAsync();

        var svc = new FinancialStatementsService(db, fx.Clock);
        var cf = await svc.CashFlowAsync("2026-12-01", "2027-01-01");

        Assert.Equal(700m, cf.Opening);
        Assert.Equal(1400m, cf.Closing); // التحويل بين خزينتين لا يغيّر إجمالي النقدية
        Assert.Contains(cf.Lines, l => l.Label.StartsWith("تحصيلات") && l.Amount == 900m);
        Assert.Contains(cf.Lines, l => l.Label.StartsWith("مدفوعات") && l.Amount == -200m);
    }

    [Fact(DisplayName = "أعمار الديون: المتبقي على التذاكر موزّع بعمر الرحلة، والتذكرة المسددة لا تظهر")]
    public async Task Receivable_Ageing_Buckets_Open_Tickets()
    {
        var fx = new TestDb(new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();
        var route = new Route { IsActive = true };
        var office = new Office { Code = "FO", Name = "مكتب القوائم", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var user = new AppUser { UserName = "fsUser", FullName = "بائع", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var oldTrip = new Trip { Code = "RT-1", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "1", DepartureAtUtc = fx.Clock.UtcNow.AddDays(-45), CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, CreatedByUserId = user.Id };
        var newTrip = new Trip { Code = "RT-2", LineName = "خط", OriginCity = "أ", DestinationCity = "ب", BusNumber = "1", DepartureAtUtc = fx.Clock.UtcNow.AddDays(5), CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, CreatedByUserId = user.Id };
        db.Trips.AddRange(oldTrip, newTrip);
        await db.SaveChangesAsync();
        db.Tickets.Add(new Ticket { TicketNumber = "T-1", TripId = oldTrip.Id, SeatNumber = 1, PassengerName = "راكب قديم", Price = 500m, PaidAmount = 200m, Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, IssuedByUserId = user.Id });
        db.Tickets.Add(new Ticket { TicketNumber = "T-2", TripId = newTrip.Id, SeatNumber = 2, PassengerName = "راكب قادم", Price = 370m, PaidAmount = 0m, Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, IssuedByUserId = user.Id });
        db.Tickets.Add(new Ticket { TicketNumber = "T-3", TripId = oldTrip.Id, SeatNumber = 3, PassengerName = "مسدد", Price = 400m, PaidAmount = 400m, Status = TicketStatus.Issued, IssuedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id, IssuedByUserId = user.Id });
        await db.SaveChangesAsync();

        var svc = new FinancialStatementsService(db, fx.Clock);
        var age = await svc.ReceivableAgeingAsync();

        Assert.Equal(670m, age.Total);           // 300 + 370
        Assert.Equal(2, age.Count);
        Assert.Contains(age.Buckets, b => b.Label.Contains("٣١–٦٠") && b.Amount == 300m);
        Assert.Contains(age.Buckets, b => b.Label.Contains("لم تستحق") && b.Amount == 370m);
    }
}
