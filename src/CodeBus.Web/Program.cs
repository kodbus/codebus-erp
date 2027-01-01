using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using CodeBus.Core.Data;
using CodeBus.Core.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

// ═══ تثبيت التنسيق صراحةً (قرار المالك ٢٥ ديسمبر): أُلغيت InvariantGlobalization لأن SqlClient يحتاج ثقافة حقيقية،
// فنُثبّت هنا ما كان يعطيه الوضع المتغيّر بالضبط: أرقام وتواريخ بصيغة invariant (لاتينية، يوم/شهر/سنة)
// وواجهة عربية. لا يتغيّر شكل الأرقام الذي يراه الموظف.
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
try { System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new System.Globalization.CultureInfo("ar-EG"); }
catch { /* الوضع المتغيّر (اختبارات) لا يعرف ثقافات مسماة */ }

var builder = WebApplication.CreateBuilder(args);

// عطل ٢٦ ديسمبر: رسائل التحقق كانت تظهر مرتين (عربية من الخدمة + إنجليزية تلقائية من الإطار).
// نُلغي «الإلزام الضمني» للحقول النصية غير القابلة للعدم، فتبقى رسائلنا العربية وحدها مرة واحدة.
builder.Services.AddControllersWithViews(o =>
{
    o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    // أمر main ٢٧ ديسمبر: لا رسالة تحقق إنجليزية تظهر بجانب العربية في أي شاشة.
    o.Filters.Add<CodeBus.Web.Infrastructure.ArabicValidationFilter>();
    // إصلاح ١ يناير ٢٠٢٧: خانة رقم تُكتب بالأرقام العربية (٠-٩) كانت تُقرأ كـ«لا قيمة» فيُسقط الحقل
    // ويقول «لا تغيير — لم يُعدَّل أي حقل». هذا المُبدِّل يبدّل الأرقام قبل القراءة، لكل حقول الأرقام.
    o.ModelBinderProviders.Insert(0, new CodeBus.Web.Infrastructure.DigitsModelBinderProvider());
});

// سرعة فتح الشاشات (طلب المالك ٢٧ ديسمبر): ضغط الردود (Brotli ثم Gzip) — صفحات HTML هنا ~٣٠–٥٠ ك.ب
// على استضافة مشتركة، والضغط يقلّلها إلى أقل من الربع بلا أي تغيير في المحتوى.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    o.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "image/svg+xml", "application/manifest+json", "application/json", "text/html", "text/plain"
    });
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(
    o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
// بثّ فوري للتغييرات إلى كل المتصفحات المفتوحة (طلب المالك: نفس الثانية).
builder.Services.AddSignalR();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.RevisionBroadcaster>();

// إخراج العربية كما هي في صفحات HTML بدل رموز رقمية، مع بقاء تعقيم كل ما يُعرض.
builder.Services.AddSingleton<HtmlEncoder>(HtmlEncoder.Create(UnicodeRanges.All));

// البند ٣ (حماية): تحديد الطلبات في الدقيقة لكل IP — حماية من الإغراق والتخمين،
// بحدود واسعة لا تُزعج العمل اليومي: ٣٠٠ طلب/دقيقة عامة، و٢٠ محاولة دخول/دقيقة، و٦٠ للمسارات العامة.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var path = ctx.Request.Path.Value ?? string.Empty;
        if (path.StartsWith("/Account/Login", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("login:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        if (path.StartsWith("/PublicBooking", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/Track", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("public:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // عطل ٢٦ ديسمبر: الملفات الساكنة وقناة البث لا تُحسب على الموظف. صفحة واحدة تطلب عشرات الملفات،
        // فكان الحد ٣٠٠ في الدقيقة يقطع مكتبًا كاملًا خلف عنوان واحد ويُظهر «طلبات كثيرة» بدل الصفحة.
        if (path.StartsWith("/css", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/js", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/img", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/lib", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/manifest", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/live", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetNoLimiter("static:" + ip);
        // سقف صفحات أعلى بكثير: يكفي لمكتب كامل خلف عنوان واحد، ويبقى حماية من الإغراق.
        return RateLimitPartition.GetFixedWindowLimiter("all:" + ip,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 3000, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "text/html; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "<!doctype html><html lang=\"ar\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>طلبات كثيرة</title></head>" +
            "<body style=\"font-family:system-ui,Segoe UI,Tahoma;background:#f6f7fb;color:#1f2937;padding:32px\">" +
            "<h2>طلبات كثيرة في وقت قصير</h2><p>انتظر دقيقة ثم أعد المحاولة. لم يتغيّر شيء في بياناتك.</p></body></html>", token);
    };
});
// عدّاد أداء الخادم: حلقة ذاكرة صغيرة، بلا كتابة في قاعدة البيانات.
builder.Services.AddSingleton<CodeBus.Web.Infrastructure.PerfTracker>();

// قاعدة البيانات: النوع ونص الاتصال من appsettings فقط.
var provider = DatabaseSetup.ReadProvider(builder.Configuration);
var connectionString = DatabaseSetup.ReadConnectionString(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddDbContext<CodeBusDbContext>(options => DatabaseSetup.Configure(options, provider, connectionString));

// مفاتيح تشفير الكوكيز تُحفظ على القرص: إعادة تشغيل التطبيق لم تكن تُخرج الموظفين من حساباتهم.
// أمر main ٢٩ ديسمبر: المفاتيح خارج مجلد النشر نفسه حتى لا تُفقد بنشرة أو استبدال ملفات.
// الترتيب: متغيّر بيئة، ثم مجلد /private (خارج wwwroot)، ثم App_Data داخل التطبيق كخطة أخيرة.
var keysDir = Environment.GetEnvironmentVariable("CODEBUS_KEYS_DIR");
if (string.IsNullOrWhiteSpace(keysDir))
{
    foreach (var candidate in new[]
             {
                 Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "private", "codebus-keys")),
                 Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "App_Data", "keys"))
             })
    {
        try { Directory.CreateDirectory(candidate); keysDir = candidate; break; } catch { }
    }
}
if (string.IsNullOrWhiteSpace(keysDir)) keysDir = Path.Combine(Path.GetTempPath(), "codebus-keys");
try { Directory.CreateDirectory(keysDir); } catch { }
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(keysDir))
    .SetApplicationName("codebus");

