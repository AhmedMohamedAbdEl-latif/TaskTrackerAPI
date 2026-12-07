namespace TaskTrackerAPI.Services;

public interface IAuditLogWriter
{
    void Record(string action, string entityType, object entityId, int? projectId = null, object? details = null);
}
