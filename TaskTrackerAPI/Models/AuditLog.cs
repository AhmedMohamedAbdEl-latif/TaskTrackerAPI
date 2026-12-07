using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models;

public sealed class AuditLog
{
    public long Id { get; set; }
    public int? ActorUserId { get; set; }
    public User? Actor { get; set; }
    [MaxLength(80)]
    public string Action { get; set; } = string.Empty;
    [MaxLength(80)]
    public string EntityType { get; set; } = string.Empty;
    [MaxLength(100)]
    public string EntityId { get; set; } = string.Empty;
    public int? ProjectId { get; set; }
    public Project? Project { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(100)]
    public string TraceId { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }
}
