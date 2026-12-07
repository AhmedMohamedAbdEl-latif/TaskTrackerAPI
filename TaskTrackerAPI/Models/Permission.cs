using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models;

public sealed class Permission
{
    public int Id { get; set; }
    [MaxLength(100)]
    [Required]
    public string Key { get; set; } = string.Empty;
    [MaxLength(200)]
    public string Description { get; set; } = string.Empty;
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
}