builder.Services.AddScoped<IAppClock, SystemClock>();
// بتروآب: بيانات الدخول مشفَّرة (DataProtection بمفاتيح على القرص) والجالب بجلسة محفوظة.
builder.Services.AddScoped<CodeBus.Web.Infrastructure.PetroAppCredentials>();
builder.Services.AddSingleton<CodeBus.Web.Infrastructure.PetroAppKick>();
builder.Services.AddSingleton<CodeBus.Web.Infrastructure.PushRateLimiter>();
builder.Services.AddScoped<CodeBus.Web.Infrastructure.PetroAppLinkCode>();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.PetroAppCollector>();
builder.Services.AddHttpClient<CodeBus.Web.Infrastructure.PetroAppFetcher>();

// أمر المالك ٢٨ ديسمبر: أداة دفع جلسة بتروآب تعمل من صفحة البوابة نفسها (app.petroappeg.com)،
// فتحتاج سياسة CORS ضيقة لهذا المصدر وحده، ولرأس المفتاح X-Api-Key، ولطلب POST فقط.
builder.Services.AddCors(o => o.AddPolicy("petroapp-push", b => b
    .WithOrigins("https://app.petroappeg.com")
    .WithMethods("POST", "OPTIONS")
    .WithHeaders("Content-Type", "X-Api-Key")
    .WithExposedHeaders("Content-Type")));
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<CodeBus.Core.Services.OfficeAccountsService>();
builder.Services.AddScoped<CodeBus.Core.Services.AccountService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<TripService>();
builder.Services.AddScoped<CodeBus.Core.Services.GlobalSearchService>();
builder.Services.AddScoped<CodeBus.Core.Services.OfficeComparisonService>();
builder.Services.AddScoped<CodeBus.Core.Services.NotificationService>();
builder.Services.AddScoped<CodeBus.Core.Services.NightlyReportService>();
builder.Services.AddScoped<CodeBus.Core.Services.SettingsService>();
builder.Services.AddScoped<CodeBus.Core.Services.SystemStatusService>();
builder.Services.AddScoped<CodeBus.Core.Services.SelfCheckService>();
// «المتصلون الآن»: خدمة الحضور تُسجَّل قبل الوسيط الذي يستخدمها، وإلا فشل كل طلب.
builder.Services.AddScoped<CodeBus.Core.Services.PresenceService>();
builder.Services.AddScoped<CodeBus.Core.Services.HoldService>();
builder.Services.AddScoped<CodeBus.Core.Services.ShiftService>();
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<CodeBus.Core.Services.OfflineQueueService>();
builder.Services.AddScoped<TreasuryService>();
builder.Services.AddScoped<CodeBus.Core.Services.ScheduleService>();
builder.Services.AddScoped<OfficeService>();
builder.Services.AddScoped<CashBoxService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<FleetService>();
builder.Services.AddScoped<PreventiveService>();
builder.Services.AddScoped<TireService>();
builder.Services.AddScoped<CodeBus.Core.Services.LineTemplateService>();
builder.Services.AddScoped<CodeBus.Core.Services.TripMergeSuggestionService>();
builder.Services.AddScoped<SubscriptionService>();
builder.Services.AddScoped<TrackingService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<EntityReportService>();
builder.Services.AddScoped<FuelFillService>();
builder.Services.AddScoped<CodeBus.Core.Services.CollectionService>();
builder.Services.AddScoped<CodeBus.Core.Services.AccountingService>();
builder.Services.AddScoped<CodeBus.Core.Services.AttendanceService>();
builder.Services.AddScoped<CodeBus.Core.Services.PayrollService>();
builder.Services.AddScoped<CodeBus.Core.Services.SalesInvoiceService>();
builder.Services.AddScoped<CodeBus.Core.Services.QuoteService>();
builder.Services.AddScoped<CodeBus.Core.Services.CreditNoteService>();
builder.Services.AddScoped<CodeBus.Core.Services.FollowUpService>();
builder.Services.AddScoped<CodeBus.Core.Services.BarcodeService>();
builder.Services.AddScoped<CodeBus.Core.Services.PurchaseOrderService>();
builder.Services.AddScoped<CodeBus.Core.Services.ItemRefService>();
builder.Services.AddScoped<CodeBus.Core.Services.ShiftPlanService>();
builder.Services.AddScoped<CodeBus.Core.Services.TeamService>();
builder.Services.AddScoped<CodeBus.Core.Services.EmployeeDocService>();
builder.Services.AddScoped<CodeBus.Core.Services.HolidayService>();
builder.Services.AddScoped<CodeBus.Core.Services.FingerprintService>();
builder.Services.AddScoped<CodeBus.Core.Services.EndOfServiceService>();
builder.Services.AddScoped<CodeBus.Core.Services.BonusService>();
builder.Services.AddScoped<CodeBus.Core.Services.AgentService>();
builder.Services.AddScoped<CodeBus.Core.Services.SupervisorService>();
builder.Services.AddScoped<CodeBus.Core.Services.BackupService>();
builder.Services.AddScoped<CodeBus.Core.Services.DataResetService>();
builder.Services.AddScoped<CodeBus.Core.Services.TripPurgeService>();
// أمر المالك ٣:٢٤ ص: أسرار قاعدة البيانات (مفتاح Google Drive) تُخزَّن مشفّرة بمفاتيح الموقع.
builder.Services.AddSingleton<CodeBus.Core.Services.ISecretProtector, CodeBus.Web.Infrastructure.DataProtectionSecretProtector>();
builder.Services.AddScoped<CodeBus.Core.Services.DriveBackupService>();
builder.Services.AddScoped<CodeBus.Core.Services.AutoBackupService>();
builder.Services.AddScoped<CodeBus.Core.Services.TicketArchiveService>();
builder.Services.AddScoped<CodeBus.Core.Services.HealthCheckService>();
builder.Services.AddScoped<CodeBus.Core.Services.TreasuryPostingService>();
builder.Services.AddScoped<CodeBus.Core.Services.FinancialStatementsService>();
builder.Services.AddScoped<CodeBus.Core.Services.FiscalYearService>();
builder.Services.AddScoped<CodeBus.Core.Services.ApprovalService>();
builder.Services.AddScoped<CodeBus.Core.Services.EmployeePortalService>();
builder.Services.AddScoped<CodeBus.Core.Services.CancellationService>();
builder.Services.AddScoped<CodeBus.Core.Services.UnpostedService>();
builder.Services.AddScoped<CodeBus.Core.Services.ReconSettlementService>();
builder.Services.AddScoped<CodeBus.Core.Services.ReferenceDataService>();
builder.Services.AddScoped<CodeBus.Core.Services.SeatMarketService>();
builder.Services.AddScoped<CodeBus.Core.Services.ReviewService>();
builder.Services.AddScoped<CodeBus.Core.Services.TicketMoveService>();
builder.Services.AddScoped<CodeBus.Core.Services.EmployeeTreasuryService>();
builder.Services.AddScoped<CodeBus.Core.Services.OperationsService>();
builder.Services.AddScoped<CodeBus.Core.Services.MenuCountersService>();
builder.Services.AddScoped<CodeBus.Core.Services.FavoritesService>();
builder.Services.AddScoped<CodeBus.Core.Services.UiPrefsService>();
builder.Services.AddScoped<CodeBus.Core.Services.UserNotificationService>();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.TreasuryPostingWorker>();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.AutoBackupWorker>();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.NightlyReportWorker>();
// البند ٣ (أمر المالك ٣١ ديسمبر): فحص وضع القراءة فقط التلقائي بعد انتهاء اليوم.
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.ReadOnlyModeWorker>();
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.HealthCheckWorker>();
builder.Services.AddScoped<CodeBus.Core.Services.CustomerService>();
builder.Services.AddScoped<CodeBus.Core.Services.ExpenseService>();
builder.Services.AddScoped<CodeBus.Core.Services.RouteService>();
builder.Services.AddScoped<CodeBus.Core.Services.PartService>();
builder.Services.AddScoped<CodeBus.Core.Services.SupplierService>();
builder.Services.AddScoped<CodeBus.Core.Services.PurchaseInvoiceService>();
builder.Services.AddScoped<CodeBus.Core.Services.ShipmentService>();
// تنبيه المالك على الحركة الحساسة (الفكرة ٢، أمر المالك ٢٧ ديسمبر).
builder.Services.AddScoped<CodeBus.Core.Services.AlertService>();
builder.Services.AddScoped<CodeBus.Core.Services.MyDayService>();
builder.Services.AddScoped<CodeBus.Core.Services.DayLockService>();
builder.Services.AddScoped<CodeBus.Core.Services.ReadOnlyModeService>();
// تتبّع الحافلات من أجهزة eTrack (أمر المالك ٢٧ ديسمبر): عميل قراءة فقط + إعدادات مشفّرة + مزامنة خلفية.
builder.Services.AddSingleton<CodeBus.Core.Services.ISecretBox, CodeBus.Web.Infrastructure.DataProtectionSecretBox>();
builder.Services.AddSingleton<CodeBus.Core.Services.ETrackClient>();
// عناوين قابلة للضبط من الإعدادات (تسمح بتشغيل معاينة على مزوّد وهمي محلي بلا لمس حساب المزوّد).
builder.Services.AddSingleton(sp => new CodeBus.Core.Services.ETrackInternalClient(
    null, builder.Configuration["Tracking:InternalBaseUrl"]));
