using System.Net;
using System.Text.RegularExpressions;
using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBus.Tests;

/// <summary>تطبيق حقيقي يعمل داخل الاختبار، على قاعدة SQLite في ملف، كما يعمل عند المستخدم.</summary>
public sealed class WebApp : WebApplicationFactory<Program>
{
    public string DbPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"codebus-web-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("Database:ConnectionString", $"Data Source={DbPath}");
        builder.UseSetting("Seed:DemoData", "false");
        builder.UseSetting("Seed:OwnerUserName", "owner");
        builder.UseSetting("Seed:OwnerPassword", "Owner@2026");
        builder.UseSetting("Seed:OwnerFullName", "مالك الاختبار");
    }
}

public class WebIntegrationTests
{
    private const string OwnerPassword = "Owner@2026";
    private const string ClerkPassword = "Clerk@2026";
    private const string AccountantPassword = "Accountant@2026";

    private static HttpClient Client(WebApp app) => app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = true,
        HandleCookies = true,
        BaseAddress = new Uri("https://localhost")
    });

    private static async Task<string> TokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "لم يُعثر على رمز الحماية في الصفحة: " + url);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static async Task<HttpClient> LoginAsync(WebApp app, string user, string password)
    {
        var client = Client(app);
        var token = await TokenAsync(client, "/Account/Login");
        var response = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = user,
            ["Password"] = password,
            ["ReturnUrl"] = "",
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        // علامة الدخول: «خروج» موجودة في كل صفحة بعد الدخول. (كانت «لوحة التحكم» — أُزيل بند
        // «لوحة التحكم القديمة» من القائمة بأمر المالك ٢٩ ديسمبر، فتغيّرت العلامة.)
        Assert.Contains("خروج", html);
        return client;
    }

    private static async Task<(int TripId, decimal Price, int OfficeId)> SeedAsync(WebApp app, int capacity = 30, decimal price = 150m)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var trips = scope.ServiceProvider.GetRequiredService<TripService>();
        var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();

        var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
        var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);

        var office = new Office { Code = "OFF-01", Name = "مكتب الاختبار", IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Offices.Add(office);
        await db.SaveChangesAsync(CancellationToken.None);

        var bus = new Bus { Number = "101", SeatCapacity = capacity, BusType = "مكيفة", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        var driver = new Driver { FullName = "سائق الاختبار", Phone = "01111110001", OfficeId = office.Id, IsActive = true, CreatedAtUtc = clock.UtcNow };
        db.Buses.Add(bus);
        db.Drivers.Add(driver);
        await db.SaveChangesAsync(CancellationToken.None);

        await auth.CreateUserAsync(actor, new CreateUserRequest { UserName = "clerk", FullName = "موظف حجز تجريبي", Password = ClerkPassword, Role = Role.BookingClerk, OfficeId = office.Id });
        await auth.CreateUserAsync(actor, new CreateUserRequest { UserName = "accountant", FullName = "محاسب تجريبي", Password = AccountantPassword, Role = Role.Accountant, OfficeId = office.Id });

        var cairoNow = Fmt.ToCairo(clock.UtcNow);
        var trip = await trips.CreateAsync(actor, new CreateTripRequest
        {
            LineName = "القاهرة - الإسكندرية",
            OriginCity = "القاهرة",
            DestinationCity = "الإسكندرية",
            Date = cairoNow.AddDays(2).ToString("yyyy-MM-dd"),
            Time = "08:30",
            DurationMinutes = 180,
            BusId = bus.Id,
            DriverId = driver.Id,
            OfficeId = office.Id,
            TicketPrice = price
        });
        Assert.True(trip.Succeeded, trip.Error);
        return (trip.Value!.Id, price, office.Id);
    }

    [Fact(DisplayName = "بدون تسجيل دخول لا تُفتح أي شاشة داخلية")]
    public async Task Anonymous_IsRedirectedToLogin()
    {
        using var app = new WebApp();
        var client = Client(app);

        foreach (var url in new[] { "/", "/Trips", "/Treasury", "/Audit", "/Users" })
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("تسجيل الدخول", html);
        }
    }

    [Fact(DisplayName = "الموظف لا يفتح الخزينة ولا سجل التدقيق ولا المستخدمين، والمحاسب يفتح الخزينة فقط")]
    public async Task Role_SeesOwnScreensOnly()
    {
        using var app = new WebApp();
        await SeedAsync(app);

        var clerk = await LoginAsync(app, "clerk", ClerkPassword);
        foreach (var url in new[] { "/Treasury", "/Audit", "/Users" })
        {
            var body = await (await clerk.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.True(body.Contains("لا تملك صلاحية"),
                $"{url} لم يعرض رسالة المنع. الطول {body.Length}. المقتطف: {body.Substring(0, Math.Min(300, body.Length))}");
        }

        Assert.Contains("الرحلات", await (await clerk.GetAsync("/Trips")).Content.ReadAsStringAsync());

        var accountant = await LoginAsync(app, "accountant", AccountantPassword);
        Assert.Contains("حركات الخزينة", await (await accountant.GetAsync("/Treasury")).Content.ReadAsStringAsync());
        Assert.Contains("لا تملك صلاحية", await (await accountant.GetAsync("/Users")).Content.ReadAsStringAsync());
        Assert.Contains("لا تملك صلاحية", await (await accountant.GetAsync("/Trips/Create")).Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "شرط القبول من الويب: جهازان يحجزان نفس الكرسي في نفس اللحظة، واحد ينجح والآخر يقرأ رفضًا واضحًا")]
    public async Task TwoDevices_SameSeat_OneSucceeds()
    {
        using var app = new WebApp();
        var (tripId, price, _) = await SeedAsync(app);

        var deviceOne = await LoginAsync(app, "clerk", ClerkPassword);
        var deviceTwo = await LoginAsync(app, "clerk", ClerkPassword);

        var detailsUrl = $"/Trips/Details/{tripId}";
        var tokenOne = await TokenAsync(deviceOne, detailsUrl);
        var tokenTwo = await TokenAsync(deviceTwo, detailsUrl);
        Assert.NotEqual(tokenOne, tokenTwo);

        const int seat = 12;
        Dictionary<string, string> Form(string passenger) => new()
        {
            ["Booking.TripId"] = tripId.ToString(),
            ["Booking.SeatNumber"] = seat.ToString(),
            ["Booking.PassengerName"] = passenger,
            ["Booking.PassengerPhone"] = "01000000000"
        };

        var formOne = Form("راكب الجهاز الأول");
        formOne["__RequestVerificationToken"] = tokenOne;
        var formTwo = Form("راكب الجهاز الثاني");
        formTwo["__RequestVerificationToken"] = tokenTwo;

        var responses = await Task.WhenAll(
            deviceOne.PostAsync("/Trips/Book", new FormUrlEncodedContent(formOne)),
            deviceTwo.PostAsync("/Trips/Book", new FormUrlEncodedContent(formTwo)));

        var pages = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single(pages, p => p.Contains("تم إصدار التذكرة"));
        Assert.Single(pages, p => p.Contains("محجوز بالفعل"));

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var tickets = await db.Tickets.Where(t => t.TripId == tripId).ToListAsync();
        Assert.Single(tickets);
        Assert.Equal(seat, tickets[0].SeatNumber);
        Assert.Equal(1, await db.SeatAllocations.CountAsync(a => a.TripId == tripId));

        var treasury = scope.ServiceProvider.GetRequiredService<TreasuryService>();
        Assert.Equal(price, await treasury.BalanceAsync());
    }

    [Fact(DisplayName = "الحجز ثم الإلغاء من الويب: الكرسي يعود متاحًا والرصيد يرجع صفرًا")]
    public async Task BookingThenCancelling_RestoresSeatAndBalance()
    {
        using var app = new WebApp();
        var (tripId, price, _) = await SeedAsync(app, price: 220m);
        var clerk = await LoginAsync(app, "clerk", ClerkPassword);

        var detailsUrl = $"/Trips/Details/{tripId}";
        var token = await TokenAsync(clerk, detailsUrl);
        var book = await clerk.PostAsync("/Trips/Book", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Booking.TripId"] = tripId.ToString(),
            ["Booking.SeatNumber"] = "5",
            ["Booking.PassengerName"] = "راكب الإلغاء",
            ["Booking.PassengerPhone"] = "",
            ["__RequestVerificationToken"] = token
        }));
        var bookedPage = await book.Content.ReadAsStringAsync();
        Assert.Contains("تم إصدار التذكرة", bookedPage);

        int ticketId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            ticketId = (await db.Tickets.SingleAsync(t => t.TripId == tripId)).Id;
            Assert.Equal(price, await scope.ServiceProvider.GetRequiredService<TreasuryService>().BalanceAsync());
        }

        var cancelToken = await TokenAsync(clerk, detailsUrl);
        var cancel = await clerk.PostAsync("/Trips/Cancel", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ticketId"] = ticketId.ToString(),
            ["tripId"] = tripId.ToString(),
            ["reason"] = "طلب الراكب",
            ["__RequestVerificationToken"] = cancelToken
        }));
        var cancelPage = await cancel.Content.ReadAsStringAsync();
        Assert.Contains("تم إلغاء التذكرة", cancelPage);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            Assert.Equal(0, await db.SeatAllocations.CountAsync(a => a.TripId == tripId));
            Assert.Equal(0m, await scope.ServiceProvider.GetRequiredService<TreasuryService>().BalanceAsync());
            var cancelled = await db.Tickets.SingleAsync(t => t.Id == ticketId);
            Assert.Equal(TicketStatus.Cancelled, cancelled.Status);
        }
    }

    [Fact(DisplayName = "المالك ينشئ مستخدمًا من الشاشة، والمستخدم الجديد يدخل بكلمة المرور التي وضعها المالك")]
    public async Task OwnerCreatesUser_WhoCanThenLogin()
    {
        using var app = new WebApp();
        var (_, _, officeId) = await SeedAsync(app);
        var owner = await LoginAsync(app, "owner", OwnerPassword);

        var token = await TokenAsync(owner, "/Users/Create");
        var create = await owner.PostAsync("/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FullName"] = "موظف جديد",
            ["UserName"] = "newclerk",
            ["Password"] = "NewClerk@2026",
            ["Role"] = ((int)Role.BookingClerk).ToString(),
            ["Phone"] = "01111111111",
            ["OfficeId"] = officeId.ToString(),
            ["__RequestVerificationToken"] = token
        }));
        var page = await create.Content.ReadAsStringAsync();
        Assert.Contains("موظف جديد", page);

        var newClient = await LoginAsync(app, "newclerk", "NewClerk@2026");
        Assert.Equal(HttpStatusCode.OK, (await newClient.GetAsync("/Trips")).StatusCode);
    }

    [Fact(DisplayName = "كشف الركاب: يعرض راكب الرحلة ورقم كرسيه من الشاشة نفسها")]
    public async Task Manifest_Shows_Passengers()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var booked = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = tripId, SeatNumber = 7, PassengerName = "راكب الكشف", PassengerPhone = "01099998888"
            }, actor);
            Assert.True(booked.Succeeded, booked.Error);
        }

        var client = await LoginAsync(app, "owner", OwnerPassword);
        var response = await client.GetAsync("/Trips/Manifest/" + tripId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("قائمة الركاب", html);
        Assert.Contains("راكب الكشف", html);
        Assert.Contains("01099998888", html);
    }

    [Fact(DisplayName = "شاشة التذكرة: تعرض الراكب وQR وأزرار الطباعة والإلغاء")]
    public async Task Ticket_View_Shows_Qr_And_Actions()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        int ticketId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var booked = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = tripId, SeatNumber = 9, PassengerName = "راكب التذكرة", PassengerPhone = "01055556666"
            }, actor);
            Assert.True(booked.Succeeded, booked.Error);
            ticketId = booked.Value!.Id;
        }

        var client = await LoginAsync(app, "owner", OwnerPassword);
        var response = await client.GetAsync("/Tickets/View/" + ticketId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("راكب التذكرة", html);
        Assert.Contains("/Tickets/Qr/", html);
        Assert.Contains("A4", html);
        Assert.Contains("إلغاء التذكرة", html);
    }

    [Fact(DisplayName = "نموذج الرحلة: يعرض المحطات الوسيطة ومحطات الصعود والنزول مع أزرار الكل/لا شيء/العكس")]
    public async Task Trip_Form_Shows_Station_Sections()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            if (!await db.Stations.AnyAsync(CancellationToken.None))
            {
                db.Stations.Add(new CodeBus.Core.Domain.Station { Name = "محطة الاختبار", Order = 1, IsActive = true });
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        var client = await LoginAsync(app, "owner", OwnerPassword);

        foreach (var url in new[] { "/Trips/Edit/" + tripId, "/Trips/Create" })
        {
            var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.Contains("المحطات الوسيطة (اختياري)", html);
            Assert.Contains("+ محطة وسيطة", html);
            Assert.Contains("بالترتيب من البداية للنهاية مع الوقت التقريبي", html);
            Assert.Contains("محطات الصعود والنزول المسموحة لهذه الرحلة", html);
            Assert.Contains("محطات الصعود", html);
            Assert.Contains("محطات النزول", html);
            Assert.Contains("name=\"BoardStation\"", html);
            Assert.Contains("name=\"AlightStation\"", html);
            Assert.Contains(">الكل<", html);
            Assert.Contains(">لا شيء<", html);
            Assert.Contains(">العكس<", html);
        }
    }

    [Fact(DisplayName = "شاشة التذكرة: الشكل المتفق عليه — كل السطور بمكانها ومقاسات الورق الأربعة")]
    public async Task Ticket_Screen_Matches_Agreed_Shape()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        int ticketId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var booked = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = tripId, SeatNumber = 5, PassengerName = "حجاج", PassengerPhone = "01025032878"
            }, actor);
            Assert.True(booked.Succeeded, booked.Error);
            ticketId = booked.Value.Id;
        }

        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Tickets/View/" + ticketId)).Content.ReadAsStringAsync();

        var order = new[]
        {
            "تذكرة · مقعد 5",
            "/Tickets/Logo",
            "حجاج",
            "01025032878",
            "من:", "إلى:", "التحرك",
            "السعر", "المدفوع",
            "الإجمالي",
            "الشنط:", "(تكتات طباعة منفصلة)",
            "بواسطة",
            "تاريخ الإصدار",
            "/Tickets/Qr/",
            "امسح هذا الرمز عند الصعود",
            "ذهاب فقط",
            "A4", "80مم", "58مم", "50مم",
            "واتساب", "تكتات الشنط", "شحن"
        };
        var last = -1;
        foreach (var label in order)
        {
            var at = html.IndexOf(label, last + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, "ناقص في شاشة التذكرة: " + label);
            Assert.True(at > last, "خارج الترتيب: " + label);
            last = at;
        }
    }

    [Fact(DisplayName = "بيع التذكرة: نموذج الحجز فيه محطة الصعود ومحطة النزول من محطات الرحلة")]
    public async Task Booking_Form_Has_Station_Selects()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            if (!await db.Stations.AnyAsync(CancellationToken.None))
            {
                db.Stations.Add(new CodeBus.Core.Domain.Station { Name = "محطة الصعود", Order = 1, IsActive = true });
                db.Stations.Add(new CodeBus.Core.Domain.Station { Name = "محطة النزول", Order = 2, IsActive = true });
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Trips/Details/" + tripId)).Content.ReadAsStringAsync();
        Assert.Contains("محطة الصعود", html);
        Assert.Contains("محطة النزول", html);
        Assert.Contains("BoardStationId", html);
        Assert.Contains("AlightStationId", html);
    }

    [Fact(DisplayName = "كشف الركاب: يعرض «من محطة ← إلى محطة» لكل راكب")]
    public async Task Manifest_Shows_Board_And_Alight()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        int boardId = 0, alightId = 0;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            var s1 = new CodeBus.Core.Domain.Station { Name = "سوهاج", Order = 1, IsActive = true };
            var s2 = new CodeBus.Core.Domain.Station { Name = "طهطا", Order = 2, IsActive = true };
            db.Stations.AddRange(s1, s2);
            await db.SaveChangesAsync(CancellationToken.None);
            boardId = s1.Id; alightId = s2.Id;
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var booked = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = tripId, SeatNumber = 9, PassengerName = "راكب المحطات",
                BoardStationId = boardId, AlightStationId = alightId
            }, actor);
            Assert.True(booked.Succeeded, booked.Error);
        }
        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Trips/Manifest/" + tripId)).Content.ReadAsStringAsync();
        Assert.Contains("من سوهاج ← إلى طهطا", html);
    }

    [Fact(DisplayName = "كشف الركاب: يعرض المحطات الوسيطة بالترتيب مع وقتها التقريبي")]
    public async Task Manifest_Shows_Intermediate_Stations()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var trip = await db.Trips.FirstAsync(t => t.Id == tripId, CancellationToken.None);
            trip.IntermediateStationsJson = CodeBus.Core.Services.TripService.BuildIntermediate(
                new[] { "طهطا", "المراغة" }, new[] { "10:30", "" });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Trips/Manifest/" + tripId)).Content.ReadAsStringAsync();
        Assert.Contains("المحطات الوسيطة", html);
        Assert.Contains("طهطا 10:30", html);
        Assert.Contains("المراغة", html);
    }

    [Fact(DisplayName = "دليل الحسابات: الصفحة تُفتح وفيها الأعمدة الأربعة وزر الإضافة")]
    public async Task Accounts_Page_Renders()
    {
        using var app = new WebApp();
        await SeedAsync(app);
        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Accounting/Accounts")).Content.ReadAsStringAsync();
        Assert.Contains("دليل الحسابات", html);
        Assert.Contains("الكود", html);
        Assert.Contains("الطبيعة", html);
        Assert.Contains("إضافة الدليل الجاهز", html);
        Assert.Contains("حساب جديد", html);

        // الزر يظل ظاهرًا ولو صار الدليل غير فارغ (أمر المالك: لا يُخفى أي زر)
        var accounts = app.Services.CreateScope().ServiceProvider.GetRequiredService<AccountService>();
        var scope2 = app.Services.CreateScope();
        var accSvc = scope2.ServiceProvider.GetRequiredService<AccountService>();
        var accDb = scope2.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var ownerUser = await accDb.Users.FirstAsync(u => u.UserName == "owner");
        var ownerActor = new Actor(ownerUser.Id, ownerUser.UserName, ownerUser.Role, "اختبار", ownerUser.OfficeId);
        var seeded = await accSvc.SeedAsync(ownerActor);
        Assert.True(seeded.Succeeded, seeded.Error);
        var html2 = await (await client.GetAsync("/Accounting/Accounts")).Content.ReadAsStringAsync();
        Assert.Contains("إضافة الدليل الجاهز", html2);
    }

    [Fact(DisplayName = "بوليصات الشحن: الصفحة تُفتح 200 وفيها البوليصة (قفل عطل الحيّة ٢٥ ديسمبر)")]
    public async Task Shipments_Page_Renders_With_Rows()
    {
        using var app = new WebApp();
        var (_, _, officeId) = await SeedAsync(app);
        var client = await LoginAsync(app, "owner", OwnerPassword);

        int shipmentId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var owner = await db.Users.FirstAsync(u => u.UserName == "owner");
            var sh = new CodeBus.Core.Domain.Shipment
            {
                Code = "SH-TEST-0001", SenderName = "مرسل تجريبي", SenderPhone = "01000000001",
                ReceiverName = "مستلم تجريبي", ReceiverPhone = "01000000002", Pieces = 2, Amount = 150m,
                IsPaid = true, AtUtc = DateTime.UtcNow, OfficeId = officeId, UserId = owner.Id, Status = "loaded"
            };
            db.Shipments.Add(sh);
            await db.SaveChangesAsync();
            shipmentId = sh.Id;
        }

        var response = await client.GetAsync("/Shipments");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("بوليصات الشحن", html);
        Assert.Contains("SH-TEST-0001", html);
        Assert.True(shipmentId > 0);
    }

    [Fact(DisplayName = "المقاعد المتاحة: المقعد المتاح رابط يفتح البيع على المقعد نفسه، والمباع بلا رابط")]
    public async Task Seats_Grid_Free_Seat_Links_To_Booking()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var booking = scope.ServiceProvider.GetRequiredService<BookingService>();
            var owner = await db.Users.FirstAsync(u => u.Role == Role.Owner, CancellationToken.None);
            var actor = new Actor(owner.Id, owner.UserName, Role.Owner, "اختبار", null);
            var booked = await booking.BookSeatAsync(new BookSeatRequest
            {
                TripId = tripId, SeatNumber = 5, PassengerName = "راكب", PassengerPhone = "01000000000"
            }, actor);
            Assert.True(booked.Succeeded, booked.Error);
        }

        var client = await LoginAsync(app, "owner", OwnerPassword);
        var html = await (await client.GetAsync("/Trips/Seats")).Content.ReadAsStringAsync();

        // المقعد المباع (5) لا رابط له، ومقعد متاح (6) له رابط يفتح البيع على المقعد نفسه.
        Assert.DoesNotContain($"href=\"/Trips/Details/{tripId}?seat=5#book\"", html);
        Assert.Contains($"/Trips/Details/{tripId}?seat=6#book", html);
    }

    [Fact(DisplayName = "الصفحة العامة /book: تُفتح بلا تسجيل دخول، تعرض الرحلة المفتوحة فقط، وبلا أي بيانات راكب")]
    public async Task Public_Book_Page_Is_Anonymous_And_Safe()
    {
        using var app = new WebApp();
        var (tripId, _, _) = await SeedAsync(app);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            var trip = await db.Trips.FirstAsync(t => t.Id == tripId, CancellationToken.None);
            trip.Bookable = true;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        using var client = app.CreateClient(); // بلا تسجيل دخول
        var response = await client.GetAsync("/book");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("حجز الراكب", html);
        Assert.Contains("احجز مقعدك", html);
        Assert.Contains("السعر", html);
        Assert.Contains("المقاعد المتبقية", html);
        // لا بيانات راكب ولا مبالغ داخلية
        Assert.DoesNotContain("اسم الراكب", html);
        Assert.DoesNotContain("المدفوع", html);
        Assert.DoesNotContain("الخزينة", html);
    }

    [Fact(DisplayName = "التكرار: إنشاء رحلة بـ٣ رحلات كل يوم يُنشئ ٣ رحلات فعلية على ٣ أيام متتالية")]
    public async Task Create_Trip_With_Repeat_Makes_Three()
    {
        using var app = new WebApp();
        var (_, _, officeId) = await SeedAsync(app);
        var client = await LoginAsync(app, "owner", OwnerPassword);
        var token = await TokenAsync(client, "/Trips/Create");

        int busId, driverId;
        using (var scope0 = app.Services.CreateScope())
        {
            var db0 = scope0.ServiceProvider.GetRequiredService<CodeBusDbContext>();
            busId = await db0.Buses.Select(b => b.Id).FirstAsync();
            driverId = await db0.Drivers.Select(d => d.Id).FirstAsync();
        }
        var date = DateTime.UtcNow.AddDays(40).ToString("yyyy-MM-dd");
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["LineName"] = "خط التكرار", ["OriginCity"] = "سوهاج", ["DestinationCity"] = "طهطا",
            ["Date"] = date, ["Time"] = "09:00", ["DurationMinutes"] = "180",
            ["BusNumber"] = "736", ["SeatCapacity"] = "50", ["TicketPrice"] = "370",
            ["OfficeId"] = officeId.ToString(),
            ["BusId"] = busId.ToString(), ["DriverId"] = driverId.ToString(),
            ["RepeatCount"] = "3", ["RepeatMode"] = "1"
        };
        var response = await client.PostAsync("/Trips/Create", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
        var created = await db.Trips.Where(t => t.LineName == "خط التكرار").Select(t => t.DepartureAtUtc).ToListAsync();
        Assert.Equal(3, created.Count);
        Assert.Equal(3, created.Select(d => Fmt.Date(d)).Distinct().Count());
    }
}
