using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public interface IAuditLogService
{
    Task<ServiceResult<PagedResultDto<AuditLogResponseDto>>> GetGlobalAsync(PaginationQueryDto pagination, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken = default);
    Task<ServiceResult<PagedResultDto<AuditLogResponseDto>>> GetProjectAsync(int projectId, PaginationQueryDto pagination, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken = default);
}

public sealed class AuditLogService(TaskTrackerContext context, ICurrentUserService currentUser, IProjectPermissionService permissions) : IAuditLogService
{
    public async Task<ServiceResult<PagedResultDto<AuditLogResponseDto>>> GetGlobalAsync(PaginationQueryDto pagination, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<PagedResultDto<AuditLogResponseDto>>();
        if (!currentUser.IsAdmin) return Fail(result, ServiceErrorType.Forbidden, "Only SuperAdmin can view system-wide audit logs.");
        if (!pagination.IsValid() || (fromUtc.HasValue && toUtc.HasValue && fromUtc > toUtc))
            return Fail(result, ServiceErrorType.Validation, "Invalid pagination or date range.");
        result.Data = await Query(fromUtc, toUtc).OrderByDescending(a => a.CreatedAtUtc)
            .Select(a => new AuditLogResponseDto
            {
                Id = a.Id, ActorUserId = a.ActorUserId, ActorName = a.Actor == null ? null : a.Actor.Name,
                Action = a.Action, EntityType = a.EntityType,
                EntityId = a.EntityId, ProjectId = a.ProjectId, CreatedAtUtc = a.CreatedAtUtc,
                TraceId = a.TraceId, DetailsJson = a.DetailsJson
            }).ToPagedResultAsync(pagination, cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<PagedResultDto<AuditLogResponseDto>>> GetProjectAsync(int projectId, PaginationQueryDto pagination, DateTime? fromUtc, DateTime? toUtc, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<PagedResultDto<AuditLogResponseDto>>();
        if (!pagination.IsValid() || (fromUtc.HasValue && toUtc.HasValue && fromUtc > toUtc))
            return Fail(result, ServiceErrorType.Validation, "Invalid pagination or date range.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
            !await permissions.HasAsync(currentUser.UserId.Value, projectId, ProjectPermissionKeys.AuditRead, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You do not have permission to view this project's audit log.");
        result.Data = await Query(fromUtc, toUtc).Where(a => a.ProjectId == projectId)
            .OrderByDescending(a => a.CreatedAtUtc).Select(a => new AuditLogResponseDto
            {
                Id = a.Id, ActorUserId = a.ActorUserId, ActorName = a.Actor == null ? null : a.Actor.Name,
                Action = a.Action, EntityType = a.EntityType,
                EntityId = a.EntityId, ProjectId = a.ProjectId, CreatedAtUtc = a.CreatedAtUtc,
                TraceId = a.TraceId, DetailsJson = a.DetailsJson
            }).ToPagedResultAsync(pagination, cancellationToken);
        result.Success = true;
        return result;
    }

    private IQueryable<AuditLog> Query(DateTime? fromUtc, DateTime? toUtc)
    {
        var query = context.AuditLogs.AsNoTracking();
        if (fromUtc.HasValue) query = query.Where(a => a.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(a => a.CreatedAtUtc < toUtc.Value);
        return query;
    }

    private static ServiceResult<PagedResultDto<AuditLogResponseDto>> Fail(ServiceResult<PagedResultDto<AuditLogResponseDto>> result, ServiceErrorType type, string message)
    { result.ErrorType = type; result.Errors.Add(message); return result; }
}
