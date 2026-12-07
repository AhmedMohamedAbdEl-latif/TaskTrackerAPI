using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models;

public sealed class ProjectParticipant
{
    public long Id { get; set; }
    public int ProjectId { get; set; }
    public Project Project { get; set; } = null!;
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public int? RoleId { get; set; }
    public AccessRole? Role { get; set; }
    public bool IsOwner { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime JoinedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LeftAtUtc { get; set; }
}
