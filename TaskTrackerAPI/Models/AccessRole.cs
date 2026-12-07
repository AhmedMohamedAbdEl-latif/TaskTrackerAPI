using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models;

public sealed class AccessRole
{
    public int Id { get; set; }
    [MaxLength(80)]
    [Required]
    public string Name { get; set; } = string.Empty;
    [MaxLength(80)]
    [Required]
    public string NormalizedName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public bool IsSystem { get; set; }
    public bool AssignableByProjectOwner { get; set; }
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
    public ICollection<ProjectParticipant> ProjectParticipants { get; set; } = new List<ProjectParticipant>();
}
