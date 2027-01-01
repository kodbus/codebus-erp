using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// حالة جلب بتروآب: تُقرأ وتُحدَّث في صف واحد. التوقف (401/تحقق/تحذير) يمنع أي محاولة تلقائية
/// حتى يضغط المالك «جلب الآن» — فيُصفَّر التوقف ويُسمح بمحاولة واحدة.
/// </summary>
public sealed class PetroAppStateService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public PetroAppStateService(CodeBusDbContext db, IAppClock clock) { _db = db; _clock = clock; }

    public async Task<PetroAppState> GetAsync(CancellationToken ct = default)
    {
        var row = await _db.PetroAppStates.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (row is not null) return row;
        row = new PetroAppState { Id = 1 };
        _db.PetroAppStates.Add(row);
        await _db.SaveChangesAsync(ct);
        return row;
    }

    public async Task MarkSuccessAsync(int read, int added, int duplicate, CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        s.LastSuccessUtc = _clock.UtcNow;
        s.LastRead = read; s.LastNew = added; s.LastDuplicate = duplicate;
        s.SessionOk = true;
        await _db.SaveChangesAsync(ct);
    }

    public async Task MarkErrorAsync(string error, bool halt, CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        s.LastErrorUtc = _clock.UtcNow;
        s.LastError = (error ?? string.Empty).Length > 480 ? error![..480] : error;
        if (halt)
        {
            s.Halted = true;
            s.HaltedReason = s.LastError;
            s.HaltedAtUtc = _clock.UtcNow;
            s.SessionOk = false;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>«جلب الآن»: يرفع التوقف ويسمح بمحاولة واحدة.</summary>
    public async Task ResumeAsync(CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        s.Halted = false;
        s.HaltedReason = null;
        s.HaltedAtUtc = null;
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// الفاصل بين محاولتين حسب ساعة القاهرة: نهارًا (٦ ص – ١٢ م) كل ١٥ دقيقة، ليلًا كل ساعة.
    /// دالة صافية كي تُقفل باختبار ولا تتغيّر بالخطأ.
    /// </summary>
    public static TimeSpan IntervalFor(DateTime nowCairo)
    {
        var hour = nowCairo.Hour;
        return hour >= 6 && hour < 24 ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(60);
    }

    /// <summary>
    /// هل يحق للمهمة أن تعمل الآن؟ التوقف وحده يمنع. الفاصل (١٥ دقيقة نهارًا / ساعة ليلًا) يتولّاه IntervalFor،
    /// فلا تُمنع محاولة الليل كلها — وإلا صار «كل ساعة ليلًا» كلامًا بلا فعل.
    /// </summary>
    public static bool MayRun(PetroAppState s, DateTime nowCairo) => !s.Halted;
}