builder.Services.AddSingleton(sp => new CodeBus.Core.Services.ETrackClient(
    null, builder.Configuration["Tracking:OfficialBaseUrl"]));
builder.Services.AddScoped<CodeBus.Core.Services.ETrackSettingsService>();
builder.Services.AddScoped<CodeBus.Core.Services.ETrackService>();
builder.Services.AddScoped<CodeBus.Core.Services.TrackingOilAlertService>();
builder.Services.AddScoped<CodeBus.Core.Services.TrackingGuardService>();
builder.Services.AddScoped<CodeBus.Core.Services.BookingDraftService>();
// بعد كل مزامنة ناجحة: فحص عتبة الزيت (تنبيه فقط، قرار المالك ٢٧ ديسمبر).
builder.Services.AddScoped<CodeBus.Core.Services.ETrackService>(sp =>
{
    var svc = new CodeBus.Core.Services.ETrackService(
        sp.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>(),
        sp.GetRequiredService<CodeBus.Core.Services.IAppClock>(),
        sp.GetRequiredService<CodeBus.Core.Services.ETrackSettingsService>(),
        sp.GetRequiredService<CodeBus.Core.Services.ETrackClient>(),
        sp.GetRequiredService<CodeBus.Core.Services.ETrackInternalClient>());
    var oil = sp.GetRequiredService<CodeBus.Core.Services.TrackingOilAlertService>();
    var guard = sp.GetRequiredService<CodeBus.Core.Services.TrackingGuardService>();
    // بعد كل مزامنة: عتبة الزيت + حارس التتبّع (بطارية · سرعة · لم تتحرك) — تنبيهات فقط بلا أي كتابة في بيانات التشغيل.
    svc.AfterSyncOilCheck = async ct => await oil.CheckAsync(ct) + await guard.CheckAsync(ct);
    return svc;
});
builder.Services.AddHostedService<CodeBus.Web.Infrastructure.ETrackWorker>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/Denied";
        options.Cookie.Name = "CodeBus.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.SlidingExpiration = true;
        // الحماية (٢٦ ديسمبر): الكوكي لا تُرسل إلا عبر HTTPS، حتى لو جاء طلب بـhttp.
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    });

    builder.Services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.Always);

    // الحماية (٢٦ ديسمبر): خلف IIS نقرأ IP العميل الحقيقي من ترويسات الوكيل، وإلا صار الحد لكل الخادم.
    builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                            | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.KnownNetworks.Clear();
        o.KnownProxies.Clear();
    });

