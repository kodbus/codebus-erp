using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>البند ٥٦: جهاز بصمة، واستيراد بصمات إلى الحضور بلا تكرار.</summary>
public class FingerprintTests
{
    [Fact(DisplayName = "البصمة: يُسجَّل الجهاز، وتُستورد البصمات مرة واحدة، والأسماء المجهولة تُرفض بسطرها")]
    public async Task Fingerprint_Device_Import()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var now = fx.Clock.UtcNow;
        var office = new Office { Code = "A", Name = "مكتب سوهاج", IsActive = true, CreatedAtUtc = now };
        db.Offices.Add(office);
        await db.SaveChangesAsync();
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = now };
        db.Users.Add(owner);
        db.Employees.Add(new Employee { FullName = "محمد سعد", Job = "كاشير", Salary = 5000m, IsActive = true, OfficeId = office.Id, CreatedAtUtc = now });
        await db.SaveChangesAsync();

        var audit = new AuditService(db, fx.Clock);
        var fp = new FingerprintService(db, fx.Clock, audit);
        var actor = new Actor(owner.Id, "owner", Role.Owner, "اختبار");

        var dev = await fp.SaveAsync(actor, 0, "بصمة الكاشير", "ZKTeco K40", "SN-1", "192.168.1.201", 4370, office.Id, null);
        Assert.True(dev.Succeeded, dev.Error);
        Assert.Single(await fp.ListAsync());
        Assert.False((await fp.SaveAsync(actor, 0, "x", null, null, null, null, null, null)).Succeeded);

        var day = Fmt.ToCairo(now).Date.AddDays(-1).ToString("yyyy-MM-dd");
        var text = $"محمد سعد, {day}, 08:30, 17:00\nمجهول, {day}, 09:00\nمحمد سعد, {day}, 08:35, 17:05";
        var r = await fp.ImportAsync(actor, dev.Value!.Id, text);
        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(1, r.Value!.Added);
        Assert.Equal(1, r.Value.Skipped);          // سجل قائم مكتمل
        Assert.Single(r.Value.Errors);             // سطر الاسم المجهول

        var rec = db.AttendanceRecords.Single();
        Assert.Equal(day, rec.Date);
        Assert.Contains("بصمة", rec.Source);
        Assert.NotNull(rec.CheckInAtUtc);
        Assert.NotNull(rec.CheckOutAtUtc);
        Assert.Equal(new TimeSpan(8, 30, 0), Fmt.ToCairo(rec.CheckInAtUtc!.Value).TimeOfDay);
        Assert.NotNull(db.FingerprintDevices.Single().LastImportUtc);

        // استيراد نفس اليوم بانصراف ناقص في سجل سابق: يُحدَّث لا يُكرَّر
        var rec2 = new AttendanceRecord { EmployeeId = db.Employees.Select(e => e.Id).First(), OfficeId = office.Id,
            Date = Fmt.ToCairo(now).Date.ToString("yyyy-MM-dd"), CheckInAtUtc = now, Source = "يدوي", IsVoid = false };
        db.AttendanceRecords.Add(rec2);
        await db.SaveChangesAsync();
        var r2 = await fp.ImportAsync(actor, 0, $"محمد سعد, {rec2.Date}, 08:00, 16:00");
        Assert.True(r2.Succeeded, r2.Error);
        Assert.Equal(1, r2.Value!.Updated);
        Assert.Equal(0, r2.Value.Added);
        Assert.NotNull(db.AttendanceRecords.Single(a => a.Date == rec2.Date).CheckOutAtUtc);
    }
}
