namespace TaskTrackerAPI.Models;

public sealed class RolePermission
{
    public int RoleId { get; set; }
    public AccessRole Role { get; set; } = null!;
    public int PermissionId { get; set; }
    public Permission Permission { get; set; } = null!;
}
