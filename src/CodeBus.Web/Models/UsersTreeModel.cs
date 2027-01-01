using CodeBus.Core.Domain;

namespace CodeBus.Web.Models;

/// <summary>شجرة حسابات الدخول: مجموعة ← مكتب ← حسابات، مع الأعداد.</summary>
public sealed class UsersTreeModel
{
    public List<UsersTreeGroup> Groups { get; set; } = new();
    public int TotalOffices { get; set; }
    public int TotalOfficeUsers { get; set; }
    public int TargetPerOffice { get; set; } = 10;
}

public sealed class UsersTreeGroup
{
    public string Key { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<UsersTreeOffice> Offices { get; set; } = new();
    public int UserCount => Offices.Sum(o => o.Users.Count);
}

public sealed class UsersTreeOffice
{
    public int OfficeId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public List<UsersTreeUser> Users { get; set; } = new();
}

public sealed class UsersTreeUser
{
    public int UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public Role Role { get; set; }
    public bool IsActive { get; set; }
}
