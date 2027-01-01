using System.Net;
using System.Net.Http.Json;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using CodeBus.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// قفل استيراد ملف تعبئات بتروآب (أمر main ٢٨ ديسمبر): البيانات وحدها تنتقل بلا اعتماد.
/// ملف فيه صف مكرر وصف جديد وصف بلوحة مجهولة: المكرر لا يُنشئ سطرًا، والجديد يُنشأ بقيد متوازن،
/// والمجهول **يُسجَّل موسومًا «لوحة غير مربوطة»** ولا يُرفض، والصفوف الناقصة تُرفض بسببها.
/// </summary>
public class PetroAppFileImportTests
{
    private const string Json = """
    {"bills":[
      {"billNumber":"11140794","branch":"codebus","plate":"GFH-734","tripNumber":"TR-9","fuelType":"سولار","fuelPrice":22.5,"liters":157.3,"cost":3539.25,"driverName":"أحمد","date":"2026-12-28"},
      {"billNumber":"22250001","branch":"codebus","plate":"GFH-734","tripNumber":"TR-10","fuelType":"سولار","fuelPrice":22.5,"liters":100,"cost":2250,"serviceFee":20.25,"driverName":"أحمد","date":"2026-12-28"},
      {"billNumber":"22250002","branch":"codebus","plate":"ZZZ-999","tripNumber":"TR-11","fuelType":"سولار","fuelPrice":22.5,"liters":80,"cost":1800,"driverName":"محمود","date":"2026-12-28"},
      {"plate":"GFH-734","liters":50,"cost":1000,"date":"2026-12-28"},
      {"billNumber":"22250003","plate":"GFH-734","liters":0,"cost":900,"date":"2026-12-28"}
    ]}
    """;

    [Fact(DisplayName = "ملف التعبئات: وقت بتروآب بتوقيت القاهرة لا UTC (عيب ٢٩ ديسمبر)")]
    public void Parse_TreatsNaivePetroTimeAsCairo()
    {
        // بتروآب ترسل الوقت بلا منطقة زمنية. تعبئة الساعة ١١:٠٧ م القاهرة يجب أن تُخزَّن ٢١:٠٧Z
        // وتُعرض ١١:٠٧ م — لا ١:٠٧ ص من الغد.
        var json = """
        {"bills":[{"billNumber":"9001","plate":"GFH-734","liters":100,"cost":2250,"date":"2026-12-28T23:07:00"}]}
        """;
        var parsed = PetroAppFileImport.Parse(json, new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc));
        var f = Assert.Single(parsed.Fills);
        Assert.Equal(new DateTime(2026, 12, 28, 21, 7, 0, DateTimeKind.Utc), f.AtUtc);
        Assert.Equal(new DateTime(2026, 12, 28, 23, 7, 0), Fmt.ToCairo(f.AtUtc));

