namespace CodeBus.Web.Models;

/// <summary>أرشفة التذاكر: كم تذكرة ستُنقل، وما هو المؤرشف بالفعل (نقل لا حذف، وكل سطر قابل للاسترجاع).</summary>
public sealed class ArchiveViewModel
{
    public int ArchivableCount { get; init; }
    public int ArchivedCount { get; init; }
    public int LiveTickets { get; init; }
    public int DaysOld { get; init; } = 365;
    public IReadOnlyList<CodeBus.Core.Services.TicketArchiveService.ArchivedRow> Rows { get; init; }
        = Array.Empty<CodeBus.Core.Services.TicketArchiveService.ArchivedRow>();
}
