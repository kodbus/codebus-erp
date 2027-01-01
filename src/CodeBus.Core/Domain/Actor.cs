namespace CodeBus.Core.Domain;

/// <summary>من يقوم بالعملية الآن: المستخدم ودوره وبيانات الجهاز.</summary>
public sealed record Actor(int UserId, string UserName, Role Role, string? Machine = null, int? OfficeId = null)
{
    public string RoleName => Role.Ar();

    /// <summary>المالك والمدير يريان كل المكاتب، وباقي الأدوار ترى مكتبها فقط.</summary>
    public bool SeesAllOffices => Role is Role.Owner or Role.Manager or Role.Trainer;

    /// <summary>هل يملك هذا المستخدم حق الوصول إلى بيانات هذا المكتب؟</summary>
    public bool CanAccessOffice(int officeId) => SeesAllOffices || OfficeId == officeId;
}