        // وإن وصل الوقت بمنطقة صريحة يُحترم كما هو.
        var zoned = """
        {"bills":[{"billNumber":"9002","plate":"GFH-734","liters":100,"cost":2250,"date":"2026-12-29T01:07:00+02:00"}]}
        """;
        var p2 = PetroAppFileImport.Parse(zoned, new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 12, 28, 23, 7, 0, DateTimeKind.Utc), Assert.Single(p2.Fills).AtUtc);
    }

    [Fact(DisplayName = "ملف التعبئات: مكرر + جديد + لوحة مجهولة + صفان مرفوضان")]
    public async Task File_Import_Handles_Duplicate_New_And_Unmapped()
    {
        var fx = new TestDb(new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc));
        await using var _fx = fx;
        await using var db = await fx.CreateAsync();

        var office = new Office { Code = "PF", Name = "مكتب الملف", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "ownerFI", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow, OfficeId = office.Id };
        db.Users.Add(owner);
        db.Buses.Add(new Bus { Number = "PF-1", PlateNumber = "GFH-734", SeatCapacity = 49, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow });
        await db.SaveChangesAsync();
        var actor = new Actor(owner.Id, "ownerFI", Role.Owner, "اختبار");

        var audit = new AuditService(db, fx.Clock);
        var accounting = new AccountingService(db, fx.Clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, fx.Clock, audit, accounting);
        var svc = new PetroAppImportService(db, fx.Clock, audit, fuel, new SettingsService(db));

        // الجلب الأول: الصف 11140794 جديد
        var parsed1 = PetroAppFileImport.Parse(Json, fx.Clock.UtcNow);
        Assert.Equal(3, parsed1.Fills.Count);                 // ثلاثة صالحة
        Assert.Equal(2, parsed1.Rejected.Count);              // بلا رقم فاتورة · لترات صفر
        Assert.Contains(parsed1.Rejected, r => r.Contains("بلا رقم فاتورة"));
        Assert.Contains(parsed1.Rejected, r => r.Contains("لترات غير صحيحة"));

        var first = await svc.ImportAsync(actor, parsed1.Fills.Take(1).ToList());
        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(1, first.Value!.New);

        // الجلب الثاني: نفس الملف ⇒ المكرر لا يُنشئ، الجديد يُنشأ، والمجهول يُسجَّل موسومًا
        var second = await svc.ImportAsync(actor, parsed1.Fills);
        Assert.True(second.Succeeded, second.Error);
        Assert.Equal(3, second.Value!.Read);
        Assert.Equal(2, second.Value.New);                    // 22250001 + 22250002 (المجهولة تُسجَّل ولا تُرفض)
        Assert.Equal(1, second.Value.Duplicate);              // 11140794
        Assert.Equal(1, second.Value.Unmapped);               // ZZZ-999
        Assert.Contains("ZZZ-999", second.Value.UnmappedPlates);

        var rows = await db.PetroAppFills.AsNoTracking().OrderBy(f => f.Id).ToListAsync();
        Assert.Equal(3, rows.Count);                          // لم يُنشأ سطر للمكرر
        var unmapped = rows.Single(r => r.PlateNumber != null && r.PlateNumber.Contains("ZZZ"));
        Assert.Null(unmapped.BusId);                          // سُجّل وبقي بلا حافلة حتى يربطها المالك

        // كل تعبئة مسجّلة لها قيد متوازن
        var entries = await db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync();
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(e.Lines.Sum(l => l.Debit), e.Lines.Sum(l => l.Credit)));

        // عمولة بتروآب تُرحَّل **منفصلة** على حساب العمولة، والمورد يُدان بالتكلفة + العمولة
        var withFee = entries.Where(e => e.Lines.Any(l => l.AccountCode == FuelFillService.CommissionAccount && l.Debit > 0)).ToList();
        Assert.Single(withFee);                                  // فقط صف 22250001 له عمولة 20.25
        var fee = withFee[0].Lines.Single(l => l.AccountCode == FuelFillService.CommissionAccount);
        Assert.Equal(20.25m, fee.Debit);
        var supplier = withFee[0].Lines.Single(l => l.AccountCode == FuelFillService.SupplierAccount);
        Assert.Equal(2250m + 20.25m, supplier.Credit);
    }

    [Fact(DisplayName = "ملف التعبئات: زر الاستيراد يظهر للمالك وحده في تبويب التعبئات")]
    public async Task Import_Button_Is_Owner_Only()
    {
        await using var app = new WebApp();
        using var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true, HandleCookies = true, BaseAddress = new Uri("https://localhost")
        });
        var login = await client.GetStringAsync("/Account/Login");
        var token = System.Text.RegularExpressions.Regex.Match(login, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = "owner", ["Password"] = "Owner@2026", ["ReturnUrl"] = "", ["__RequestVerificationToken"] = token
        }));
        var page = await client.GetStringAsync("/Petroapp?tab=fills");
        Assert.Contains("استيراد ملف تعبئات", page);
        Assert.Contains("ImportFile", page);
    }
}
