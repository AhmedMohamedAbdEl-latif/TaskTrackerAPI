using System.Text.Json;

namespace TaskTrackerAPI.Services;

public sealed class AuditLogWriter(
    TaskTrackerContext context,
    ICurrentUserService currentUser,
    IHttpContextAccessor httpContextAccessor) : IAuditLogWriter
{
    public void Record(string action, string entityType, object entityId, int? projectId = null, object? details = null)
    {
        context.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUser.UserId,
            Action = action,
            EntityType = entityType,
            EntityId = Convert.ToString(entityId, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            ProjectId = projectId,
            CreatedAtUtc = DateTime.UtcNow,
            TraceId = httpContextAccessor.HttpContext?.TraceIdentifier ?? string.Empty,
            DetailsJson = details is null ? null : JsonSerializer.Serialize(details)
        });
    }
}
