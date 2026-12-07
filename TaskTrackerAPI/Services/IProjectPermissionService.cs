namespace TaskTrackerAPI.Services;

public interface IProjectPermissionService
{
    Task<bool> HasAsync(int userId, int projectId, string permissionKey, CancellationToken cancellationToken = default);
    Task<List<string>> GetGrantedAsync(int userId, int projectId, CancellationToken cancellationToken = default);
}
