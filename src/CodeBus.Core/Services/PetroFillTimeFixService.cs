using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// تصحيح وقت تعبئة بتروآب بعد الاستيراد (أمر المالك ٢٩ ديسمبر بكلمة «توكل على الله»).
/// الوقت وحده يتغيّر: لا مبلغ ولا لوحة ولا حذف صف. وإن كانت التعبئة مرحَّلة بقيد:
/// (١) قيد عكسي بتاريخ التصحيح بنفس سطور الأصل معكوسة، (٢) إبطال مستند التعبئة القديم (إبطال لا حذف)،
/// (٣) ترحيل جديد على التاريخ الصحيح بقيد جديد. القيود لا تُعدَّل ولا تُحذف.
/// </summary>
public sealed class PetroFillTimeFixService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly AccountingService _accounting;
    private readonly FuelFillService _fuel;

    public PetroFillTimeFixService(CodeBusDbContext db, IAppClock clock, AuditService audit, AccountingService accounting, FuelFillService fuel)
    {
        _db = db; _clock = clock; _audit = audit; _accounting = accounting; _fuel = fuel;
    }

    public sealed record FixResult(string Invoice, string OldCairo, string NewCairo, bool DayChanged,
        string? ReversalRef, string? NewEntryRef, int? NewFuelLogId, decimal Debit, decimal Credit, bool Balanced);

    /// <summary>وقت التعبئة كما تُدخله الواجهة: توقيت القاهرة. أي وقت مُعلَّم بأنه UTC يُرفض (قفل ضد خطأ التوقيت).</summary>
    public static bool IsCairoLocal(DateTime value) => value.Kind != DateTimeKind.Utc;

    public async Task<OperationResult<FixResult>> FixAsync(Actor actor, string? invoice, DateTime newCairo, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<FixResult>.Fail("تصحيح وقت تعبئة مستوردة من صلاحية المالك وحده.", "forbidden");
        if (!IsCairoLocal(newCairo))
            return OperationResult<FixResult>.Fail("الوقت يجب أن يُدخل بتوقيت القاهرة لا UTC.", "not_cairo");
        if (newCairo.Year < 2020 || newCairo.Year > 2100)
            return OperationResult<FixResult>.Fail("تاريخ غير معقول.", "invalid_date");

        var inv = (invoice ?? string.Empty).Trim();
        if (inv.Length == 0) return OperationResult<FixResult>.Fail("رقم الفاتورة مطلوب.", "invoice_required");

        var fill = await _db.PetroAppFills.FirstOrDefaultAsync(f => f.InvoiceNumber == inv, ct);
        if (fill is null) return OperationResult<FixResult>.Fail("لا تعبئة مستوردة بهذا الرقم.", "not_found");

        var oldUtc = fill.AtUtc;
        var oldCairo = Fmt.ToCairo(oldUtc);
        var newUtc = Fmt.FromCairo(DateTime.SpecifyKind(newCairo, DateTimeKind.Unspecified));
        if (newUtc == oldUtc)
            return OperationResult<FixResult>.Fail("الوقت الجديد هو نفسه القديم — لا تغيير.", "same_time");

        var oldDay = oldCairo.ToString("yyyy-MM-dd");
        var newDay = newCairo.ToString("yyyy-MM-dd");
        var dayChanged = oldDay != newDay;

        string? reversalRef = null, newEntryRef = null;
        int? newFuelId = null;

        FuelLog? fuel = fill.FuelLogId is int fid
            ? await _db.FuelLogs.FirstOrDefaultAsync(f => f.Id == fid, ct)
            : null;

        if (fuel is not null && dayChanged)
        {
            var bus = await _db.Buses.AsNoTracking().FirstOrDefaultAsync(b => b.Id == fuel.BusId, ct);
            var busLabel = bus?.Number ?? fuel.BusId.ToString();
            var total = fuel.Cost + fuel.Commission;

            // القيد الأصلي: نفس اليوم ونفس الحافلة ونفس مجموع المدين — وإن تعدّد أو غاب نرفض ولا نخمّن.
            var sameDay = await _db.JournalEntries.Include(e => e.Lines)
                .Where(e => e.EntryDate == oldDay && e.Memo.Contains("تعبئة سولار") && e.Memo.Contains(busLabel))
                .ToListAsync(ct);
            var matches = sameDay.Where(e => Math.Abs(e.Lines.Sum(l => l.Debit) - total) < 0.005m).ToList();
            if (matches.Count != 1)
                return OperationResult<FixResult>.Fail(
                    $"لم أجد قيدًا واحدًا مطابقًا لتعبئة الفاتورة {inv} بتاريخ {oldDay} (وجدت {matches.Count}) — لم ألمس شيئًا.",
                    "entry_ambiguous");
            var orig = matches[0];

            var today = Fmt.ToCairo(_clock.UtcNow).ToString("yyyy-MM-dd");
            var reversal = await _accounting.AddEntryAsync(actor, today,
                $"قيد عكسي — تصحيح وقت تعبئة بتروآب — فاتورة {inv} — أصل {orig.Reference}",
                orig.Lines.Select(l => (l.AccountCode, l.Credit, l.Debit, l.Memo)).ToList(),
                orig.OfficeId, ct);
            if (!reversal.Succeeded) return OperationResult<FixResult>.Fail("فشل القيد العكسي: " + reversal.Error, "reversal_failed");
            reversal.Value!.Reference = "JE-FIX-" + orig.Reference;
            reversal.Value.SourceType = "adjust";
            reversal.Value.SourceId = inv;
            reversalRef = reversal.Value.Reference;

            // إبطال مستند التعبئة القديم — يبقى في السجل ولا يُحتسب في أي مجموع.
            fuel.VoidedAtUtc = _clock.UtcNow;
            fuel.VoidedByUserId = actor.UserId;
            fuel.VoidReason = $"تصحيح وقت التعبئة إلى {newDay} — فاتورة {inv}";
            fill.FuelLogId = null;
            await _db.SaveChangesAsync(ct);

            var repost = await _fuel.AddAsync(actor, fuel.BusId, newDay, fuel.Litres, fuel.Cost, fuel.Commission,
                fuel.OdometerKm, fuel.Note, fuel.SupplierId, fuel.ExternalRef, ct);
            if (!repost.Succeeded)
                return OperationResult<FixResult>.Fail("أُبطل المستند القديم لكن فشل الترحيل على التاريخ الجديد: " + repost.Error, "repost_failed");

            newFuelId = repost.Value!.Id;
            fill.FuelLogId = newFuelId;

            var fresh = await _db.JournalEntries.AsNoTracking()
                .Where(e => e.EntryDate == newDay && e.Memo.Contains("تعبئة سولار") && e.Memo.Contains(busLabel) && e.Reference != reversalRef)
                .OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);
            newEntryRef = fresh?.Reference;
        }

        fill.AtUtc = newUtc;
        _audit.Log(actor, "تصحيح وقت تعبئة بتروآب", "PetroAppFill", fill.Id.ToString(),
            $"فاتورة {inv}: {oldCairo:dd/MM/yyyy HH:mm} ← {newCairo:dd/MM/yyyy HH:mm}" +
            (string.IsNullOrWhiteSpace(reason) ? "" : $" — {reason!.Trim()}") +
            (reversalRef is null ? "" : $" — عكسي {reversalRef}") +
            (newEntryRef is null ? "" : $" — جديد {newEntryRef}"));
        await _db.SaveChangesAsync(ct);

        var tb = await _accounting.TrialBalanceAsync(ct);
        return OperationResult<FixResult>.Ok(new FixResult(inv,
            oldCairo.ToString("dd/MM/yyyy HH:mm"), newCairo.ToString("dd/MM/yyyy HH:mm"), dayChanged,
            reversalRef, newEntryRef, newFuelId, tb.TotalDebit, tb.TotalCredit,
            Math.Abs(tb.TotalDebit - tb.TotalCredit) < 0.005m));
    }
}
