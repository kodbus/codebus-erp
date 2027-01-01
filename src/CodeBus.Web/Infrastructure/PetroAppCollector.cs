using CodeBus.Core.Domain;
using CodeBus.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Web.Infrastructure;

/// <summary>إشارة الإيقاظ: أي طلب وارد (دفعة من منبّه خارجي، أو دفع جلسة) يوقظ الجالب فورًا بدل انتظار الفاصل.</summary>
public sealed class PetroAppKick
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Kick()
    {
        try { _signal.Release(); } catch (SemaphoreFullException) { /* إشارة معلّقة أصلًا */ }
    }

    public async Task<bool> WaitAsync(CancellationToken ct)
    {
        await _signal.WaitAsync(ct);
        return true;
    }
}

/// <summary>
/// الجالب التلقائي لبتروآب — مهمة داخلية في البرنامج نفسه (لا خدمة خارجية ولا منبّه مدفوع):
/// كل ١٥ دقيقة نهارًا (٦ ص – ١٢ م) وكل ساعة ليلًا، وتُوقَظ فورًا عند أي طلب وارد.
/// تتوقف تلقائيًا عند 401 أو رفض الجلسة، ولا تعود إلا بزر «جلب الآن» (Resume).
/// بلا جلسة مضبوطة لا تفعل شيئًا ولا تكتب خطأً متكررًا.
/// </summary>
public sealed class PetroAppCollector : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly PetroAppKick _kick;
    private readonly ILogger<PetroAppCollector> _log;

    public PetroAppCollector(IServiceScopeFactory scopes, PetroAppKick kick, ILogger<PetroAppCollector> log)
    {
        _scopes = scopes; _kick = kick; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
        await EnsureApiKeyAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogWarning(ex, "جالب بتروآب: فشلت دورة — تُعاد في الدورة القادمة."); }

            TimeSpan wait;
            try
            {
                using var scope = _scopes.CreateScope();
                var clock = scope.ServiceProvider.GetRequiredService<IAppClock>();
                wait = PetroAppStateService.IntervalFor(Fmt.ToCairo(clock.UtcNow));
            }
            catch { wait = TimeSpan.FromMinutes(15); }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(wait, linked.Token);
            var woke = _kick.WaitAsync(linked.Token);
            await Task.WhenAny(delay, woke);
            linked.Cancel();
            try { await Task.WhenAll(delay, woke); } catch { /* أيّهما انتهى أولًا */ }
        }
    }

    /// <summary>
    /// مفتاح نقطة الدفع يُولَّد مرة واحدة بقيمة عشوائية قوية ويُخزَّن **مشفَّرًا**.
    /// لا يُطبع ولا يُسجَّل ولا يظهر في أي شاشة ولا يُرسل في أي رسالة.
    /// </summary>
    private async Task EnsureApiKeyAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var creds = scope.ServiceProvider.GetRequiredService<PetroAppCredentials>();
            var s = await creds.GetSessionAsync(ct);
            if (s.ApiKey is not null && s.ApiKey.Length >= 20) return;
            var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
                .Replace("+", "").Replace("/", "").Replace("=", "");
            await creds.SaveAsync(null, null, key, null, ct);
        }
        catch (Exception ex) { _log.LogWarning(ex, "جالب بتروآب: تعذّر توليد مفتاح الدفع."); }
    }

    /// <summary>
    /// تنبيه المالك مرة واحدة كل ٦ ساعات لكل عنوان (أمر المالك ٢٨ ديسمبر): لا فشل صامت، ولا إغراق.
    /// </summary>
    private static async Task NotifyOnceAsync(CodeBus.Core.Data.CodeBusDbContext db, IAppClock clock,
        string title, string detail, CancellationToken ct)
    {
        try
        {
            var since = clock.UtcNow.AddHours(-6);
            var dup = await db.OwnerNotifications.AsNoTracking()
                .AnyAsync(n => n.Kind == "petroapp" && n.Title == title && n.AtUtc >= since, ct);
            if (dup) return;
            await new NotificationService(db, clock).RaiseAsync("petroapp", title, detail, null, ct);
            await db.SaveChangesAsync(ct);
        }
        catch { /* التنبيه لا يُسقط الجالب */ }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CodeBus.Core.Data.CodeBusDbContext>();
        var clock = sp.GetRequiredService<IAppClock>();
        var creds = sp.GetRequiredService<PetroAppCredentials>();
        var fetcher = sp.GetRequiredService<PetroAppFetcher>();
        var states = new PetroAppStateService(db, clock);

        var state = await states.GetAsync(ct);
        var nowCairo = Fmt.ToCairo(clock.UtcNow);

        // توقّفت أمس بسبب انتهاء الجلسة ⇒ تُعاد المحاولة تلقائيًا عند أول دورة بعد السابعة صباحًا (تجديد الصباح).
        if (state.Halted && nowCairo.Hour >= 7 && (state.HaltedAtUtc is null || Fmt.ToCairo(state.HaltedAtUtc.Value).Date < nowCairo.Date))
            await states.ResumeAsync(ct);

        if (!PetroAppStateService.MayRun(state, nowCairo)) return;   // متوقفة: لا محاولة تلقائية

        // مسار الجلسة معطّل: الجالب لا يخرج للشبكة، والاستيراد من ملف JSON.
        if (!string.Equals(await new SettingsService(db).GetAsync("petroapp.sessionEnabled", "0", ct), "1", StringComparison.Ordinal))
            return;

        var session = await creds.GetSessionAsync(ct);
        if (!session.Ready) return;                                  // لا جلسة: لا خطأ متكرر، الشاشة تقولها

        // «تجديد دوري بطلب خفيف»: كل دورة تسأل البوابة عن فواتير اليوم — وهي نفسها تُبقي الرمز مستعملًا
        // ما دام صالحًا عند البوابة. لا يوجد في البرنامج رمز تجديد (refresh) من البوابة، فلا نُصلح رمزًا منتهيًا إلا بدفع جديد.
        var fetched = await fetcher.FetchAsync(session.Token, session.Fingerprint, session.Cookies, nowCairo.Date, ct);
        if (!fetched.Ok)
        {
            if (fetched.NeedsSession) await creds.ClearSessionAsync(ct);   // الرمز المنتهي لا يبقى في القاعدة
            await states.MarkErrorAsync(fetched.Error ?? "فشل الجلب", fetched.NeedsSession, ct);
            // تنبيه صريح بدل الفشل الصامت (أمر المالك ٢٨ ديسمبر) — مرة واحدة كل ٦ ساعات لكل سبب.
            await NotifyOnceAsync(db, clock,
                fetched.NeedsSession
                    ? "انتهت جلسة بتروآب — السحب متوقف"
                    : "تعذّر سحب تعبئات بتروآب",
                (fetched.NeedsSession
                    ? "الجلسة انتهت أو رُفضت (401). لا سحب تلقائي حتى تُدفع جلسة جديدة من زر «ادفع جلسة بتروآب» في شاشة بتروآب، ثم «جلب الآن»."
                    : "سبب الفشل: " + (fetched.Error ?? "غير معروف") + ". تُعاد المحاولة في الدورة القادمة.")
                + $" · آخر محاولة {Fmt.DateTime12(clock.UtcNow)}",
                ct);
            if (fetched.NeedsSession) _log.LogWarning("جالب بتروآب: توقف تلقائي — {Reason}", fetched.Error);
            return;
        }

        // أرصدة بتروآب (أمر المالك ٣٠ ديسمبر): قراءة واحدة في كل دورة بنفس الجلسة.
        // إضافة فقط بلا محو، وبلا إنذار وبلا بطاقة في هذه المرحلة. 401/403 ⇒ تُسجَّل «جلسة منتهية»
        // ولا يُكتب صفر مكان الرصيد.
        try
        {
            var bal = await fetcher.BalancesAsync(session.Token, session.Fingerprint, session.Cookies, ct);
            db.PetroAppBalances.Add(new CodeBus.Core.Domain.PetroAppBalance
            {
                AtUtc = clock.UtcNow,
                MainBalance = bal.MainBalance,
                TotalBalance = bal.TotalBalance,
                TotalSource = bal.TotalSource,
                SubscriptionName = bal.SubscriptionName,
                SubscriptionExpiry = bal.SubscriptionExpiry is null ? null : DateTime.SpecifyKind(bal.SubscriptionExpiry.Value, DateTimeKind.Utc),
                RawJson = bal.RawJson,
                Ok = bal.Ok,
                ErrorCode = bal.NeedsSession ? "session_expired" : (bal.Ok ? null : (bal.Error ?? "unknown"))
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) { _log.LogWarning(ex, "جالب بتروآب: تعذّرت قراءة الأرصدة هذه الدورة."); }

        var rows = PetroAppFetcher.ParseJson(fetched.Html);
        if (rows.Count == 0) rows = PetroAppFetcher.ParseRows(fetched.Html);
        if (rows.Count == 0)
        {
            await states.MarkErrorAsync("ردّت البوابة 200 لكن لم أقرأ صفوفًا.", false, ct);
            await NotifyOnceAsync(db, clock, "بتروآب: ردّ بلا صفوف مفهومة",
                "البوابة ردّت 200 لكن الصيغة تغيّرت أو لا تعبئات اليوم. لم يُستورد شيء — يُراجع الصيغة.", ct);
            return;
        }

        var owner = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Role == Role.Owner, ct);
        if (owner is null) return;
        var actor = new Actor(owner.Id, "petroapp-collector", Role.Owner, "الجالب التلقائي");
        var audit = new AuditService(db, clock);
        var accounting = new AccountingService(db, clock, audit, new SettingsService(db));
        var fuel = new FuelFillService(db, clock, audit, accounting);
        var importer = new PetroAppImportService(db, clock, audit, fuel, new SettingsService(db));

        var dtos = rows.Select(r => new PetroAppImportService.FillDto(
            r.Invoice, null, r.Plate, null, null, "سولار", 0m, r.Litres, r.Cost, null, r.Per100, r.ServiceFee, null, r.OdoImage, r.At)).ToList();
        var maxBefore = await db.FuelLogs.AsNoTracking().OrderByDescending(x => x.Id).Select(x => x.Id).FirstOrDefaultAsync(ct);
        var result = await importer.ImportAsync(actor, dtos, null, ct);
        // تعبئة جديدة ⇒ قراءة رصيد فورية في نفس الدورة (لا ننتظر الدورة التالية).
        try
        {
            var maxAfter = await db.FuelLogs.AsNoTracking().OrderByDescending(x => x.Id).Select(x => x.Id).FirstOrDefaultAsync(ct);
            if (maxAfter > maxBefore)
            {
                var bal2 = await fetcher.BalancesAsync(session.Token, session.Fingerprint, session.Cookies, ct);
                db.PetroAppBalances.Add(new CodeBus.Core.Domain.PetroAppBalance
                {
                    AtUtc = clock.UtcNow, MainBalance = bal2.MainBalance, TotalBalance = bal2.TotalBalance,
                    TotalSource = bal2.TotalSource, SubscriptionName = bal2.SubscriptionName,
                    SubscriptionExpiry = bal2.SubscriptionExpiry is null ? null : DateTime.SpecifyKind(bal2.SubscriptionExpiry.Value, DateTimeKind.Utc),
                    RawJson = bal2.RawJson, Ok = bal2.Ok,
                    ErrorCode = bal2.NeedsSession ? "session_expired" : (bal2.Ok ? null : (bal2.Error ?? "unknown"))
                });
                await db.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "جالب بتروآب: قراءة الرصيد بعد تعبئة جديدة فشلت."); }
        if (!result.Succeeded)
        {
            await states.MarkErrorAsync(result.Error, false, ct);
            await NotifyOnceAsync(db, clock, "بتروآب: تعذّر ترحيل التعبئات", "سبب الاستيراد: " + result.Error, ct);
            return;
        }
        await states.MarkSuccessAsync(result.Value!.Read, result.Value.New, result.Value.Duplicate, ct);
    }
}
