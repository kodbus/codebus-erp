using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قرار المالك ٢٥ ديسمبر: الفاتورة الضريبية والإشعارات تُرحَّل قيدًا على حساب
/// «ضريبة القيمة المضافة المستحقة» (2030): مدين العميل بكامل المبلغ، دائن الإيراد، دائن الضريبة.
/// وعند نسبة صفر: سطران بلا أي سطر ضريبة.
/// </summary>
public class VatPostingTests
{
    private sealed record Fx(TestDb Db, CodeBusDbContext Ctx, Office Office, Actor Owner,
        SalesInvoiceService Invoices, CreditNoteService Notes);

    private static async Task<Fx> SetupAsync()
    {
        var fx = new TestDb(new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc));
        var db = await fx.CreateAsync();
        var office = new Office { Code = "VT", Name = "مكتب الضريبة", Group = "said", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerVT", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerVT", Role.Owner, "اختبار", office.Id);
        var audit = new AuditService(db, fx.Clock);
        var settings = new SettingsService(db);
        return new Fx(fx, db, office, actor,
            new SalesInvoiceService(db, fx.Clock, audit, settings),
            new CreditNoteService(db, fx.Clock, audit));
    }

    [Fact(DisplayName = "حساب الضريبة القياسي 2030 موجود مرة واحدة في الدليل")]
    public async Task Standard_Vat_Account_Exists_Once()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;

        var accounts = new AccountService(f.Ctx, f.Db.Clock);
        var seeded = await accounts.SeedAsync(f.Owner);
        Assert.True(seeded.Succeeded, seeded.Error);   // 2030 موجود مسبقًا فيُتخطّى، والدليل يُبذر كاملًا
        var list = await f.Ctx.Accounts.AsNoTracking().ToListAsync();
        var vat = list.Where(a => a.Name.Contains("ضريبة القيمة المضافة")).ToList();
        Assert.Single(vat);
        Assert.Equal("2030", vat[0].Code);
        Assert.Equal("liab", vat[0].Type);
        Assert.Equal("cr", vat[0].Nature);
        // لا تكرار عند محاولة البذر مرة ثانية: تنجح وتضيف صفرًا (البذر آمن التكرار)
        var again = await accounts.SeedAsync(f.Owner);
        Assert.True(again.Succeeded, again.Error);
        Assert.Equal(0, again.Value);
        Assert.Single(await f.Ctx.Accounts.AsNoTracking().Where(a => a.Code == "2030").ToListAsync());
    }

    [Fact(DisplayName = "فاتورة بنسبة ١٤٪: ثلاثة سطور — مدين العميل بكامل المبلغ، دائن البيع، دائن الضريبة")]
    public async Task Invoice_With_Tax_Posts_Three_Lines()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await new AccountService(f.Ctx, f.Db.Clock).SeedAsync(f.Owner);

        var created = await f.Invoices.CreateAsync(f.Owner, f.Office.Id, "شركة النور", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "تذاكر", Quantity = 2, UnitPrice = 500m } },
            14m, null, null, null);
        Assert.True(created.Succeeded, created.Error);
        var inv = created.Value!;
        Assert.Equal(1000m, inv.SubTotal);
        Assert.Equal(140m, inv.TaxTotal);
        Assert.Equal(1140m, inv.GrandTotal);

        var entry = await f.Ctx.JournalEntries.AsNoTracking().Where(e => e.Reference == inv.Number).FirstOrDefaultAsync();
        Assert.NotNull(entry);
        Assert.Equal("sales_invoice", entry!.SourceType);
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry.Id).ToListAsync();
        Assert.Equal(3, lines.Count);
        Assert.Equal(1140m, lines.Single(l => l.AccountCode == "1100").Debit);
        Assert.Equal(1000m, lines.Single(l => l.AccountCode == "4010").Credit);
        Assert.Equal(140m, lines.Single(l => l.AccountCode == "2030").Credit);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }

    [Fact(DisplayName = "فاتورة بنسبة صفر: سطران بلا سطر ضريبة وبلا خطأ")]
    public async Task Invoice_Without_Tax_Posts_Two_Lines()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await new AccountService(f.Ctx, f.Db.Clock).SeedAsync(f.Owner);

        var created = await f.Invoices.CreateAsync(f.Owner, f.Office.Id, "عميل بلا ضريبة", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "خدمة", Quantity = 1, UnitPrice = 300m } },
            0m, null, null, null);
        Assert.True(created.Succeeded, created.Error);
        var inv = created.Value!;
        Assert.Equal(0m, inv.TaxTotal);

        var entry = await f.Ctx.JournalEntries.AsNoTracking().Where(e => e.Reference == inv.Number).FirstOrDefaultAsync();
        Assert.NotNull(entry);
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry!.Id).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain(lines, l => l.AccountCode == "2030");
        Assert.Equal(300m, lines.Single(l => l.AccountCode == "1100").Debit);
        Assert.Equal(300m, lines.Single(l => l.AccountCode == "4010").Credit);
    }

    [Fact(DisplayName = "إشعار دائن على فاتورة ١٤٪: يعكس البيع والضريبة معًا")]
    public async Task Credit_Note_Reverses_Revenue_And_Tax()
    {
        var f = await SetupAsync();
        await using var _fx = f.Db; await using var _db = f.Ctx;
        await new AccountService(f.Ctx, f.Db.Clock).SeedAsync(f.Owner);

        var created = await f.Invoices.CreateAsync(f.Owner, f.Office.Id, "شركة النور", null, null,
            new List<SalesInvoiceService.LineInput> { new() { Description = "تذاكر", Quantity = 1, UnitPrice = 1140m } },
            14m, null, null, null);
        Assert.True(created.Succeeded, created.Error);
        var inv = created.Value!;

        var note = await f.Notes.CreateAsync(f.Owner, f.Office.Id, "credit", inv.Id, null, 570m, "إلغاء جزء من الطلب");
        Assert.True(note.Succeeded, note.Error);
        var cn = note.Value!;

        var entry = await f.Ctx.JournalEntries.AsNoTracking().Where(e => e.Reference == cn.Number).FirstOrDefaultAsync();
        Assert.NotNull(entry);
        var lines = await f.Ctx.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == entry!.Id).ToListAsync();
        Assert.Equal(3, lines.Count);
        Assert.Equal(570m, lines.Single(l => l.AccountCode == "1100").Credit);
        Assert.Equal(500m, lines.Single(l => l.AccountCode == "4010").Debit);
        Assert.Equal(70m, lines.Single(l => l.AccountCode == "2030").Debit);
        Assert.Equal(lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
    }
}
