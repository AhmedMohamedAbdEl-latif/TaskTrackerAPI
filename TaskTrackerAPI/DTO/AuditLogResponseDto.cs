using System.Text.Json.Serialization;

namespace TaskTrackerAPI.DTO;

public sealed class AuditLogResponseDto
{
    public long Id { get; set; }
    public int? ActorUserId { get; set; }
    public string? ActorName { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public int? ProjectId { get; set; }
    [JsonConverter(typeof(TaskTrackerAPI.Validation.UtcDateTimeJsonConverter))]
    public DateTime CreatedAtUtc { get; set; }
    public string TraceId { get; set; } = string.Empty;
    public string? DetailsJson { get; set; }
}
