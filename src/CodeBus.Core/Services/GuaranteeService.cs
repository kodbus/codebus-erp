using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// خطابات الضمان (البند ١٢): تُسجَّل كمستند، وتبقى ضمن الالتزامات المحتملة
/// حتى يُضغط «تم التحرير». المنتهي يظهر أحمر وينتظر التحرير ولا يخرج تلقائيًا.
/// </summary>
public sealed class GuaranteeService
{
    public const int WarnDays = 30;
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;

    public GuaranteeService(CodeBusDbContext db, IAppClock clock)
    {
        _db = db; _clock = clock;
    }

    public DateTime TodayCairo => Fmt.ToCairo(_clock.UtcNow).Date;

    public Task<List<LetterOfGuarantee>> ListAsync(CancellationToken ct = default)
        => _db.Set<LetterOfGuarantee>().AsNoTracking()
            .OrderBy(g => g.ReleasedAt != null)
            .ThenBy(g => g.ExpiresAt)
            .ToListAsync(ct);

    /// <summary>مجموع الالتزامات المحتملة القائمة (غير المحرَّرة) — يدخل الميزانية كبند منفصل.</summary>
    public async Task<decimal> OutstandingAsync(CancellationToken ct = default)
    {
        var amounts = await _db.Set<LetterOfGuarantee>().AsNoTracking()
            .Where(g => g.IsActive && g.ReleasedAt == null)
            .Select(g => g.Amount).ToListAsync(ct);
        return decimal.Round(amounts.Sum(), 2);
    }

    /// <summary>الخطابات التي تنتهي خلال ٣٠ يومًا أو انتهت ولم تُحرَّر — للتنبيه.</summary>
    public async Task<IReadOnlyList<LetterOfGuarantee>> AlertsAsync(CancellationToken ct = default)
    {
        var today = TodayCairo;
        var list = await _db.Set<LetterOfGuarantee>().AsNoTracking()
            .Where(g => g.IsActive && g.ReleasedAt == null)
            .ToListAsync(ct);
        return list.Where(g => g.IsExpired(today) || (g.ExpiresAt.Date - today).TotalDays <= WarnDays)
            .OrderBy(g => g.ExpiresAt).ToList();
    }

    public async Task<OperationResult<int>> AddAsync(Actor actor, string bank, string number, string beneficiary,
        decimal amount, DateTime issuedAt, DateTime expiresAt, string? accountCode, string? notes, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(bank)) return OperationResult<int>.Fail("اسم البنك مطلوب.", "invalid_bank");
        if (string.IsNullOrWhiteSpace(number)) return OperationResult<int>.Fail("رقم الخطاب مطلوب.", "invalid_number");
        if (amount <= 0) return OperationResult<int>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var row = new LetterOfGuarantee
        {
            Bank = bank.Trim(), Number = number.Trim(), Beneficiary = (beneficiary ?? "").Trim(),
            Amount = decimal.Round(amount, 2), IssuedAt = issuedAt.Date, ExpiresAt = expiresAt.Date,
            AccountCode = string.IsNullOrWhiteSpace(accountCode) ? null : accountCode!.Trim(),
            Notes = notes, IsActive = true, CreatedAtUtc = _clock.UtcNow, CreatedByUserId = actor.UserId
        };
        _db.Add(row);
        await _db.SaveChangesAsync(ct);
        return OperationResult<int>.Ok(row.Id);
    }

    /// <summary>تحرير الخطاب من البنك — هو الطريق الوحيد لخروجه من الالتزامات.</summary>
    public async Task<OperationResult> ReleaseAsync(Actor actor, int id, DateTime? releasedAt, CancellationToken ct = default)
    {
        var row = await _db.Set<LetterOfGuarantee>().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (row is null) return OperationResult.Fail("الخطاب غير موجود.", "not_found");
        if (row.ReleasedAt is not null) return OperationResult.Fail("الخطاب محرَّر بالفعل.", "already_released");
        row.ReleasedAt = (releasedAt ?? TodayCairo).Date;
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
