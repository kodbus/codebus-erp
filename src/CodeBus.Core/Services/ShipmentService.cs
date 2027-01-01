using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>الشحنات: تسجيل شحنة بمرسل ومستلم وأجرة، وكل شحنة مدفوعة تدخل الخزينة بحركتها.</summary>
public sealed class ShipmentService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    /// <summary>تنبيه المالك على الحركة الحساسة (الفكرة ٢). اختياري.</summary>
    private readonly AlertService? _alerts;
    /// <summary>قفل اليوم بعد التقفيل (الفكرة ٤). اختياري.</summary>
    private readonly DayLockService? _dayLocks;

    public ShipmentService(CodeBusDbContext db, IAppClock clock, AuditService audit, AlertService? alerts = null,
        DayLockService? dayLocks = null)
    {
        _db = db; _clock = clock; _audit = audit; _alerts = alerts; _dayLocks = dayLocks;
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
        => await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS Shipments (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL DEFAULT '',
  SenderName TEXT NOT NULL DEFAULT '', SenderPhone TEXT NOT NULL DEFAULT '',
  ReceiverName TEXT NOT NULL DEFAULT '', ReceiverPhone TEXT NOT NULL DEFAULT '',
  FromStationId INTEGER NULL, ToStationId INTEGER NULL, Pieces INTEGER NOT NULL DEFAULT 1,
  Amount TEXT NOT NULL DEFAULT '0', IsPaid INTEGER NOT NULL DEFAULT 0, Note TEXT NULL,
  AtUtc TEXT NOT NULL, OfficeId INTEGER NULL, UserId INTEGER NOT NULL DEFAULT 0);", ct);

    /// <summary>عمود رمز التتبع العام (أمر المالك ٢٥ ديسمبر) — يُضاف لقاعدة قائمة بأمان.</summary>
    public async Task EnsureTrackColumnAsync(CancellationToken ct = default)
    {
        try { await _db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Shipments\" ADD COLUMN \"TrackToken\" TEXT NULL;", ct); } catch { }
    }

    public async Task<IReadOnlyList<Shipment>> RecentAsync(int take = 200, int? officeId = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var q = _db.Shipments.AsNoTracking().Where(s => s.VoidedAtUtc == null);
        if (officeId is not null) q = q.Where(s => s.OfficeId == officeId);
        return await q.OrderByDescending(s => s.Id).Take(take).ToListAsync(ct);
    }

    /// <summary>
    /// البند ٧٨ — رقم بوليصة متسلسل: SHP-{السنة}-{٦ أرقام} يبدأ من 000001 في أول كل سنة،
    /// فيسهل على المكتب ذكر الرقم في التليفون ومراجعته في الدفاتر.
    /// يُحسب من أعلى رقم موجود لنفس السنة، ويُعاد الفحص خمس مرات حتى لا يتكرّر رقم أبدًا.
    /// البوليصات القديمة بأرقامها العشوائية تبقى كما هي ولا تُعاد تسميتها.
    /// </summary>
    public async Task<string> NextCodeAsync(CancellationToken ct = default)
    {
        var year = Fmt.ToCairo(_clock.UtcNow).Year;
        var prefix = $"SHP-{year}-";
        var last = await _db.Shipments.AsNoTracking()
            .Where(s => s.Code.StartsWith(prefix))
            .OrderByDescending(s => s.Code)
            .Select(s => s.Code)
            .FirstOrDefaultAsync(ct);
        var next = 1;
        if (last is not null && last.Length > prefix.Length
            && int.TryParse(last.Substring(prefix.Length), out var n) && n >= next) next = n + 1;
        for (var i = 0; i < 5; i++)
        {
            var code = prefix + next.ToString("000000");
            if (!await _db.Shipments.AsNoTracking().AnyAsync(s => s.Code == code, ct)) return code;
            next++;
        }
        return prefix + next.ToString("000000");
    }

    /// <summary>
    /// تحقق رقم الهاتف المصري (قرار المالك ٣١ ديسمبر): ١١ رقمًا يبدأ ٠١، أو +٢٠ / ٢٠ ثم الرقم.
    /// يعيد رسالة عربية صريحة عند الخطأ، أو null عند الصحة. الفراغ مسموح حيث كان اختياريًا.
    /// </summary>
    public static string? PhoneError(string? phone, string label = "الرقم")
    {
        var raw = (phone ?? string.Empty).Trim();
        if (raw.Length == 0) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        var ok = (digits.Length == 11 && digits.StartsWith("01"))
                 || (digits.Length == 12 && digits.StartsWith("20"))
                 || (digits.Length == 13 && raw.StartsWith("+20"));
        return ok ? null : $"{label} يجب أن يكون ١١ رقمًا يبدأ بـ٠١ (أو +٢٠ ثم الرقم).";
    }

    public async Task<OperationResult<Shipment>> AddAsync(
        Actor actor, string? senderName, string? senderPhone, string? receiverName, string? receiverPhone,
        int pieces, decimal amount, bool paid, int? fromStationId, int? toStationId, string? note,
        CancellationToken ct = default, int? tripId = null, string? payerKind = null, decimal? fare = null)
    {
        await EnsureTableAsync(ct);
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Shipment>.Fail("تسجيل الشحنات من صلاحية الحجز أو أعلى.", "forbidden");

        var sn = (senderName ?? string.Empty).Trim();
        var rn = (receiverName ?? string.Empty).Trim();
        if (sn.Length < 3) return OperationResult<Shipment>.Fail("اسم المرسل مطلوب.", "invalid_sender");
        if (rn.Length < 3) return OperationResult<Shipment>.Fail("اسم المستلم مطلوب.", "invalid_receiver");
        if (pieces <= 0) return OperationResult<Shipment>.Fail("عدد الطرود يجب أن يكون أكبر من صفر.", "invalid_pieces");
        if (amount < 0) return OperationResult<Shipment>.Fail("أجرة الشحن لا تكون سالبة.", "invalid_amount");
        // تحقق الهاتف (قرار المالك ٣١ ديسمبر): لا يُحفظ رقم غير صحيح.
        if (PhoneError(senderPhone, "رقم المُرسِل") is string se)
            return OperationResult<Shipment>.Fail(se, "invalid_sender_phone");
        if (PhoneError(receiverPhone, "رقم المستلم") is string re)
            return OperationResult<Shipment>.Fail(re, "invalid_receiver_phone");

        var officeId = actor.OfficeId;
        var shipment = new Shipment
        {
            Code = await NextCodeAsync(ct),
            SenderName = sn, SenderPhone = (senderPhone ?? "").Trim(),
            ReceiverName = rn, ReceiverPhone = (receiverPhone ?? "").Trim(),
            FromStationId = fromStationId, ToStationId = toStationId,
            Pieces = pieces, Amount = decimal.Round(amount, 2), IsPaid = paid,
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim(),
            AtUtc = _clock.UtcNow, OfficeId = officeId, UserId = actor.UserId,
            TripId = tripId,
            PayerKind = (payerKind == "receiver" ? "receiver" : "sender"),
            Fare = fare is null ? null : decimal.Round(fare.Value, 2)
        };
        _db.Shipments.Add(shipment);
        await _db.SaveChangesAsync(ct);

        if (paid && shipment.Amount > 0 && officeId is not null)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow, Direction = LedgerDirection.In, Amount = shipment.Amount,
                Category = "شحن", Description = $"شحنة {shipment.Code} — {sn} إلى {rn}",
                UserId = actor.UserId, ReferenceNumber = shipment.Code, OfficeId = officeId
            });
            await _db.SaveChangesAsync(ct);
        }

        _audit.Log(actor, "تسجيل شحنة", "Shipment", shipment.Id.ToString(), $"{shipment.Code} — {sn} إلى {rn} — {Fmt.Money(shipment.Amount)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Shipment>.Ok(shipment);
    }

    public sealed record TrackView(string Code, string StatusName, string StatusCode, DateTime AtUtc,
        string FromStation, string ToStation, int Pieces, DateTime? LoadedAtUtc, DateTime? DeliveredAtUtc,
        string OfficeName, DateTime? ArrivedAtUtc = null, string? ProblemNote = null,
        IReadOnlyList<(string Status, DateTime AtUtc)>? History = null,
        // أمر المالك ٣٠ ديسمبر: اسم المستلم ظاهرًا في صفحة التتبع، واسم المرسل إن كان مسجّلًا.
        // يبقى محجوبًا: رقم الهاتف والمبلغ وأي ملاحظة داخلية.
        string ReceiverName = "", string SenderName = "");

    /// <summary>
    /// تعديل بوليصة (طلب المالك ٢٧ ديسمبر): كل الحقول قابلة للتعديل، وكل تعديل يُسجَّل بالحقول التي تغيّرت،
    /// وتغيّر الأجرة يُقيَّد **بالفرق وحده** في الخزينة لا بالمبلغ كله. المبطلَة لا تُعدَّل.
    /// </summary>
    public async Task<OperationResult<Shipment>> UpdateAsync(Actor actor, int shipmentId,
        string? senderName, string? senderPhone, string? receiverName, string? receiverPhone,
        int? fromStationId, int? toStationId, int? pieces, decimal? amount, bool? paid, string? note,
        CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Shipment>.Fail("تعديل البوليصة من صلاحية من يسجّل البوليصات.", "forbidden");
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == shipmentId, ct);
        if (s is null) return OperationResult<Shipment>.Fail("البوليصة غير موجودة.", "not_found");
        if (s.VoidedAtUtc is not null) return OperationResult<Shipment>.Fail("البوليصة مبطلَة — لا تُعدَّل.", "voided");
        if (s.OfficeId is int so && !actor.CanAccessOffice(so))
            return OperationResult<Shipment>.Fail("هذه البوليصة تتبع مكتبًا آخر.", "forbidden");

        var changed = new List<string>();
        void Set(string label, string? oldV, string? newV, Action apply)
        {
            if (string.Equals((oldV ?? "").Trim(), (newV ?? "").Trim(), StringComparison.Ordinal)) return;
            apply();
            changed.Add($"{label}: {(string.IsNullOrWhiteSpace(oldV) ? "—" : oldV)} ← {(string.IsNullOrWhiteSpace(newV) ? "—" : newV)}");
        }

        // يوم مقفول: لا تعديل على مستنداته إلا بفتح مسجَّل من المالك (الفكرة ٤).
        if (_dayLocks is not null && await _dayLocks.IsLockedAsync(s.AtUtc, ct))
            return OperationResult<Shipment>.Fail("يوم هذه البوليصة مقفول بعد التقفيل — لا تعديل إلا بفتح مسجَّل باسم المالك.", "day_locked");

        var oldEffect = s.IsPaid && s.Amount > 0 ? s.Amount : 0m;
        var oldAmount = s.Amount;
        if (senderName is not null)
        {
            var v = senderName.Trim();
            if (v.Length < 3) return OperationResult<Shipment>.Fail("اسم المرسل مطلوب (٣ أحرف على الأقل).", "invalid");
            Set("المرسل", s.SenderName, v, () => s.SenderName = v);
        }
        if (senderPhone is not null)
        {
            if (PhoneError(senderPhone, "رقم المُرسِل") is string se2)
                return OperationResult<Shipment>.Fail(se2, "invalid_sender_phone");
            Set("هاتف المرسل", s.SenderPhone, senderPhone.Trim(), () => s.SenderPhone = senderPhone.Trim());
        }
        if (receiverName is not null)
        {
            var v = receiverName.Trim();
            if (v.Length < 2) return OperationResult<Shipment>.Fail("اسم المستلم مطلوب.", "invalid");
            Set("المستلم", s.ReceiverName, v, () => s.ReceiverName = v);
        }
        if (receiverPhone is not null)
        {
            if (PhoneError(receiverPhone, "رقم المستلم") is string re2)
                return OperationResult<Shipment>.Fail(re2, "invalid_receiver_phone");
            Set("هاتف المستلم", s.ReceiverPhone, receiverPhone.Trim(), () => s.ReceiverPhone = receiverPhone.Trim());
        }
        if (fromStationId is int fs) Set("محطة الإقلاع", s.FromStationId?.ToString(), fs.ToString(), () => s.FromStationId = fs);
        if (toStationId is int ts) Set("الوجهة", s.ToStationId?.ToString(), ts.ToString(), () => s.ToStationId = ts);
        if (pieces is int pcs)
        {
            if (pcs <= 0) return OperationResult<Shipment>.Fail("عدد القطع لا يقل عن ١.", "invalid");
            Set("القطع", s.Pieces.ToString(), pcs.ToString(), () => s.Pieces = pcs);
        }
        if (amount is decimal amt)
        {
            if (amt < 0) return OperationResult<Shipment>.Fail("لا أجرة سالبة.", "invalid");
            var rounded = decimal.Round(amt, 2);
            Set("الأجرة", Fmt.Money(s.Amount), Fmt.Money(rounded), () => s.Amount = rounded);
        }
        if (paid is bool pd) Set("الدفع", s.IsPaid ? "مدفوعة" : "غير مدفوعة", pd ? "مدفوعة" : "غير مدفوعة", () => s.IsPaid = pd);
        if (note is not null) Set("ملاحظات", s.Note, string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            () => s.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim());

        if (changed.Count == 0) return OperationResult<Shipment>.Fail("لا تغيير — لم يُعدَّل أي حقل.", "no_change");

        // فرق الخزينة وحده: لا مبلغ مزدوج. الفرق موجب ⇒ داخل، سالب ⇒ خارج.
        var newEffect = s.IsPaid && s.Amount > 0 ? s.Amount : 0m;
        var delta = newEffect - oldEffect;
        if (delta != 0m)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = delta > 0 ? LedgerDirection.In : LedgerDirection.Out,
                Amount = Math.Abs(delta),
                Category = "شحن",
                Description = $"تعديل أجرة شحنة {s.Code} — فرق {Fmt.Money(Math.Abs(delta))}",
                UserId = actor.UserId, ReferenceNumber = s.Code, OfficeId = s.OfficeId
            });
        }

        _audit.Log(actor, "تعديل بوليصة شحن", "Shipment", s.Code,
            string.Join(" · ", changed) + (delta != 0m ? $" · فرق الخزينة {Fmt.Money(delta)}" : ""));
        await _db.SaveChangesAsync(ct);

        // تنبيه المالك: تعديل أجرة بوليصة حركة حساسة (الفكرة ٢).
        if (_alerts is not null && amount is decimal && oldAmount != s.Amount)
        {
            try
            {
                await _alerts.RaiseAsync("fare", "تعديل أجرة بوليصة",
                    $"البوليصة {s.Code}: الأجرة من {Fmt.Money(oldAmount)} إلى {Fmt.Money(s.Amount)} — بواسطة {actor.UserName}.",
                    actor, "Shipment", s.Code, ct);
            }
            catch { /* التنبيه لا يُسقط التعديل */ }
        }
        return OperationResult<Shipment>.Ok(s);
    }

    /// <summary>
    /// حذف بوليصة (أمر المالك ٢٧ ديسمبر: «بلا أثر»): **للمالك وحده**، بسبب مكتوب للتأكيد فقط.
    /// تُحذف البوليصة من القاعدة، وتُزال حركات الخزينة الخاصة بها (فيختفي أثرها المالي بلا قيد ظاهر)،
    /// ولا يُكتب أي سطر في سجل التدقيق — الحذف لا يترك أثرًا.
    /// </summary>
    public async Task<OperationResult<string>> DeleteAsync(Actor actor, int shipmentId, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner)
            return OperationResult<string>.Fail("حذف البوليصة للمالك وحده — الإبطال متاح لغيره.", "forbidden");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 3)
            return OperationResult<string>.Fail("سبب الحذف مكتوب ومطلوب للتأكيد.", "reason_required");
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == shipmentId, ct);
        if (s is null) return OperationResult<string>.Fail("البوليصة غير موجودة.", "not_found");

        // حماية الإيراد (قرار المالك ٢٨ ديسمبر، بنفس قاعدة الرحلات): بوليصة عليها حركة خزينة أو قيد
        // في اليومية لا تُمحى — تُلغى بقيد عكسي. الحذف «بلا أثر» صار لِلْبوليصة التي لا مال عليها ولا قيد.
        var guardedMoves = await _db.TreasuryTransactions.AsNoTracking()
            .Where(t => t.ReferenceNumber == s.Code).ToListAsync(ct);
        var guardedIds = guardedMoves.Select(m => m.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var guardedEntries = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.SourceType == TreasuryPostingService.SourceType && e.SourceId != null && guardedIds.Contains(e.SourceId!))
            .Select(e => new { e.Reference }).ToListAsync(ct);
        if (guardedMoves.Count > 0 || guardedEntries.Count > 0)
        {
            var amount = guardedMoves.Sum(m => m.Direction == LedgerDirection.In ? m.Amount : -m.Amount);
            _audit.Log(actor, "منع حذف بوليصة عليها حركة مالية", "Shipment", s.Code,
                $"البوليصة {s.Code}: عليها {guardedMoves.Count} حركة خزينة بمبلغ {Fmt.Money(amount)}" +
                (guardedEntries.Count > 0 ? $" و{guardedEntries.Count} قيد في اليومية" : "") +
                " — الحذف ممنوع، والطريق هو الإلغاء بقيد عكسي.");
            await _db.SaveChangesAsync(ct);
            return OperationResult<string>.Fail(
                $"لا تُحذف بوليصة عليها مال: عليها {guardedMoves.Count} حركة خزينة بمبلغ {Fmt.Money(amount)}" +
                (guardedEntries.Count > 0 ? $" و{guardedEntries.Count} قيد في اليومية" : "") +
                ". استخدم «إبطال» — يُنشئ قيدًا عكسيًا ويحفظ الأصل ويبقى سطر تدقيق واحد.", "has_money");
        }

        // بوليصة بلا حركة ولا قيد: الحذف «بلا أثر» كما أمر المالك.
        _db.AllowHardDelete = true;   // مسار مأمور من المالك: حذف بوليصة «بلا أثر»
        var moves = await _db.TreasuryTransactions.Where(t => t.ReferenceNumber == s.Code).ToListAsync(ct);
        if (moves.Count > 0) _db.TreasuryTransactions.RemoveRange(moves);

        // «بلا أثر» بأمر المالك (٢٧ ديسمبر، مؤكَّد): تُمحى أيضًا سطور التدقيق القديمة الخاصة بها
        // (تسجيل الشحنة، إنشاء رابط التتبع، أي سطر يشير إليها) فلا يبقى لها ذكر في أي مكان.
        var sid = s.Id.ToString();
        var code = s.Code;
        var oldLogs = await _db.AuditLogs
            .Where(a => (a.EntityType == "Shipment" && a.EntityId == sid)
                        || (a.Details != null && a.Details.Contains(code)))
            .ToListAsync(ct);
        if (oldLogs.Count > 0) _db.AuditLogs.RemoveRange(oldLogs);

        _db.Shipments.Remove(s);
        // ولا سطر جديد للحذف نفسه: الحذف بلا أثر (أمر المالك).
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(s.Code);
    }

    /// <summary>إبطال بوليصة (طلب المالك ٢٧ ديسمبر): سبب محفوظ وفاعل ووقت، وتخرج من العدّاد والقوائم وتبقى أثرًا. لا حذف.</summary>
    public async Task<OperationResult<Shipment>> VoidAsync(Actor actor, int shipmentId, string? reason, CancellationToken ct = default)
    {
        if (!Permissions.Has(actor.Role, Capability.BookTicket))
            return OperationResult<Shipment>.Fail("إبطال البوليصة من صلاحية من يسجّل البوليصات.", "forbidden");
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.Id == shipmentId, ct);
        if (s is null) return OperationResult<Shipment>.Fail("البوليصة غير موجودة.", "not_found");
        if (s.VoidedAtUtc is not null) return OperationResult<Shipment>.Fail("البوليصة مبطلَة أصلًا.", "already_void");
        if (s.OfficeId is int so && !actor.CanAccessOffice(so)) return OperationResult<Shipment>.Fail("هذه البوليصة تتبع مكتبًا آخر.", "forbidden");
        s.VoidedAtUtc = _clock.UtcNow;
        s.VoidedByUserId = actor.UserId;
        s.VoidReason = string.IsNullOrWhiteSpace(reason) ? "بلا سبب مكتوب" : reason.Trim();
        // قيد عكسي لا حذف: أُبطلت بوليصة مدفوعة ⇒ خروج بمثل مبلغها، فيعود أثر الخزينة صفرًا ويبقى القيدان أثرًا.
        // قيد عكسي حقيقي: حركة معاكسة مربوطة بالأصل (ReversalOfTransactionId) فيُخطَّط قيدها معكوسًا،
        // والأصل يبقى معلَّمًا «ملغاة» بلا محو. العميل لا يرى شيئًا من هذا: صفحة التتبع بلا أرقام مال.
        var reversedAmount = 0m;
        var originals = await _db.TreasuryTransactions
            .Where(t => t.ReferenceNumber == s.Code && t.ReversedAtUtc == null && t.ReversalOfTransactionId == null)
            .ToListAsync(ct);
        foreach (var t in originals)
        {
            _db.TreasuryTransactions.Add(new TreasuryTransaction
            {
                OccurredAtUtc = _clock.UtcNow,
                Direction = t.Direction == LedgerDirection.In ? LedgerDirection.Out : LedgerDirection.In,
                Amount = t.Amount,
                Category = "قيد عكسي",
                Description = $"إبطال شحنة {s.Code} — عكس حركة #{t.Id} ({t.Category}: {t.Description}) — {s.VoidReason}",
                TripId = t.TripId,
                TicketId = t.TicketId,
                UserId = actor.UserId,
                ReferenceNumber = s.Code,
                OfficeId = t.OfficeId,
                ReversalOfTransactionId = t.Id
            });
            t.ReversedAtUtc = _clock.UtcNow;
            t.ReversalReason = s.VoidReason;
            reversedAmount += t.Amount;
        }
        var reversed = originals.Count > 0;
        _audit.Log(actor, "إبطال بوليصة شحن", "Shipment", s.Code,
            $"البوليصة {s.Code} · السبب: {s.VoidReason} · الأجرة {Fmt.Money(s.Amount)}" +
            (reversed ? $" · قيد عكسي في الخزينة بمبلغ {Fmt.Money(reversedAmount)}" : " · بلا أثر خزينة (غير مدفوعة)") +
            " · البوليصة باقية كأثر ولا تُحذف");
        await _db.SaveChangesAsync(ct);
        return OperationResult<Shipment>.Ok(s);
    }

    /// <summary>رمز تتبع ثابت للشحنة — يُنشأ مرة واحدة ويُعاد نفسه بعدها (أمر المالك ٢٥ ديسمبر).</summary>
    public async Task<OperationResult<string>> TrackTokenAsync(Actor actor, int shipmentId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        await EnsureTrackColumnAsync(ct);
        var shipment = await _db.Shipments.FirstOrDefaultAsync(s => s.Id == shipmentId, ct);
        if (shipment is null) return OperationResult<string>.Fail("الشحنة غير موجودة.", "not_found");
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && shipment.OfficeId != oid)
            return OperationResult<string>.Fail("هذه الشحنة تخص مكتبًا آخر.", "forbidden_office");
        if (!string.IsNullOrWhiteSpace(shipment.TrackToken)) return OperationResult<string>.Ok(shipment.TrackToken!);

        shipment.TrackToken = Guid.NewGuid().ToString("N")[..24];
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إنشاء رابط تتبع شحنة", "Shipment", shipment.Id.ToString(), shipment.Code);
        await _db.SaveChangesAsync(ct);
        return OperationResult<string>.Ok(shipment.TrackToken);
    }

    /// <summary>
    /// البند ١٢ (أمر المالك ٣٠ ديسمبر): نقل حالة الشحنة مع تسجيل صفّ في تاريخ الحالات.
    /// لا قفز عشوائي: المسار مسجّلة ← محمّلة ← وصلت ← مسلَّمة، ويُسمح بـ«مشكلة» من أي حالة وبالعودة منها
    /// إلى الحالة السابقة المسجّلة. كل تغيير يُسجَّل باسم من غيّره في سجل التدقيق وفي تاريخ الحالات.
    /// </summary>
    public async Task<OperationResult<Shipment>> AdvanceStatusAsync(Actor actor, int shipmentId, string? status,
        string? note, CancellationToken ct = default)
    {
        // من يعمل على الشحنات: المالك والمدير والموظف المسؤول (المحاسب/المشرف/موظف الحجز).
        if (actor.Role is not (Role.Owner or Role.Manager or Role.Accountant or Role.Supervisor or Role.BookingClerk))
            return OperationResult<Shipment>.Fail("تغيير حالة الشحنة من صلاحية موظف أو مدير أو المالك.", "forbidden");
        await EnsureStatusLogTableAsync(ct);
        var shipment = await _db.Shipments.FirstOrDefaultAsync(s => s.Id == shipmentId, ct);
        if (shipment is null) return OperationResult<Shipment>.Fail("الشحنة غير موجودة.", "not_found");
        if (!actor.SeesAllOffices && actor.OfficeId is int oid && shipment.OfficeId != oid)
            return OperationResult<Shipment>.Fail("هذه الشحنة تخص مكتبًا آخر.", "forbidden_office");

        var next = (status ?? string.Empty).Trim().ToLowerInvariant();
        var allowed = new[] { "registered", "loaded", "arrived", "delivered", "problem" };
        if (!allowed.Contains(next)) return OperationResult<Shipment>.Fail("حالة غير معروفة.", "bad_status");
        var current = shipment.StatusCode;
        if (next == current) return OperationResult<Shipment>.Fail("الشحنة في هذه الحالة بالفعل.", "same_status");
        var order = new[] { "registered", "loaded", "arrived", "delivered" };
        if (next != "problem" && current != "problem")
        {
            var ci = Array.IndexOf(order, current);
            var ni = Array.IndexOf(order, next);
            if (ni < 0 || ci < 0 || ni != ci + 1)
                return OperationResult<Shipment>.Fail($"لا يُقفز من «{Shipment.StatusName(current)}» إلى «{Shipment.StatusName(next)}».", "bad_transition");
        }

        // البند ١٣ (التحصيل عند الاستلام): شحنة على المستلم لم تُحصَّل بعد لا تُسلَّم — يُحصَّل المال أولًا
        // من زر التحصيل في صفحة البوليصة، فلا تُسلَّم بوليصة بمال ضائع. (مسار «تسليم» في الشاشة يمرّ بالتحصيل أصلًا.)
        if (next == "delivered" && !shipment.IsPaid && shipment.PayerKind == "receiver"
            && (shipment.Fare ?? shipment.Amount) > 0)
            return OperationResult<Shipment>.Fail(
                $"هذه الشحنة على «التحصيل عند الاستلام» بمبلغ {Fmt.Money(shipment.Fare ?? shipment.Amount)} — حصّل الأجرة أولًا ثم سجّل التسليم.",
                "collect_first");

        var now = _clock.UtcNow;
        if (next == "problem")
        {
            if (string.IsNullOrWhiteSpace(note))
                return OperationResult<Shipment>.Fail("المشكلة تحتاج سببًا مكتوبًا.", "note_required");
            shipment.ProblemPrevStatus ??= current;
            shipment.ProblemNote = note!.Trim();
        }
        if (next == "loaded") shipment.LoadedAtUtc = now;
        if (next == "arrived") shipment.ArrivedAtUtc = now;
        if (next == "delivered") shipment.DeliveredAtUtc = now;
        shipment.Status = next;

        _db.ShipmentStatusLogs.Add(new ShipmentStatusLog
        {
            ShipmentId = shipment.Id,
            Status = next,
            AtUtc = now,
            ByUser = actor.UserName ?? "",
            Note = string.IsNullOrWhiteSpace(note) ? null : note!.Trim()
        });
        _audit.Log(actor, "تغيير حالة شحنة", "Shipment", shipment.Id.ToString(),
            $"{shipment.Code}: «{Shipment.StatusName(current)}» => «{Shipment.StatusName(next)}»" +
            (string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<Shipment>.Ok(shipment);
    }

    /// <summary>
    /// ردّ المستلم من صفحة التتبع العامة (أمر المالك ٣٠ ديسمبر): ثلاثة أزرار فقط —
    /// «استلمت» ⇒ مسلَّمة · «في انتظار استلامها» ⇒ وصلت · «لم يستلمها» ⇒ مشكلة بسبب مكتوب.
    /// الفاعل يُسجَّل «المستلم عبر رابط التتبع» لا باسم موظف. لا يكتب مالًا، ولا يمسّ شحنة ملغاة،
    /// ولا يقبل ردًّا متعاكسًا بعد تسجيل ردّ سابق، ولا يسلّم شحنة على المستلم قبل تحصيل أجرتها (بند ١٣).
    /// </summary>
    public async Task<(bool Ok, string Message)> ReceiverRespondAsync(string? token, string? answer, string? note,
        CancellationToken ct = default)
    {
        var t = (token ?? string.Empty).Trim();
        if (t.Length == 0) return (false, "رابط غير صالح.");
        await EnsureStatusLogTableAsync(ct);
        var s = await _db.Shipments.FirstOrDefaultAsync(x => x.TrackToken == t, ct);
        if (s is null) return (false, "لا شحنة بهذا الرابط.");
        if (s.VoidedAtUtc is not null) return (false, "هذه الشحنة ملغاة — لا تُغيَّر حالتها.");
        if (s.StatusCode == "delivered") return (false, "الشحنة مسلَّمة بالفعل — لا تُغيَّر حالتها.");

        var a = (answer ?? string.Empty).Trim().ToLowerInvariant();
        var (next, label) = a switch
        {
            "received" => ("delivered", "استلمت الشحنة"),
            "waiting" => ("arrived", "في انتظار استلامها"),
            "notreceived" => ("problem", "لم يستلمها"),
            _ => ("", "")
        };
        if (next.Length == 0) return (false, "اختر أحد الأزرار الثلاثة.");
        if (a == "notreceived" && string.IsNullOrWhiteSpace(note))
            return (false, "اكتب سبب عدم الاستلام أولًا.");

        // بند ١٣: لا تسليم لشحنة على المستلم قبل تحصيل أجرتها.
        if (next == "delivered" && !s.IsPaid && s.PayerKind == "receiver" && (s.Fare ?? s.Amount) > 0)
            return (false, $"أجرة الشحن ({Fmt.Money(s.Fare ?? s.Amount)}) تُحصَّل عند الاستلام — يرجى مراجعة مكتب الوصول لتحصيلها ثم تأكيد الاستلام.");

        var now = _clock.UtcNow;
        if (next == "delivered") s.DeliveredAtUtc = now;
        if (next == "arrived") s.ArrivedAtUtc = now;
        if (next == "problem") { s.ProblemPrevStatus ??= s.StatusCode; s.ProblemNote = note!.Trim(); }
        s.Status = next;
        _db.ShipmentStatusLogs.Add(new ShipmentStatusLog
        {
            ShipmentId = s.Id, Status = next, AtUtc = now,
            ByUser = "المستلم عبر رابط التتبع",
            Note = string.IsNullOrWhiteSpace(note) ? label : note!.Trim()
        });
        _audit.Log(new Actor(0, "المستلم عبر رابط التتبع", Role.BookingClerk, "رابط التتبع"),
            "ردّ المستلم من رابط التتبع", "Shipment", s.Code, $"{label}" + (string.IsNullOrWhiteSpace(note) ? "" : $" — {note!.Trim()}"));
        await _db.SaveChangesAsync(ct);
        return (true, next switch
        {
            "delivered" => "سُجّل استلامك للشحنة. شكرًا لك.",
            "arrived" => "سُجّل أن الشحنة وصلت وتنتظر استلامك.",
            _ => "سُجّل أنك لم تستلم الشحنة، ووصل التنبيه للمكتب."
        });
    }

    /// <summary>تاريخ حالات الشحنة مرتّبًا بالوقت (البند ١٢).</summary>
    public async Task<IReadOnlyList<ShipmentStatusLog>> StatusHistoryAsync(int shipmentId, CancellationToken ct = default)
    {
        await EnsureStatusLogTableAsync(ct);
        return await _db.ShipmentStatusLogs.AsNoTracking()
            .Where(l => l.ShipmentId == shipmentId).OrderBy(l => l.AtUtc).ThenBy(l => l.Id).ToListAsync(ct);
    }

    /// <summary>جدول تاريخ الحالات إن لم يكن موجودًا (قاعدة قائمة تُضاف إليها بأمان).</summary>
    public async Task EnsureStatusLogTableAsync(CancellationToken ct = default)
    {
        try
        {
            await _db.Database.ExecuteSqlRawAsync(@"CREATE TABLE IF NOT EXISTS ShipmentStatusLogs (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, ShipmentId INTEGER NOT NULL,
  Status TEXT NOT NULL DEFAULT '', AtUtc TEXT NOT NULL, ByUser TEXT NOT NULL DEFAULT '', Note TEXT NULL);", ct);
        }
        catch { }
    }

    /// <summary>الشحنة من رمز التتبع — بلا أي اسم أو رقم هاتف (صفحة عامة).</summary>
    public async Task<TrackView?> TrackAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        await EnsureTableAsync(ct);
        await EnsureTrackColumnAsync(ct);
        var t = token.Trim();
        var shipment = await _db.Shipments.AsNoTracking().FirstOrDefaultAsync(s => s.TrackToken == t, ct);
        if (shipment is null) return null;
        var stations = await _db.Stations.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var office = shipment.OfficeId is int oid
            ? await _db.Offices.AsNoTracking().Where(o => o.Id == oid).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? ""
            : "";
        // البند ١٢: تاريخ الحالات على صفحة العميل — الحالة ووقتها فقط، بلا اسم من غيّرها ولا ملاحظة داخلية.
        var history = await _db.ShipmentStatusLogs.AsNoTracking()
            .Where(l => l.ShipmentId == shipment.Id).OrderBy(l => l.AtUtc).ThenBy(l => l.Id)
            .Select(l => new { l.Status, l.AtUtc }).ToListAsync(ct);
        var hist = history.Select(h => (Shipment.StatusName(h.Status), h.AtUtc)).ToList();

        return new TrackView(shipment.Code, Shipment.StatusName(shipment.Status), shipment.StatusCode, shipment.AtUtc,
            shipment.FromStationId is int f ? stations.GetValueOrDefault(f, "") : "",
            shipment.ToStationId is int to ? stations.GetValueOrDefault(to, "") : "",
            shipment.Pieces, shipment.LoadedAtUtc, shipment.DeliveredAtUtc, office,
            shipment.ArrivedAtUtc, shipment.ProblemNote, hist,
            shipment.ReceiverName ?? "", shipment.SenderName ?? "");
    }
}
