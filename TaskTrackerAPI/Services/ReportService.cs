using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public interface IReportService
{
    Task<ServiceResult<ProjectReportDto>> GetProjectReportAsync(int projectId, CancellationToken cancellationToken = default);
}

public sealed class ReportService(TaskTrackerContext context, ICurrentUserService currentUser, IProjectPermissionService permissions) : IReportService
{
    public async Task<ServiceResult<ProjectReportDto>> GetProjectReportAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<ProjectReportDto>();
        if (!currentUser.UserId.HasValue)
        {
            result.ErrorType = ServiceErrorType.Unauthorized;
            result.Errors.Add("User is not authenticated.");
            return result;
        }
        if (!await context.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            result.ErrorType = ServiceErrorType.NotFound;
            result.Errors.Add("Project not found.");
            return result;
        }
        if (!currentUser.IsAdmin && !await permissions.HasAsync(currentUser.UserId.Value, projectId, ProjectPermissionKeys.ReportsRead, cancellationToken))
        {
            result.ErrorType = ServiceErrorType.Forbidden;
            result.Errors.Add("You do not have permission to view this report.");
            return result;
        }

        var todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        var tasks = context.Tasks.AsNoTracking().Where(t => t.ProjectId == projectId);
        var report = new ProjectReportDto
        {
            ProjectId = projectId,
            TotalTasks = await tasks.CountAsync(cancellationToken),
            ToDo = await tasks.CountAsync(t => t.Status == ProjectTaskStatus.ToDo, cancellationToken),
            InProgress = await tasks.CountAsync(t => t.Status == ProjectTaskStatus.InProgress, cancellationToken),
            Done = await tasks.CountAsync(t => t.Status == ProjectTaskStatus.Done, cancellationToken),
            Cancelled = await tasks.CountAsync(t => t.Status == ProjectTaskStatus.Cancelled, cancellationToken),
            OverdueOpenTasks = await tasks.CountAsync(t => t.DueDate < todayUtc &&
                (t.Status == ProjectTaskStatus.ToDo || t.Status == ProjectTaskStatus.InProgress), cancellationToken)
        };
        report.MemberWorkload = await context.ProjectParticipants.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.IsActive)
            .Select(m => new MemberTaskLoadDto
            {
                UserId = m.UserId,
                Name = m.User.Name,
                OpenTasks = tasks.Count(t => t.AssignedUserId == m.UserId &&
                    (t.Status == ProjectTaskStatus.ToDo || t.Status == ProjectTaskStatus.InProgress)),
                OverdueTasks = tasks.Count(t => t.AssignedUserId == m.UserId && t.DueDate < todayUtc &&
                    (t.Status == ProjectTaskStatus.ToDo || t.Status == ProjectTaskStatus.InProgress))
            }).OrderByDescending(m => m.OpenTasks).ThenBy(m => m.Name).ToListAsync(cancellationToken);
        result.Success = true;
        result.Data = report;
        return result;
    }
}