builder.Services.AddScoped<CodeBus.Core.Services.TrainerLinkService>();

builder.Services.AddAuthorization();

// الحماية (٢٦ ديسمبر): حالة التهيئة — فشلها لا يُسقط الموقع، بل يُخدم بردّ عربي واضح ٥٠٣.
builder.Services.AddSingleton<CodeBus.Web.Infrastructure.StartupState>();
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");

var app = builder.Build();

// بوابة التهيئة: لا شاشة تعمل قبل نجاح التهيئة، والردّ عربي واضح بلا نص قاعدة خام.
app.Use(async (ctx, next) =>
{
    var st = ctx.RequestServices.GetRequiredService<CodeBus.Web.Infrastructure.StartupState>();
    if (!st.Ok)
    {
        ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        var reason = System.Net.WebUtility.HtmlEncode(st.Error ?? "سبب غير معروف");
        await ctx.Response.WriteAsync($@"<!doctype html><html lang=""ar"" dir=""rtl""><head><meta charset=""utf-8""><title>البرنامج لم يكمل التهيئة</title></head>
<body style=""font-family:system-ui,Segoe UI,Tahoma;background:#f6f7fb;color:#1f2937;padding:32px"">
<h2 style=""margin:0 0 8px"">البرنامج لم يكمل التهيئة</h2>
<p>لم يتغيّر شيء في بياناتك. أبلغ الإدارة بهذه الرسالة:</p>
<pre style=""background:#fff;border:1px solid #e5e7eb;border-radius:8px;padding:12px;white-space:pre-wrap;direction:ltr;text-align:left"">{reason}</pre>
</body></html>");
        return;
    }
    await next();
});


// بطاقة «حال النظام» (طلب المالك ٢٧ ديسمبر): كل استثناء غير معالج أو استجابة 500 تُكتب سطرًا واحدًا
// في جدول ErrorLogs — بلا أي بيانات شخصية غير مسار الصفحة واسم المستخدم. لا يُسقط التسجيل الطلب أبدًا.
app.Use(async (ctx, next) =>
{
    try
    {
        await next();
        if (ctx.Response.StatusCode >= 500 && !ctx.Response.HasStarted)
        {
            using var scope = ctx.RequestServices.CreateScope();
            var st = scope.ServiceProvider.GetService<CodeBus.Core.Services.SystemStatusService>();
            if (st is not null)
                await st.RecordAsync(ctx.User?.Identity?.Name, ctx.Request.Path, ctx.Request.Method, ctx.Response.StatusCode, null);
        }
    }
    catch (Exception ex)
    {
        try
        {
            using var scope = ctx.RequestServices.CreateScope();
            var st = scope.ServiceProvider.GetService<CodeBus.Core.Services.SystemStatusService>();
            if (st is not null)
                await st.RecordAsync(ctx.User?.Identity?.Name, ctx.Request.Path, ctx.Request.Method, 500, ex.Message);
        }
        catch { }
        throw;
    }
});

app.UseResponseCompression();

// أمر المالك ٢٩ ديسمبر (304472683): ضغط HTML ثابت لكل صفحة.
// الوسطية المدمجة كانت تُضغط بعض الصفحات وتترك أخرى خامة (يختلف بين الطلبات على الاستضافة المشتركة)،
// فهذه الوسطية تضغط بنفسها كل استجابة HTML/JSON لم تُضغط بعد، بنفس التكوين دائمًا.
app.Use(async (ctx, next) =>
{
    var ae = ctx.Request.Headers["Accept-Encoding"].ToString();
    var wantsBr = ae.Contains("br", StringComparison.OrdinalIgnoreCase);
    var wantsGzip = !wantsBr && ae.Contains("gzip", StringComparison.OrdinalIgnoreCase);
    if (!wantsBr && !wantsGzip) { await next(); return; }

    var original = ctx.Response.Body;
    using var buffer = new MemoryStream();
    ctx.Response.Body = buffer;
    try
    {
        await next();
    }
    finally
    {
        ctx.Response.Body = original;
    }

    var contentType = ctx.Response.ContentType ?? string.Empty;
    var compressible = contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
        || contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
        || contentType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase)
        || contentType.StartsWith("text/css", StringComparison.OrdinalIgnoreCase)
        || contentType.StartsWith("application/javascript", StringComparison.OrdinalIgnoreCase);

    var alreadyEncoded = ctx.Response.Headers.ContainsKey("Content-Encoding");
    var isRedirect = ctx.Response.StatusCode >= 300 && ctx.Response.StatusCode < 400;
    var hasFile = ctx.Response.Headers.ContainsKey("Content-Disposition");

    if (!compressible || alreadyEncoded || isRedirect || hasFile || buffer.Length < 512)
    {
        buffer.Position = 0;
        await buffer.CopyToAsync(original);
        return;
    }

    buffer.Position = 0;
    using var output = new MemoryStream();
    if (wantsBr)
    {
        using (var br = new System.IO.Compression.BrotliStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            await buffer.CopyToAsync(br);
        ctx.Response.Headers["Content-Encoding"] = "br";
    }
    else
    {
        using (var gz = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            await buffer.CopyToAsync(gz);
        ctx.Response.Headers["Content-Encoding"] = "gzip";
    }
    ctx.Response.Headers["Vary"] = "Accept-Encoding";
    ctx.Response.Headers.Remove("Content-Length");
    ctx.Response.ContentLength = null;
    await original.WriteAsync(output.ToArray());
});
app.UseRateLimiter();

// تجهيز مولّد الـPDF وتحميل الخط العربي المضمّن.
CodeBus.Web.Pdf.CodeBusPdf.Initialize(app.Environment.ContentRootPath);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // أي 404/403 بلا جسم: صفحة عربية واضحة بدل شاشة فارغة (أمر main ٢٦ ديسمبر).
    app.UseStatusCodePagesWithReExecute("/Denied", "?code={0}");
    // تشخيص مؤقت (٢٥ ديسمبر): يكتب أي استثناء غير معالج إلى App_Data/diag.log ليُقرأ بلا سجلات سيرفر.
    app.Use(async (ctx, next) =>
    {
        try { await next(); }
        catch (Exception ex)
        {
            try
            {
                var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data");
                System.IO.Directory.CreateDirectory(dir);
                // رقم مرجعي يظهر للمستخدم في صفحة الخطأ ويُكتب في السجل، فتُربط الشكوى بالاستثناء.
                var reference = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
                ctx.Items["ErrorRef"] = reference;
                var line = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] ref={reference} user={ctx.User?.Identity?.Name ?? "-"} {ctx.Request.Path}{ctx.Request.QueryString}\n{ex}\n\n";
                await System.IO.File.AppendAllTextAsync(System.IO.Path.Combine(dir, "diag.log"), line);
            }
            catch { }
            throw;
        }
    });
    // أمر المالك ٣:٠٩ ص: إن سقطت قاعدة البيانات أثناء العمل تظهر صفحة عربية واضحة بدل صفحة الخطأ العامة،
    // ولا تُفقد بيانات النموذج: الصفحة تعيد نفس المدخلات مع زر «أعد المحاولة» (POST يعيد الإرسال).
    app.Use(async (ctx, next) =>
    {
        try { await next(); }
        catch (Exception ex) when (IsDatabaseDown(ex))
        {
            var at = CodeBus.Core.Services.Fmt.ToCairo(DateTime.UtcNow).ToString("HH:mm:ss");
            try
            {
                var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "App_Data");
                System.IO.Directory.CreateDirectory(dir);
                await System.IO.File.AppendAllTextAsync(System.IO.Path.Combine(dir, "diag.log"),
                    $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] DB-DOWN {ctx.Request.Path}\n{ex}\n\n");
            }
            catch { }
            ctx.Response.Clear();
            ctx.Response.StatusCode = 503;
            ctx.Response.Headers["Retry-After"] = "60";
            ctx.Response.ContentType = "text/html; charset=utf-8";
            var retry = ctx.Request.Method == "POST" ? "إعادة الإرسال لم تُنفَّذ — لم يُحفظ شيء، ويمكنك المحاولة بعد دقيقة." : "";
            var html = $@"<!DOCTYPE html><html lang=""ar"" dir=""rtl""><head><meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>كود باص — صيانة</title>
<style>body{{font-family:""Segoe UI"",Tahoma,sans-serif;background:#0f172a;color:#e2e8f0;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;padding:16px}}
.c{{background:#1e293b;border-radius:18px;padding:26px 20px;max-width:480px;text-align:center;box-shadow:0 10px 30px rgba(0,0,0,.4)}}
h1{{font-size:21px;margin:0 0 12px}}p{{line-height:1.9;color:#cbd5e1;margin:8px 0}}
.t{{margin-top:16px;font-size:13px;color:#94a3b8}}a.btn{{display:inline-block;margin-top:16px;background:#2563eb;color:#fff;text-decoration:none;border-radius:12px;padding:12px 22px;font-weight:700}}</style></head>
<body><div class=""c""><h1>الموقع تحت الصيانة</h1>
<p>تعذّر الوصول إلى البيانات الآن، فلم يُنفَّذ أي حفظ أو بيع.</p>
<p>{(string.IsNullOrEmpty(retry) ? "حاول بعد دقيقة." : retry)}</p>
<p>وقت المحاولة: <b>{at}</b> (بتوقيت القاهرة)</p>
<a class=""btn"" href=""{ctx.Request.Path}{ctx.Request.QueryString}"">أعد المحاولة</a>
<div class=""t"">كود باص — إدارة شركة النقل الجماعي</div></div></body></html>";
            await ctx.Response.WriteAsync(html);
        }
    });
    app.UseHsts();
}

/// <summary>هل الاستثناء سببه تعذّر الوصول إلى قاعدة البيانات؟</summary>
static bool IsDatabaseDown(Exception ex)
{
    for (var e = ex; e is not null; e = e.InnerException)
    {
        var n = e.GetType().Name;
        if (n.Contains("SqlException", StringComparison.Ordinal) || n.Contains("SqliteException", StringComparison.Ordinal)
            || n.Contains("DbException", StringComparison.Ordinal) || n.Contains("DbUpdateException", StringComparison.Ordinal)
            || n.Contains("NpgsqlException", StringComparison.Ordinal)) return true;
        if (e is TimeoutException) return true;
    }
    return false;
}

// أمر المالك ٢٥ ديسمبر: فرض HTTPS وترويسات أمنية على كل استجابة.
app.Use(async (ctx, next) =>
{
    if (string.Equals(ctx.Request.Scheme, "http", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase))
    {
        var https = "https://" + ctx.Request.Host + ctx.Request.Path + ctx.Request.QueryString;
        ctx.Response.Redirect(https, permanent: true);
        return;
    }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    ctx.Response.Headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
    await next();
});

var staticTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
staticTypes.Mappings[".webmanifest"] = "application/manifest+json";
// تنزيل تطبيق الأندرويد من الموقع مباشرة (/dl/CodeBus.apk)
staticTypes.Mappings[".apk"] = "application/vnd.android.package-archive";
{
    var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
    CodeBus.Core.Data.DbCommandCounter.Sink = n =>
    {
        if (accessor.HttpContext is { } c) c.Items["dbcmds"] = n;
    };
}
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = staticTypes,
    // أمر المالك ٢٩ ديسمبر (304472683): الملفات الثابتة تُخزَّن سنة كاملة في المتصفح.
    // روابطها مؤرشفة بـasp-append-version، فأي تغيير يغيّر الرابط نفسه.
    OnPrepareResponse = ctx =>
    {
        var path = ctx.Context.Request.Path.Value ?? "";
        var longLived = path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/img/", StringComparison.OrdinalIgnoreCase);
        ctx.Context.Response.Headers["Cache-Control"] = longLived
            ? "public,max-age=31536000,immutable"
            : "public,max-age=3600";
        ctx.Context.Response.Headers["Vary"] = "Accept-Encoding";
    }
});
// عدّاد استعلامات لكل طلب (تشخيص الأداء): يُصفَّر عند البداية ويُكتب في ترويسة الاستجابة.
app.Use(async (ctx, next) =>
{
    CodeBus.Core.Data.DbCommandCounter.Reset();
    ctx.Response.OnStarting(() =>
    {
        ctx.Response.Headers["X-Db-Commands"] = (ctx.Items["dbcmds"] as int? ?? 0).ToString();
        return Task.CompletedTask;
    });
    await next();
});
// قياس زمن تنفيذ كل طلب على الخادم (يستثني الملفات الساكنة والبثّ الحيّ).
app.Use(async (ctx, next) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    await next();
    sw.Stop();
    var path = ctx.Request.Path.Value ?? "/";
    if (path.StartsWith("/css", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/js", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/img", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/dl", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/lib", StringComparison.OrdinalIgnoreCase))
        return;
    ctx.RequestServices.GetService<CodeBus.Web.Infrastructure.PerfTracker>()
        ?.Add(new CodeBus.Web.Infrastructure.PerfSample(path, sw.Elapsed.TotalMilliseconds, DateTime.UtcNow, ctx.Response.StatusCode));
});

app.UseRouting();
app.UseCors("petroapp-push");
app.UseForwardedHeaders();

// الحماية (٢٦ ديسمبر): حد محاولات الدخول لكل عنوان IP — ٥ في الدقيقة ثم 429.
// يعمل مع قفل الحساب (٥ محاولات) فلا يُستخدم البرنامج لتخمين كلمات المرور.
{
    var hits = new System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, DateTime Window)>();
    app.Use(async (ctx, next) =>
    {
        var isLogin = ctx.Request.Path.StartsWithSegments("/Account/Login", StringComparison.OrdinalIgnoreCase)
                      && HttpMethods.IsPost(ctx.Request.Method);
        if (isLogin)
        {
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var now = DateTime.UtcNow;
            var entry = hits.AddOrUpdate(ip, _ => (1, now), (_, old) =>
                (now - old.Window).TotalMinutes >= 1 ? (1, now) : (old.Count + 1, old.Window));
            if (entry.Count > 5)
            {
                ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.WriteAsync("<div dir=\"rtl\" style=\"font-family:system-ui;padding:24px\">محاولات دخول كثيرة من هذا الجهاز. انتظر دقيقة ثم حاول مرة أخرى.</div>");
                return;
            }
        }
        await next();
    });
}

app.UseAuthentication();
app.UseMiddleware<CodeBus.Web.Infrastructure.OfficeScopeMiddleware>();
app.UseMiddleware<CodeBus.Web.Infrastructure.TrainerSessionMiddleware>();
// لا تُحفظ صفحات HTML في المتصفح: كل طلب يرى ما يعمل على السيرفر الآن.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
    ctx.Response.Headers["Pragma"] = "no-cache";
    await next();
});

app.UseAuthorization();

app.UseAuthentication();
app.UseMiddleware<CodeBus.Web.Infrastructure.OfficeScopeMiddleware>();
// لا تُحفظ صفحات HTML في المتصفح: كل طلب يرى ما يعمل على السيرفر الآن.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
    ctx.Response.Headers["Pragma"] = "no-cache";
    await next();
});

