using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Xunit;

namespace CodeBus.Tests;

/// <summary>
/// موقع المحطة (رابط خرائط) — طلب المالك ٢٣ ديسمبر:
/// يُحفظ مع المحطة، يعدّله المالك والمدير فقط، ويظهر في التذكرة سطر «موقع الصعود» مع QR للرابط؛
/// وإن لم يكن هناك رابط تبقى التذكرة تعمل مع تنبيه أن الموقع غير مسجَّل (لا اختراع رابط).
/// </summary>
public class StationMapTests
{
    [Theory(DisplayName = "الرابط: http/https فقط، وما عداها يُرفض")]
    [InlineData("https://maps.google.com/?q=30.1,31.2", true)]
    [InlineData("http://maps.app.goo.gl/abc", true)]
    [InlineData("  https://maps.app.goo.gl/xyz  ", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://example.com/x", false)]
    [InlineData("maps.google.com", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void Normalize_Accepts_Only_Http(string? raw, bool accepted)
    {
        var got = CustomerService.NormalizeMapUrl(raw);
        if (accepted)
        {
            Assert.NotNull(got);
            Assert.Equal(raw!.Trim(), got);
        }
        else
        {
            Assert.Null(got);
        }
    }

    [Fact(DisplayName = "موقع المحطة: يُحفظ للمالك، ويُرفض غير الرابط، ولا يمسحه موظف بلا صلاحية")]
    public async Task Station_MapUrl_Saved_For_Owner_Only()
    {
        await using var fx = new TestDb();
        await using var db = await fx.CreateAsync();
        var office = new Office { Code = "OF1", Name = "المكتب الرئيسي", IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var owner = new AppUser { UserName = "owner", FullName = "المالك", PasswordHash = "x", Role = Role.Owner, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        var clerk = new AppUser { UserName = "clerk", FullName = "موظف", PasswordHash = "x", Role = Role.BookingClerk, IsActive = true, CreatedAtUtc = fx.Clock.UtcNow };
        db.Offices.Add(office);
        db.Users.AddRange(owner, clerk);
        await db.SaveChangesAsync();

        var service = new CustomerService(db, fx.Clock, new AuditService(db, fx.Clock));
        var ownerActor = new Actor(owner.Id, "owner", Role.Owner, "اختبار", office.Id);
        var clerkActor = new Actor(clerk.Id, "clerk", Role.BookingClerk, "اختبار", office.Id);

        var st = await service.AddStationAsync(ownerActor, "موقف سوهاج", "سوهاج");
        Assert.True(st.Succeeded, st.Error);

        const string url = "https://maps.app.goo.gl/TestMap123";
        Assert.True((await service.UpdateStationAsync(ownerActor, st.Value!.Id, "موقف سوهاج", "سوهاج", null, default, url)).Succeeded);
        Assert.Equal(url, (await db.Stations.FindAsync(st.Value.Id))!.MapUrl);

        // رابط غير صالح يمسح الرابط (لا نخترع رابطًا ولا نحفظ نصًا غير رابط)
        Assert.True((await service.UpdateStationAsync(ownerActor, st.Value.Id, "موقف سوهاج", "سوهاج", null, default, "ليس رابطًا")).Succeeded);
        Assert.Null((await db.Stations.FindAsync(st.Value.Id))!.MapUrl);

        // موظف بلا صلاحية: لا يغيّر الرابط، ويُخبَر بذلك بدل تجاهله بصمت
        Assert.True((await service.UpdateStationAsync(ownerActor, st.Value.Id, "موقف سوهاج", "سوهاج", null, default, url)).Succeeded);
        var clerkTry = await service.UpdateStationAsync(clerkActor, st.Value.Id, "موقف سوهاج", "سوهاج", null, default, "https://example.com/other");
        Assert.False(clerkTry.Succeeded);
        Assert.Equal("forbidden", clerkTry.Code);
        Assert.Equal(url, (await db.Stations.FindAsync(st.Value.Id))!.MapUrl);

        // الموظف يستطيع تعديل بقية بيانات المحطة حين لا يرسل رابطًا مختلفًا (الخانة معطّلة عنده)
        Assert.True((await service.UpdateStationAsync(clerkActor, st.Value.Id, "موقف سوهاج الجديد", "سوهاج", null, default, null)).Succeeded);
        Assert.Equal("موقف سوهاج الجديد", (await db.Stations.FindAsync(st.Value.Id))!.Name);
        Assert.Equal(url, (await db.Stations.FindAsync(st.Value.Id))!.MapUrl);

        // سطر التدقيق يذكر الموقع عند تسجيله
        var logs = db.AuditLogs.Where(a => a.EntityType == "Station").Select(a => a.Details).ToList();
        Assert.Contains(logs, d => d != null && d.Contains("موقع: https://maps.app.goo.gl/TestMap123"));
    }

    [Fact(DisplayName = "التذكرة المطبوعة: سطر «موقع الصعود» مع QR والرابط، وتنبيه حين لا رابط")]
    public void Ticket_Pdf_Has_Map_Line_Or_Warning()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var ticket = new Ticket
        {
            Id = 1, TicketNumber = "CB-MAP-0001", SeatNumber = 5, PassengerName = "راكب فحص",
            PassengerPhone = "01000000000", Price = 100, PaidAmount = 100, BagCount = 1,
            IssuedAtUtc = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc), Status = TicketStatus.Issued
        };
        var trip = new Trip { Id = 1, LineName = "سوهاج - القاهرة", BusNumber = "12", DepartureAtUtc = new DateTime(2026, 12, 24, 6, 0, 0, DateTimeKind.Utc) };

        var withMap = CodeBus.Web.Pdf.CodeBusPdf.Ticket(ticket, trip, "كود باص", "19555",
            "موقف سوهاج", "https://maps.app.goo.gl/TestMap123");
        Assert.True(withMap.Length > 2000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(withMap, 0, 4));

        var withoutMap = CodeBus.Web.Pdf.CodeBusPdf.Ticket(ticket, trip, "كود باص", "19555", "موقف سوهاج", null);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(withoutMap, 0, 4));
        // نسخة بلا رابط تبقى تعمل وتُطبع، وتختلف عن نسخة الرابط (سطر التنبيه بدل QR)
        Assert.True(withMap.Length > withoutMap.Length, "تذكرة الرابط تحمل صورة QR فتكون أكبر من تذكرة التنبيه");
    }

    [Fact(DisplayName = "QR الرابط: صورة PNG صالحة")]
    public void QrPng_For_Map_Url_Is_Png()
    {
        var png = CodeBus.Web.Pdf.CodeBusPdf.QrPng("https://maps.app.goo.gl/TestMap123");
        Assert.True(png.Length > 100);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4).ToArray());
    }
}
