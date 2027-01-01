using CodeBus.Core.Data;
using CodeBus.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace CodeBus.Core.Services;

/// <summary>
/// البند ٨٠ — رابط دفع للحجز التليفوني.
/// الموظف يُنشئ رابطًا لتذكرة عليها مبلغ متبقٍّ، والعميل يفتحه فيرى المبلغ وبيانات دفع مكتبه،
/// ويُقرّ بأنه حوّل. الإقرار **لا يدخل الخزينة**: التحصيل يبقى بيد الموظف من شاشة التذكرة.
/// </summary>
public sealed class PaymentLinkService
{
    private readonly CodeBusDbContext _db;
    private readonly IAppClock _clock;
    private readonly AuditService _audit;
    private readonly BookingService _booking;

    public PaymentLinkService(CodeBusDbContext db, IAppClock clock, AuditService audit)
    {
        _db = db; _clock = clock; _audit = audit;
        // تسجيل السداد عند تأكيد المكتب يمرّ بنفس مسار البيع (خزينة + قيد + تدقيق) لا بمسار موازٍ.
        _booking = new BookingService(db, clock, audit);
    }

    public async Task EnsureTableAsync(CancellationToken ct = default)
    {
        if (_db.Database.IsSqlServer())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "IF OBJECT_ID(N'[dbo].[PaymentLinks]', N'U') IS NULL CREATE TABLE [dbo].[PaymentLinks] (" +
                "[Id] INT IDENTITY(1,1) NOT NULL CONSTRAINT [PK_PaymentLinks] PRIMARY KEY, [Token] NVARCHAR(40) NOT NULL DEFAULT N'', " +
                "[TicketId] INT NOT NULL DEFAULT 0, [Amount] DECIMAL(18,2) NOT NULL DEFAULT 0, [OfficeId] INT NULL, " +
                "[CreatedAtUtc] DATETIME2 NOT NULL, [ExpiresAtUtc] DATETIME2 NOT NULL, [ClaimedAtUtc] DATETIME2 NULL, " +
                "[ClaimNote] NVARCHAR(300) NULL, [CreatedByUserId] INT NOT NULL DEFAULT 0, [CreatedByName] NVARCHAR(200) NULL);", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PaymentLinks_Token') " +
                "CREATE UNIQUE INDEX [IX_PaymentLinks_Token] ON [dbo].[PaymentLinks] ([Token]);", ct);
            // أعمدة إثبات التحويل وقرار المكتب (أمر المالك ١ يناير ٢٠٢٧) — تُضاف إن لم تكن.
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','ProofPath') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [ProofPath] NVARCHAR(300) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','ProofUploadedAtUtc') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [ProofUploadedAtUtc] DATETIME2 NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','ConfirmedAtUtc') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [ConfirmedAtUtc] DATETIME2 NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','ConfirmedBy') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [ConfirmedBy] NVARCHAR(200) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','RejectedAtUtc') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [RejectedAtUtc] DATETIME2 NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','DecisionNote') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [DecisionNote] NVARCHAR(300) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','PaymentMethod') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [PaymentMethod] NVARCHAR(20) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','DeclaredAmount') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [DeclaredAmount] DECIMAL(18,2) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','ConfirmedAmount') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [ConfirmedAmount] DECIMAL(18,2) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','Code') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [Code] NVARCHAR(12) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','CustomerWallet') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [CustomerWallet] NVARCHAR(40) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','CustomerInsta') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [CustomerInsta] NVARCHAR(80) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','CustomerName') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [CustomerName] NVARCHAR(150) NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','DeletedAtUtc') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [DeletedAtUtc] DATETIME2 NULL;", ct);
            await _db.Database.ExecuteSqlRawAsync(
                "IF COL_LENGTH('dbo.PaymentLinks','DeletedBy') IS NULL ALTER TABLE [dbo].[PaymentLinks] ADD [DeletedBy] NVARCHAR(200) NULL;", ct);
            return;
        }
        await _db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE IF NOT EXISTS PaymentLinks (
  Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, Token TEXT NOT NULL DEFAULT '',
  TicketId INTEGER NOT NULL DEFAULT 0, Amount TEXT NOT NULL DEFAULT '0', OfficeId INTEGER NULL,
  CreatedAtUtc TEXT NOT NULL, ExpiresAtUtc TEXT NOT NULL, ClaimedAtUtc TEXT NULL, ClaimNote TEXT NULL,
  CreatedByUserId INTEGER NOT NULL DEFAULT 0, CreatedByName TEXT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS IX_PaymentLinks_Token ON PaymentLinks (Token);", ct);
        // أعمدة إثبات التحويل وقرار المكتب (أمر المالك ١ يناير ٢٠٢٧) — ALTER يتجاهل الخطأ إن كان العمود موجودًا.
        foreach (var col in new[] {
            "ALTER TABLE PaymentLinks ADD COLUMN ProofPath TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN ProofUploadedAtUtc TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN ConfirmedAtUtc TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN ConfirmedBy TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN RejectedAtUtc TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN DecisionNote TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN PaymentMethod TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN DeclaredAmount TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN ConfirmedAmount TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN Code TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN CustomerWallet TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN CustomerInsta TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN CustomerName TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN DeletedAtUtc TEXT NULL",
            "ALTER TABLE PaymentLinks ADD COLUMN DeletedBy TEXT NULL" })
        {
            try { await _db.Database.ExecuteSqlRawAsync(col, ct); } catch { /* العمود موجود */ }
        }
    }

    public static string NewToken() => Guid.NewGuid().ToString("N")[..18];

    /// <summary>رابط دفع لتذكرة: يُرفض إن لم يكن عليها مبلغ متبقٍّ. يُعيد استخدام رابط ساري لم يُدفع.</summary>
    /// <summary>كود دفع قصير: ٦ خانات بلا حروف/أرقام متشابهة (لا 0/O ولا 1/I) — أمر المالك ١ يناير.</summary>
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private static string NewCode()
    {
        var bytes = new byte[6];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        var chars = new char[6];
        for (var i = 0; i < 6; i++) chars[i] = CodeAlphabet[bytes[i] % CodeAlphabet.Length];
        return new string(chars);
    }

    /// <summary>حفظ رقم محفظة/إنستاباي العميل على الرابط (لإرسال الرابط على واتساب).</summary>
    public async Task<OperationResult> SetCustomerNumbersAsync(Actor actor, int linkId, string? wallet, string? insta, string? name = null, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return OperationResult.Fail("الرابط غير موجود.", "not_found");
        link.CustomerWallet = string.IsNullOrWhiteSpace(wallet) ? null : wallet!.Trim();
        link.CustomerInsta = string.IsNullOrWhiteSpace(insta) ? null : insta!.Trim();
        if (name is not null) link.CustomerName = string.IsNullOrWhiteSpace(name) ? null : name!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "أرقام عميل رابط دفع", "Ticket", link.TicketId.ToString(),
            $"رابط {link.Token} — العميل {(link.CustomerName ?? "—")} — محفظة {(link.CustomerWallet ?? "—")} — إنستاباي {(link.CustomerInsta ?? "—")}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult<PaymentLink>> CreateForTicketAsync(Actor actor, int ticketId,
        int validHours = 48, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return OperationResult<PaymentLink>.Fail("التذكرة غير موجودة.", "not_found");
        if (!actor.CanAccessOffice(ticket.OfficeId)) return OperationResult<PaymentLink>.Fail("هذه التذكرة لمكتب آخر.", "forbidden");
        if (ticket.Status != TicketStatus.Issued) return OperationResult<PaymentLink>.Fail("التذكرة ملغاة — لا رابط دفع عليها.", "ticket_not_issued");
        if (ticket.DueAmount <= 0) return OperationResult<PaymentLink>.Fail("لا مبلغ متبقٍّ على هذه التذكرة — مدفوعة بالكامل.", "nothing_due");

        var now = _clock.UtcNow;
        var existing = await _db.PaymentLinks
            .Where(l => l.TicketId == ticketId && l.ClaimedAtUtc == null && l.ExpiresAtUtc > now)
            .OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            existing.Amount = ticket.DueAmount;   // المبلغ المتبقي قد يتغيّر بعد دفعة جزئية
            await _db.SaveChangesAsync(ct);
            return OperationResult<PaymentLink>.Ok(existing);
        }

        var link = new PaymentLink
        {
            Token = NewToken(), TicketId = ticketId, Amount = ticket.DueAmount, OfficeId = ticket.OfficeId,
            CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(validHours <= 0 ? 48 : validHours),
            CreatedByUserId = actor.UserId, CreatedByName = actor.UserName, Code = NewCode()
        };
        _db.PaymentLinks.Add(link);
        _audit.Log(actor, "إنشاء رابط دفع", "Ticket", ticketId.ToString(),
            $"{ticket.TicketNumber} — مبلغ {Fmt.Money(link.Amount)} — صالح حتى {Fmt.DateTime12(link.ExpiresAtUtc)}");
        await _db.SaveChangesAsync(ct);
        return OperationResult<PaymentLink>.Ok(link);
    }

    public async Task<PaymentLinkView?> GetAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        await EnsureTableAsync(ct);
        var t = token.Trim();
        var link = await _db.PaymentLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Token == t && l.DeletedAtUtc == null, ct);
        if (link is null) return null;
        var officeRow = link.OfficeId is int oid0
            ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid0, ct)
            : null;
        var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == link.TicketId, ct);
        if (ticket is null)
        {
            if (link.TicketId != 0) return null;
            // رابط حر (بلا تذكرة): تذكرة رمزية بالمبلغ واسم العميل حتى تعمل نفس الصفحة بلا فروع.
            ticket = new Ticket
            {
                Id = 0, TicketNumber = "—", PassengerName = link.CustomerName ?? "عميل",
                PassengerPhone = link.CustomerWallet, Price = link.Amount, PaidAmount = 0,
                Status = TicketStatus.Issued, OfficeId = link.OfficeId ?? 0
            };
            return new PaymentLinkView(link, ticket, null, officeRow, _clock.UtcNow);
        }
        var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ticket.TripId, ct);
        return new PaymentLinkView(link, ticket, trip, officeRow, _clock.UtcNow);
    }

    /// <summary>
    /// أمر المالك ١ يناير (نموذج سريع): رابط دفع حر **بلا تذكرة** — يدفع العميل مبلغًا دون حجز مقعد.
    /// لا يُنشئ تذكرة ولا يحتل مقعدًا، وعند التأكيد يُسجَّل سند قبض في خزنة المكتب.
    /// </summary>
    public async Task<OperationResult<PaymentLink>> CreateFreeAsync(Actor actor, int? officeId, string? customerName,
        string? customerWallet, decimal amount, int? ticketId, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        if (amount <= 0) return OperationResult<PaymentLink>.Fail("المبلغ يجب أن يكون أكبر من صفر.", "invalid_amount");
        var now = _clock.UtcNow;
        var link = new PaymentLink
        {
            Token = NewToken(), TicketId = ticketId ?? 0, Amount = decimal.Round(amount, 2), OfficeId = officeId,
            CreatedAtUtc = now, ExpiresAtUtc = now.AddHours(48), CreatedByUserId = actor.UserId, CreatedByName = actor.UserName,
            Code = NewCode(), CustomerName = string.IsNullOrWhiteSpace(customerName) ? null : customerName!.Trim(),
            CustomerWallet = string.IsNullOrWhiteSpace(customerWallet) ? null : customerWallet!.Trim()
        };
        _db.PaymentLinks.Add(link);
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "إنشاء رابط دفع حر", "PaymentLink", link.Id.ToString(),
            $"{Fmt.Money(link.Amount)} — {(link.CustomerName ?? "بلا اسم")} — كود {link.Code}"
            + (ticketId is int tid && tid > 0 ? $" — تذكرة #{tid}" : " — بلا تذكرة"));
        await _db.SaveChangesAsync(ct);
        return OperationResult<PaymentLink>.Ok(link);
    }

    /// <summary>خزنة المكتب الافتراضية (الأولى) — لسند القبض عند تأكيد رابط حر.</summary>
    private async Task<CashBox?> OfficeBoxAsync(int? officeId, CancellationToken ct)
    {
        if (officeId is not int oid) return await _db.CashBoxes.AsNoTracking().OrderBy(b => b.Id).FirstOrDefaultAsync(ct);
        return await _db.CashBoxes.AsNoTracking().Where(b => b.OfficeId == oid).OrderBy(b => b.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>إقرار العميل بأنه حوّل — مرة واحدة، وداخل المهلة. لا يمسّ الخزينة ولا حالة التذكرة.</summary>
    public async Task<OperationResult> ClaimAsync(string? token, string? note, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return OperationResult.Fail("رابط غير صحيح.", "invalid_token");
        await EnsureTableAsync(ct);
        var t = token.Trim();
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Token == t, ct);
        if (link is null) return OperationResult.Fail("رابط غير صحيح.", "invalid_token");
        if (link.ClaimedAtUtc is not null) return OperationResult.Ok();      // الإقرار مرة واحدة
        if (link.ExpiresAtUtc <= _clock.UtcNow) return OperationResult.Fail("انتهت مهلة هذا الرابط — اطلب رابطًا جديدًا من المكتب.", "expired");
        link.ClaimedAtUtc = _clock.UtcNow;
        link.ClaimNote = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// أمر المالك ١ يناير ٢٠٢٧: العميل يرفع صورة/ملف إثبات التحويل من صفحة الدفع نفسها.
    /// الملف يُحفظ على الخادم، ويُسجَّل معه وقت الإرسال — والإقرار يُسجَّل تلقائيًا.
    /// </summary>
    public async Task<OperationResult> AttachProofAsync(string? token, string? note, string? savedPath, string? method = null, decimal? declared = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return OperationResult.Fail("رابط غير صحيح.", "invalid_token");
        await EnsureTableAsync(ct);
        var t = token.Trim();
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Token == t, ct);
        if (link is null) return OperationResult.Fail("رابط غير صحيح.", "invalid_token");
        if (link.ExpiresAtUtc <= _clock.UtcNow) return OperationResult.Fail("انتهت مهلة هذا الرابط — اطلب رابطًا جديدًا من المكتب.", "expired");
        link.ClaimedAtUtc ??= _clock.UtcNow;
        if (!string.IsNullOrWhiteSpace(note)) link.ClaimNote = note!.Trim();
        if (!string.IsNullOrWhiteSpace(savedPath))
        {
            link.ProofPath = savedPath;
            link.ProofUploadedAtUtc = _clock.UtcNow;
        }
        if (!string.IsNullOrWhiteSpace(method)) link.PaymentMethod = method!.Trim();
        if (declared is decimal d && d > 0) link.DeclaredAmount = decimal.Round(d, 2);
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>قائمة «بانتظار تأكيد الدفع»: كل رابط أقرّ العميل بتحويله ولم يُحسم بعد.</summary>
    public async Task<IReadOnlyList<PaymentLinkView>> PendingAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var links = await _db.PaymentLinks.AsNoTracking()
            .Where(l => l.DeletedAtUtc == null && l.ClaimedAtUtc != null && l.ConfirmedAtUtc == null && l.RejectedAtUtc == null)
            .OrderByDescending(l => l.ClaimedAtUtc)
            .Take(200).ToListAsync(ct);
        var outList = new List<PaymentLinkView>();
        foreach (var l in links)
        {
            var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == l.TicketId, ct);
            if (ticket is null && l.TicketId != 0) continue;
            ticket ??= new Ticket { Id = 0, TicketNumber = "—", PassengerName = l.CustomerName ?? "عميل", PassengerPhone = l.CustomerWallet, Price = l.Amount, PaidAmount = 0, Status = TicketStatus.Issued, OfficeId = l.OfficeId ?? 0 };
            var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ticket.TripId, ct);
            var office = l.OfficeId is int oid ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid, ct) : null;
            outList.Add(new PaymentLinkView(l, ticket, trip, office, _clock.UtcNow));
        }
        return outList;
    }

    /// <summary>كل الروابط (شاشة «روابط الدفع») — الأحدث أولًا، بحدّ معقول للشاشة.</summary>
    public async Task<IReadOnlyList<PaymentLinkView>> AllAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var links = await _db.PaymentLinks.AsNoTracking().Where(l => l.DeletedAtUtc == null).OrderByDescending(l => l.Id).Take(500).ToListAsync(ct);
        var outList = new List<PaymentLinkView>();
        foreach (var l in links)
        {
            var ticket = await _db.Tickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == l.TicketId, ct);
            if (ticket is null && l.TicketId != 0) continue;
            ticket ??= new Ticket { Id = 0, TicketNumber = "—", PassengerName = l.CustomerName ?? "عميل", PassengerPhone = l.CustomerWallet, Price = l.Amount, PaidAmount = 0, Status = TicketStatus.Issued, OfficeId = l.OfficeId ?? 0 };
            var trip = await _db.Trips.AsNoTracking().FirstOrDefaultAsync(x => x.Id == ticket.TripId, ct);
            var office = l.OfficeId is int oid ? await _db.Offices.AsNoTracking().FirstOrDefaultAsync(o => o.Id == oid, ct) : null;
            outList.Add(new PaymentLinkView(l, ticket, trip, office, _clock.UtcNow));
        }
        return outList;
    }

    /// <summary>تأكيد المكتب: يُسجّل سداد المبلغ المتبقي على التذكرة (خزينة + قيد) ويُغلق الرابط، بسطر تدقيق.</summary>
    public async Task<OperationResult> ConfirmAsync(Actor actor, int linkId, decimal? amount, CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return OperationResult.Fail("الرابط غير موجود.", "not_found");
        if (link.ConfirmedAtUtc is not null) return OperationResult.Fail("هذا التحويل مؤكَّد بالفعل.", "already");
        if (link.TicketId == 0)
        {
            // رابط حر: سند قبض في خزنة المكتب بنفس آلية البرنامج (VoucherService) — لا قاعدة مالية جديدة.
            var box = await OfficeBoxAsync(link.OfficeId, ct);
            if (box is null) return OperationResult.Fail("لا توجد خزنة لهذا المكتب — اضبط الخزائن أولًا.", "no_cash_box");
            var value0 = decimal.Round(amount is decimal a0 && a0 > 0 ? a0 : link.Amount, 2);
            if (value0 <= 0) return OperationResult.Fail("المبلغ المؤكَّد يجب أن يكون أكبر من صفر.", "invalid_amount");
            var voucher = new VoucherService(_db, _clock, _audit);
            var rec = await voucher.CreateReceiptAsync(actor, box.Id, value0, link.CustomerName ?? "عميل رابط دفع",
                "تحصيل", $"رابط دفع {link.Code ?? link.Token}", link.PaymentMethod, ct);
            if (!rec.Succeeded) return OperationResult.Fail(rec.Error ?? "تعذّر تسجيل سند القبض.", rec.Code ?? "voucher_failed");
            link.ConfirmedAtUtc = _clock.UtcNow;
            link.ConfirmedBy = actor.UserName;
            link.ConfirmedAmount = value0;
            await _db.SaveChangesAsync(ct);
            _audit.Log(actor, "تأكيد تحويل دفع (رابط حر)", "PaymentLink", link.Id.ToString(),
                $"{Fmt.Money(value0)} — {link.CustomerName ?? "بلا اسم"} — {MethodAr(link.PaymentMethod)} — سند {rec.Value!.ReferenceNumber} — كود {link.Code}");
            await _db.SaveChangesAsync(ct);
            return OperationResult.Ok();
        }
        var ticket = await _db.Tickets.FirstOrDefaultAsync(x => x.Id == link.TicketId, ct);
        if (ticket is null) return OperationResult.Fail("التذكرة غير موجودة.", "no_ticket");
        if (ticket.Status != TicketStatus.Issued) return OperationResult.Fail("التذكرة ملغاة — لا يُسجَّل عليها سداد.", "cancelled");
        var due = ticket.DueAmount;
        // أمر المالك ١ يناير: المبلغ المؤكَّد بيد الموظف. افتراضيًا المطلوب، ويُقبل أقل منه (يبقى الباقي مستحقًا)
        // لكن لا يُقبل أكثر من المتبقي، ولا يُقبل صفر.
        var value = decimal.Round(amount is decimal a && a > 0 ? a : due, 2);
        if (value <= 0) return OperationResult.Fail("المبلغ المؤكَّد يجب أن يكون أكبر من صفر.", "invalid_amount");
        if (value > due) return OperationResult.Fail($"المبلغ المؤكَّد أكبر من المتبقي ({Fmt.Money(due)}).", "overpaid");
        if (due > 0)
        {
            var settle = await _booking.SettleAsync(actor, ticket.Id, value, link.PaymentMethod, ct);
            if (!settle.Succeeded) return OperationResult.Fail(settle.Error ?? "تعذّر تسجيل السداد.", settle.Code ?? "settle_failed");
        }
        link.ConfirmedAtUtc = _clock.UtcNow;
        link.ConfirmedBy = actor.UserName;
        link.ConfirmedAmount = value;
        await _db.SaveChangesAsync(ct);
        var diff = link.DeclaredAmount is decimal dec ? decimal.Round(dec - value, 2) : 0m;
        _audit.Log(actor, "تأكيد تحويل دفع", "Ticket", ticket.Id.ToString(),
            $"{ticket.TicketNumber} — المطلوب {Fmt.Money(due)} — المؤكَّد {Fmt.Money(value)} — طريقة {MethodAr(link.PaymentMethod)}"
            + (diff != 0 ? $" — إقرار العميل {Fmt.Money(link.DeclaredAmount ?? 0)} (فرق {Fmt.Money(diff)})" : "")
            + $" — رابط {link.Token}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>رفض المكتب: بسبب مكتوب إلزامي، ويبقى المبلغ مستحقًا على التذكرة. بسطر تدقيق.</summary>
    public async Task<OperationResult> RejectAsync(Actor actor, int linkId, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason!.Trim().Length < 3)
            return OperationResult.Fail("سبب الرفض مطلوب (٣ أحرف على الأقل).", "reason_required");
        await EnsureTableAsync(ct);
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return OperationResult.Fail("الرابط غير موجود.", "not_found");
        link.RejectedAtUtc = _clock.UtcNow;
        link.DecisionNote = reason!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "رفض تحويل دفع", "Ticket", link.TicketId.ToString(),
            $"رابط {link.Token} — السبب: {link.DecisionNote}");
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>
    /// أمر المالك ١:٣٦ — حذف/إلغاء رابط دفع. للمالك وحده. يُوقف الرابط فورًا ويُخفيه من الجداول،
    /// ولا يمسّ أي سند قبض مؤكَّد (المال يبقى كما هو؛ إن لزم عكسه فعكس السند من شاشة السندات).
    /// </summary>
    public async Task<OperationResult> DeleteAsync(Actor actor, int linkId, string? reason, CancellationToken ct = default)
    {
        if (actor.Role != Role.Owner) return OperationResult.Fail("حذف روابط الدفع للمالك وحده.", "forbidden");
        await EnsureTableAsync(ct);
        var link = await _db.PaymentLinks.FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null) return OperationResult.Fail("الرابط غير موجود.", "not_found");
        if (link.DeletedAtUtc is not null) return OperationResult.Ok();
        link.DeletedAtUtc = _clock.UtcNow;
        link.DeletedBy = actor.UserName;
        if (link.ConfirmedAtUtc is null) link.RejectedAtUtc ??= _clock.UtcNow;
        if (!string.IsNullOrWhiteSpace(reason)) link.DecisionNote = reason!.Trim();
        await _db.SaveChangesAsync(ct);
        _audit.Log(actor, "حذف رابط دفع", "PaymentLink", link.Id.ToString(),
            $"كود {link.Code} — {Fmt.Money(link.Amount)} — {(link.CustomerName ?? "بلا اسم")}"
            + (link.ConfirmedAtUtc is null ? " — غير مؤكَّد" : " — كان مؤكَّدًا: السند المالي باقٍ ولا يُمسّ")
            + (string.IsNullOrWhiteSpace(reason) ? "" : " — السبب: " + reason!.Trim()));
        await _db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    /// <summary>اسم طريقة الدفع بالعربي كما يُكتب في سطر التدقيق.</summary>
    public static string MethodAr(string? method) => method switch
    {
        "wallet" => "محفظة إلكترونية",
        "instapay" => "إنستاباي",
        "transfer" => "تحويل بنكي",
        _ => "غير محددة"
    };
}

/// <summary>بيانات صفحة الدفع العامة: التذكرة والرحلة والمكتب والمبلغ المتبقي الآن.</summary>
public sealed record PaymentLinkView(PaymentLink Link, Ticket Ticket, Trip? Trip, Office? Office, DateTime NowUtc)
{
    public decimal Due => Ticket.DueAmount;
    public bool Expired => Link.ExpiresAtUtc <= NowUtc;
    public bool Claimed => Link.ClaimedAtUtc is not null;
    public bool Settled => Due <= 0;
    /// <summary>الرابط صالح حتى الدفع أو انتهاء وقت البيع (إلغاء التذكرة أو قفل/انطلاق الرحلة) أو مهلة الرابط.</summary>
    public bool Open => !Expired && !Settled && Ticket.Status == TicketStatus.Issued
                        && (Trip is null || Trip.Status == TripStatus.Scheduled);
    public string MethodAr => PaymentLinkService.MethodAr(Link.PaymentMethod);
    /// <summary>رابط حر بلا تذكرة (أمر المالك ١:٣٠).</summary>
    public bool Free => Link.TicketId == 0;
}