app.UseAuthorization();
app.UseMiddleware<CodeBus.Web.Infrastructure.PresenceMiddleware>();

// ⛔ بوابة «إلزام تغيير كلمة المرور» أُزيلت نهائيًا (قرار المالك ٢٦ ديسمبر: «أنا من يغيّر»).
// لا يرى أي موظف شاشة تغيير كلمة مرور، ولا يستطيع تغييرها بنفسه.

app.MapHub<CodeBus.Web.Infrastructure.SyncHub>("/hubs/sync");
// بثّ فوري عند الكتابة نفسها (بلا انتظار أي استقصاء).
CodeBus.Core.Services.LiveHint.Publish = hint =>
{
    var hub = app.Services.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<CodeBus.Web.Infrastructure.SyncHub>>();
    _ = Microsoft.AspNetCore.SignalR.ClientProxyExtensions.SendAsync(hub.Clients.All, "changed", CodeBus.Core.Data.CodeBusDbContext.Revision, hint);
};

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// إنشاء قاعدة البيانات (إن لم تكن موجودة) وحساب المالك، ثم بيانات تجريبية عند الطلب.
// كل الكتلة داخل try: أي فشل تهيئة يُسجَّل ويُعرض كصفحة عربية ٥٠٣، ولا يقتل العملية (عطل ٥٠٠٫٣٠ في ٢٥ ديسمبر).
var startup = app.Services.GetRequiredService<CodeBus.Web.Infrastructure.StartupState>();
try
{
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CodeBusDbContext>();
    var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
    // أمر المالك ٣:٠٣ ص: لا يسقط التطبيق من انقطاع اتصال عابر — إعادة محاولة قبل الاستسلام.
    for (var attempt = 1; ; attempt++)
    {
        try { await DatabaseInitializer.InitializeAsync(db); break; }
        catch (Exception ex) when (attempt < 6)
        {
            app.Logger.LogWarning(ex, "تهيئة قاعدة البيانات: المحاولة {Attempt} فشلت — إعادة المحاولة بعد ٥ ثوان.", attempt);
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }

    // ترتيب المحطات الموحَّد (أمر المالك ٣١ ديسمبر): يُطبَّق على عمود الترتيب عند كل تشغيل،
    // فتصبح كل الشاشات التي تقرأ العمود على ترتيب خط واحد. لا يحذف محطة ولا يغيّر اسمًا.
    try
    {
        var (stUpdated, stUnlisted) = CodeBus.Core.Services.StationOrdering.ApplyCanonicalOrder(db);
        app.Logger.LogInformation("ترتيب المحطات: حُدِّث {Updated} محطة، و{Unlisted} غير مذكورة وُضعت في الآخر.", stUpdated, stUnlisted);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "تعذّر تطبيق ترتيب المحطات — الشاشات تعمل بترتيبها الحالي.");
    }

        // حارس المخطط (أمر main ٢٥ ديسمبر): أي عمود في النموذج غير موجود في القاعدة يُكتب في السجل
        // باسم جدوله وعموده عند كل تشغيل، بدل أن يظهر للمستخدم كخطأ 500 بلا سبب.
        try
        {
            using var guardScope = app.Services.CreateScope();
            var gdb = guardScope.ServiceProvider.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
            var miss = await CodeBus.Core.Data.SchemaGuard.MissingColumnsAsync(gdb);
            if (miss.Count > 0)
                app.Logger.LogError("{Guard}", CodeBus.Core.Data.SchemaGuard.Describe(miss));
            else
                app.Logger.LogInformation("حارس المخطط: كل أعمدة النموذج موجودة في قاعدة البيانات.");
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning("حارس المخطط لم يعمل: {Msg}", ex.Message);
        }
    // جدول الإعدادات يُنشأ بعد إنشاء قاعدة البيانات (وإلا أُنشئ ملف فارغ قبل الجداول).
    await scope.ServiceProvider.GetRequiredService<CodeBus.Core.Services.SettingsService>().EnsureTableAsync();
    await scope.ServiceProvider.GetRequiredService<CodeBus.Core.Services.HoldService>().EnsureTableAsync();
    await scope.ServiceProvider.GetRequiredService<CodeBus.Core.Services.ShiftService>().EnsureTableAsync();

    var seed = new SeedOptions
    {
        OwnerUserName = app.Configuration["Seed:OwnerUserName"] ?? "owner",
        // لا كلمة مرور افتراضية في المصدر: إن لم تُضبط في الإعداد تُولَّد عشوائية ولا تُطبع.
        OwnerPassword = app.Configuration["Seed:OwnerPassword"]
                        ?? Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18)),
        OwnerFullName = app.Configuration["Seed:OwnerFullName"] ?? "مهندس محمود الكودي - مالك الشركة",
        // أمر المالك ٢٩ ديسمبر: لا بذر تجريبي في قاعدة المالك إطلاقًا. الافتراضي صار false،
        // ولا يعمل البذر حتى لو فُتح الإعداد على قاعدة فيها تاريخ (انظر DbSeeder).
        DemoData = app.Configuration.GetValue("Seed:DemoData", false)
    };
    await DbSeeder.SeedAsync(db, clock, seed);
}
    startup.Ok = true;
}
catch (Exception ex)
{
    // حادثة انقطاع ٢:٥٦ م: كان الخطأ يُبتلع فتُقلع العملية بقاعدة ناقصة. الآن يُسجَّل ويُرمى،
    // فيفشل التشغيل وتُسقط بوابة النشر النشرة بدل أن يظهر الموقع بعطب صامت.
    startup.Error = ex.GetBaseException().Message;
    app.Logger.LogCritical(ex, "فشلت تهيئة التطبيق — التشغيل يتوقف ولا يُبتلع الخطأ");
    throw;
}

// أمر المالك ٣:٠٣ ص: نقطة فحص صحة للمراقب — 200 مع حالة القاعدة ورقم البناء، بلا تسجيل دخول.
app.MapGet("/health", async (CodeBusDbContext db) =>
{
    var build = "—";
    try
    {
        var buildFile = System.IO.Path.Combine(AppContext.BaseDirectory, "build.txt");
        if (System.IO.File.Exists(buildFile)) build = System.IO.File.ReadAllText(buildFile).Trim();
    }
    catch { }
    var dbOk = false;
    string? dbError = null;
    try { dbOk = await db.Database.CanConnectAsync(); }
    catch (Exception ex) { dbError = ex.GetBaseException().Message; }
    return Results.Json(new
    {
        status = dbOk ? "ok" : "degraded",
        db = dbOk ? "ok" : "fail",
        db_error = dbError,
        build,
        time_utc = DateTime.UtcNow
    }, statusCode: dbOk ? 200 : 503);
}).AllowAnonymous();

app.Run();

public partial class Program { }
