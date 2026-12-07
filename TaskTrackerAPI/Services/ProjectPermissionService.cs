using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public sealed class ProjectPermissionService(TaskTrackerContext context) : IProjectPermissionService
{
    public async Task<List<string>> GetGrantedAsync(int userId, int projectId, CancellationToken cancellationToken = default)
    {
        if (await context.Users.AnyAsync(u => u.Id == userId && u.IsActive && u.IsSuperAdmin, cancellationToken))
            return ProjectPermissionKeys.Catalog.Keys.OrderBy(key => key).ToList();

        var isProjectOwner = await context.ProjectParticipants.AnyAsync(m =>
            m.UserId == userId && m.ProjectId == projectId && m.IsActive && m.IsOwner &&
            m.User.IsActive && m.Project.ArchivedAtUtc == null, cancellationToken);

        var activeKeys = await context.ProjectParticipants
            .Where(m => m.UserId == userId && m.ProjectId == projectId && m.IsActive && m.User.IsActive &&
                m.Project.ArchivedAtUtc == null && m.Role != null && m.Role.IsActive)
            .SelectMany(m => m.Role!.RolePermissions.Select(rp => rp.Permission.Key))
            .Distinct().ToListAsync(cancellationToken);

        if (!isProjectOwner)
            activeKeys.RemoveAll(ProjectPermissionKeys.IsOwnerOnly);

        if (activeKeys.Count > 0) return activeKeys.OrderBy(key => key).ToList();

        var archivedReadKeys = new[]
        {
            ProjectPermissionKeys.ProjectsRead, ProjectPermissionKeys.TasksRead,
            ProjectPermissionKeys.CommentsRead, ProjectPermissionKeys.MembersRead,
            ProjectPermissionKeys.ReportsRead, ProjectPermissionKeys.AuditRead,
            ProjectPermissionKeys.ProjectsRestore
        };
        return await context.ProjectParticipants
            .Where(m => m.UserId == userId && m.ProjectId == projectId && m.IsOwner && !m.IsActive &&
                m.User.IsActive && m.Project.ArchivedAtUtc != null && m.Role != null && m.Role.IsActive)
            .SelectMany(m => m.Role!.RolePermissions.Select(rp => rp.Permission.Key))
            .Where(key => archivedReadKeys.Contains(key))
            .Distinct().OrderBy(key => key).ToListAsync(cancellationToken);
    }

    public async Task<bool> HasAsync(int userId, int projectId, string permissionKey, CancellationToken cancellationToken = default)
    {
        if (await context.Users.AnyAsync(u => u.Id == userId && u.IsActive && u.IsSuperAdmin, cancellationToken))
            return true;

        if (ProjectPermissionKeys.IsOwnerOnly(permissionKey))
        {
            var isArchivedOwnerRead = permissionKey == ProjectPermissionKeys.ProjectsRestore ||
                permissionKey == ProjectPermissionKeys.AuditRead;
            var hasOwnerMembership = await context.ProjectParticipants.AnyAsync(m =>
                m.UserId == userId && m.ProjectId == projectId && m.IsOwner && m.User.IsActive &&
                ((m.IsActive && m.Project.ArchivedAtUtc == null) ||
                 (!m.IsActive && m.Project.ArchivedAtUtc != null && isArchivedOwnerRead)),
                cancellationToken);
            if (!hasOwnerMembership) return false;
        }

        var activeGrant = await context.ProjectParticipants.AnyAsync(m =>
            m.UserId == userId && m.ProjectId == projectId && m.IsActive && m.User.IsActive &&
            m.Project.ArchivedAtUtc == null &&
            (m.Role != null && m.Role.IsActive &&
                m.Role.RolePermissions.Any(rp => rp.Permission.Key == permissionKey)), cancellationToken);
        if (activeGrant) return true;

        var readOnlyPermission = permissionKey is ProjectPermissionKeys.ProjectsRead or
            ProjectPermissionKeys.TasksRead or ProjectPermissionKeys.CommentsRead or
            ProjectPermissionKeys.MembersRead or ProjectPermissionKeys.ReportsRead or ProjectPermissionKeys.AuditRead;
        if (readOnlyPermission)
            return await context.ProjectParticipants.AnyAsync(m =>
                m.UserId == userId && m.ProjectId == projectId && m.IsOwner && !m.IsActive &&
                m.Project.ArchivedAtUtc != null && m.User.IsActive && m.Role != null && m.Role.IsActive &&
                m.Role.RolePermissions.Any(rp => rp.Permission.Key == permissionKey), cancellationToken);

        return permissionKey == ProjectPermissionKeys.ProjectsRestore &&
            await context.ProjectParticipants.AnyAsync(m =>
                m.UserId == userId && m.ProjectId == projectId && m.IsOwner && !m.IsActive &&
                m.Project.ArchivedAtUtc != null && m.User.IsActive && m.Role != null && m.Role.IsActive &&
                m.Role.RolePermissions.Any(rp => rp.Permission.Key == permissionKey), cancellationToken);
    }
}
