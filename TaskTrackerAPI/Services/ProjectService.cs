using System.Data;
using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public sealed class ProjectService(
    IProjectRepository projectRepository,
    IUserRepository userRepository,
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUser,
    TaskTrackerContext context,
    IAuditLogWriter audit,
    IProjectPermissionService permissions) : IProjectService
{
    public async Task<ServiceResult<ProjectResponseDto>> CreateAsync(ProjectDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<ProjectResponseDto>();
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            return Fail(result, ServiceErrorType.Unauthorized, "User is not authenticated.");

        var ownerId = currentUser.IsAdmin ? dto.OwnerId : currentUser.UserId.Value;
        if (!currentUser.IsAdmin && dto.OwnerId != ownerId)
            return Fail(result, ServiceErrorType.Forbidden, "You can only create a project for yourself.");

        var owner = await userRepository.FindByIDAsync(ownerId, cancellationToken);
        if (owner is null || !owner.IsActive)
            return Fail(result, ServiceErrorType.NotFound, "An active project owner was not found.");
        if (!await projectRepository.IsUserAvailableForProjectAsync(ownerId, cancellationToken))
            return Fail(result, ServiceErrorType.Conflict, "The project owner is already associated with an active project.");

        await using var tx = await unitOfWork.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var ownerRoleId = await FindRoleIdAsync("PROJECT OWNER", cancellationToken);
        if (!ownerRoleId.HasValue)
            return Fail(result, ServiceErrorType.Conflict, "Project Owner system role is not seeded.");
        var project = new Project { Name = dto.Name.Trim() };
        project.Participants.Add(new ProjectParticipant
        {
            UserId = ownerId,
            RoleId = ownerRoleId.Value,
            IsOwner = true,
            IsActive = true,
            JoinedAtUtc = DateTime.UtcNow
        });
        projectRepository.Create(project);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        audit.Record("Project.Created", "Project", project.Id, project.Id, new { project.Name, OwnerId = ownerId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        result.Success = true;
        result.Data = ProjectMapper.ToResponseDto(project);
        return result;
    }

    // The existing DELETE endpoint is retained as a soft archive operation.
    public async Task<ServiceResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        var project = await projectRepository.FindByIDAsync(id, cancellationToken);
        if (project is null)
            return Fail(result, ServiceErrorType.NotFound, "Project not found.");
        if (!await CanManageProjectAsync(id, ProjectPermissionKeys.ProjectsArchive, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can archive this project.");
        if (project.ArchivedAtUtc.HasValue)
            return Fail(result, ServiceErrorType.Conflict, "Project is already archived.");

        var now = DateTime.UtcNow;
        project.ArchivedAtUtc = now;
        project.ArchivedByUserId = currentUser.UserId;
        foreach (var member in project.Participants.Where(p => p.IsActive))
        {
            member.IsActive = false;
            member.LeftAtUtc = now;
        }

        audit.Record("Project.Archived", "Project", id, id);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult> RestoreAsync(int id, int? newOwnerId = null, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        var project = await projectRepository.FindByIDAsync(id, cancellationToken);
        if (project is null)
            return Fail(result, ServiceErrorType.NotFound, "Project not found.");
        if (!project.ArchivedAtUtc.HasValue)
            return Fail(result, ServiceErrorType.Conflict, "Project is not archived.");

        var previousOwner = project.Participants.FirstOrDefault(p => p.IsOwner);
        if (previousOwner is null)
            return Fail(result, ServiceErrorType.Conflict, "Project has no recorded owner to restore it.");
        var canRestore = currentUser.IsAdmin || (currentUser.UserId == previousOwner.UserId &&
            await permissions.HasAsync(previousOwner.UserId, id, ProjectPermissionKeys.ProjectsRestore, cancellationToken));
        if (!canRestore)
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the previous project owner or SuperAdmin can restore this project.");
        var ownerId = newOwnerId ?? previousOwner.UserId;
        if (!currentUser.IsAdmin && ownerId != previousOwner.UserId)
            return Fail(result, ServiceErrorType.Forbidden, "Only SuperAdmin can choose a replacement owner while restoring a project.");
        var owner = await userRepository.FindByIDAsync(ownerId, cancellationToken);
        if (owner is null || !owner.IsActive)
            return Fail(result, ServiceErrorType.Conflict, "The selected project owner is not active.");
        if (!await projectRepository.IsUserAvailableForProjectAsync(ownerId, cancellationToken))
            return Fail(result, ServiceErrorType.Conflict, "The previous owner is inactive or already associated with another active project.");
        var ownerRoleId = await FindRoleIdAsync("PROJECT OWNER", cancellationToken);
        var memberRoleId = await FindRoleIdAsync("MEMBER", cancellationToken);
        if (!ownerRoleId.HasValue || !memberRoleId.HasValue)
            return Fail(result, ServiceErrorType.Conflict, "Required system roles are not seeded.");

        project.ArchivedAtUtc = null;
        project.ArchivedByUserId = null;
        foreach (var oldOwner in project.Participants.Where(p => p.IsOwner && p.UserId != ownerId))
        {
            oldOwner.IsOwner = false;
            oldOwner.RoleId = memberRoleId;
        }
        var ownerMembership = project.Participants
            .Where(p => p.UserId == ownerId)
            .OrderByDescending(p => p.IsActive)
            .ThenByDescending(p => p.JoinedAtUtc)
            .ThenByDescending(p => p.Id)
            .FirstOrDefault();
        if (ownerMembership is null)
        {
            ownerMembership = new ProjectParticipant
            {
                ProjectId = id,
                UserId = ownerId,
                User = owner,
                RoleId = ownerRoleId,
                IsOwner = true,
                IsActive = true,
                JoinedAtUtc = DateTime.UtcNow
            };
            projectRepository.AddParticipant(ownerMembership);
        }
        else
        {
            ownerMembership.IsOwner = true;
            ownerMembership.IsActive = true;
            ownerMembership.RoleId = ownerRoleId;
            ownerMembership.LeftAtUtc = null;
            ownerMembership.JoinedAtUtc = DateTime.UtcNow;
        }

        // Restore only former members who are still active and have not joined another project.
        // A user can have multiple inactive historical membership rows after being
        // removed and added again. Restore only the newest row for each user;
        // activating every historical row violates the unique active-user index.
        var formerMembers = project.Participants
            .Where(p => !p.IsOwner)
            .GroupBy(p => p.UserId)
            .Select(group => group
                .OrderByDescending(p => p.JoinedAtUtc)
                .ThenByDescending(p => p.Id)
                .First())
            .Where(p => !p.IsActive && p.UserId != ownerId);

        foreach (var member in formerMembers)
        {
            if (member.User.IsActive && await projectRepository.IsUserAvailableForProjectAsync(member.UserId, cancellationToken))
            {
                member.IsActive = true;
                member.LeftAtUtc = null;
                member.JoinedAtUtc = DateTime.UtcNow;
            }
        }

        audit.Record("Project.Restored", "Project", id, id,
            new { PreviousOwnerId = previousOwner.UserId, CurrentOwnerId = ownerId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<List<ProjectParticipantResponseDto>>> GetMembersAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<List<ProjectParticipantResponseDto>>();
        if (!await context.Projects.AnyAsync(p => p.Id == projectId && p.ArchivedAtUtc == null, cancellationToken))
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
            !await permissions.HasAsync(currentUser.UserId.Value, projectId, ProjectPermissionKeys.MembersRead, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You cannot access this project.");
        result.Data = (await projectRepository.GetParticipantsAsync(projectId, cancellationToken))
            .Select(ProjectParticipantMapper.ToResponseDto).ToList();
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<List<UserResponseDto>>> GetAvailableMembersAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<List<UserResponseDto>>();
        if (!await context.Projects.AnyAsync(p => p.Id == projectId && p.ArchivedAtUtc == null, cancellationToken))
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!await CanManageProjectAsync(projectId, ProjectPermissionKeys.MembersManage, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You cannot manage members in this project.");

        result.Data = await context.Users.AsNoTracking()
            .Where(user => user.IsActive && !user.IsSuperAdmin &&
                !context.ProjectParticipants.Any(member => member.UserId == user.Id && member.IsActive))
            .OrderBy(user => user.Name)
            .Select(user => new UserResponseDto
            {
                Id = user.Id,
                Name = user.Name,
                Email = user.Email,
                IsSuperAdmin = user.IsSuperAdmin,
                IsActive = user.IsActive
            }).ToListAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public Task<List<UserResponseDto>> GetAvailableProjectOwnersAsync(CancellationToken cancellationToken = default)
        => context.Users.AsNoTracking()
            .Where(user => user.IsActive && !user.IsSuperAdmin &&
                !context.ProjectParticipants.Any(member => member.UserId == user.Id && member.IsActive))
            .OrderBy(user => user.Name)
            .Select(user => new UserResponseDto
            {
                Id = user.Id, Name = user.Name, Email = user.Email,
                IsSuperAdmin = user.IsSuperAdmin, IsActive = user.IsActive
            }).ToListAsync(cancellationToken);

    public async Task<ServiceResult<CurrentProjectAccessDto>> GetCurrentUserPermissionsAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<CurrentProjectAccessDto>();
        if (!await context.Projects.AnyAsync(p => p.Id == projectId && p.ArchivedAtUtc == null, cancellationToken))
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!currentUser.UserId.HasValue)
            return Fail(result, ServiceErrorType.Unauthorized, "User is not authenticated.");
        var userId = currentUser.UserId.Value;
        if (!currentUser.IsAdmin && !await context.ProjectParticipants.AnyAsync(m =>
            m.ProjectId == projectId && m.UserId == userId && m.IsActive && m.User.IsActive, cancellationToken))
            return Fail(result, ServiceErrorType.Forbidden, "You cannot access this project.");

        result.Data = new CurrentProjectAccessDto
        {
            OwnerId = await context.ProjectParticipants.Where(m => m.ProjectId == projectId && m.IsOwner && m.IsActive)
                .Select(m => m.UserId).FirstOrDefaultAsync(cancellationToken),
            IsOwner = await projectRepository.IsProjectOwnerAsync(projectId, userId, cancellationToken),
            PermissionKeys = await permissions.GetGrantedAsync(userId, projectId, cancellationToken)
        };
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<ProjectParticipantResponseDto>> AddMemberAsync(int projectId, AddProjectMemberDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<ProjectParticipantResponseDto>();
        var project = await projectRepository.FindByIDAsync(projectId, cancellationToken);
        if (project is null || project.ArchivedAtUtc.HasValue)
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!await CanManageProjectAsync(projectId, ProjectPermissionKeys.MembersManage, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can manage project members.");
        var user = await userRepository.FindByIDAsync(dto.UserId, cancellationToken);
        if (user is null || !user.IsActive)
            return Fail(result, ServiceErrorType.NotFound, "An active user was not found.");
        if (!await projectRepository.IsUserAvailableForProjectAsync(dto.UserId, cancellationToken))
            return Fail(result, ServiceErrorType.Conflict, "User is already associated with an active project.");

        var role = dto.RoleId.HasValue
            ? await context.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
                .FirstOrDefaultAsync(r => r.Id == dto.RoleId && r.IsActive, cancellationToken)
            : await context.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
                .FirstOrDefaultAsync(r => r.NormalizedName == "MEMBER" && r.IsActive, cancellationToken);
        if (role is null || (role.IsSystem && role.NormalizedName == "PROJECT OWNER") ||
            (!currentUser.IsAdmin && !role.AssignableByProjectOwner))
            return Fail(result, ServiceErrorType.Validation, "The selected role is unavailable for assignment by this project owner.");
        if (dto.RoleId.HasValue && !currentUser.IsAdmin && currentUser.UserId.HasValue &&
            !await permissions.HasAsync(currentUser.UserId.Value, projectId, ProjectPermissionKeys.MembersAssignRole, cancellationToken))
            return Fail(result, ServiceErrorType.Forbidden, "You do not have permission to assign roles to project members.");

        var participant = new ProjectParticipant
        {
            ProjectId = projectId, UserId = dto.UserId, RoleId = role.Id,
            IsActive = true, JoinedAtUtc = DateTime.UtcNow
        };
        projectRepository.AddParticipant(participant);
        audit.Record("ProjectMember.Added", "ProjectParticipant", dto.UserId, projectId,
            new { UserId = dto.UserId, RoleId = role.Id, Role = role.Name });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        participant.User = user;
        participant.Role = role;
        result.Data = ProjectParticipantMapper.ToResponseDto(participant);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult> RemoveMemberAsync(int projectId, int userId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        if (!await CanManageProjectAsync(projectId, ProjectPermissionKeys.MembersManage, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can manage project members.");
        var participant = await projectRepository.GetParticipantAsync(projectId, userId, cancellationToken: cancellationToken);
        if (participant is null)
            return Fail(result, ServiceErrorType.NotFound, "Active project member not found.");
        if (participant.IsOwner)
            return Fail(result, ServiceErrorType.Conflict, "Transfer project ownership before removing the owner.");
        var hasOpenTasks = await context.Tasks.AnyAsync(t => t.ProjectId == projectId && t.AssignedUserId == userId &&
            (t.Status == ProjectTaskStatus.ToDo || t.Status == ProjectTaskStatus.InProgress), cancellationToken);
        if (hasOpenTasks)
            return Fail(result, ServiceErrorType.Conflict, "Reassign or cancel this member's open tasks before removing them.");

        participant.IsActive = false;
        participant.LeftAtUtc = DateTime.UtcNow;
        audit.Record("ProjectMember.Removed", "ProjectParticipant", participant.Id, projectId,
            new { UserId = userId, RoleId = participant.RoleId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult> AssignMemberRoleAsync(int projectId, int userId, int roleId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        if (!await CanManageProjectAsync(projectId, ProjectPermissionKeys.MembersAssignRole, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can assign project roles.");
        var member = await projectRepository.GetParticipantAsync(projectId, userId, cancellationToken: cancellationToken);
        if (member is null || member.IsOwner)
            return Fail(result, ServiceErrorType.NotFound, "Active project member not found.");
        var role = await context.Roles.FirstOrDefaultAsync(r => r.Id == roleId && r.IsActive, cancellationToken);
        if (role is null || (role.IsSystem && role.NormalizedName == "PROJECT OWNER") ||
            (!currentUser.IsAdmin && !role.AssignableByProjectOwner))
            return Fail(result, ServiceErrorType.Validation, "The selected role is unavailable for assignment by this project owner.");
        var oldRoleId = member.RoleId;
        member.RoleId = roleId;
        audit.Record("ProjectMember.RoleAssigned", "ProjectParticipant", member.Id, projectId,
            new { UserId = userId, OldRoleId = oldRoleId, NewRoleId = roleId, role.Name });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<List<AccessRoleResponseDto>>> GetAssignableRolesAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<List<AccessRoleResponseDto>>();
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
            !await projectRepository.IsProjectOwnerAsync(projectId, currentUser.UserId.Value, cancellationToken) ||
            !await permissions.HasAsync(currentUser.UserId.Value, projectId, ProjectPermissionKeys.MembersAssignRole, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can view assignable roles.");
        if (!await context.Projects.AnyAsync(p => p.Id == projectId && p.ArchivedAtUtc == null, cancellationToken))
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        result.Data = await context.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
            .Where(r => r.IsActive && (currentUser.IsAdmin || r.AssignableByProjectOwner))
            .OrderBy(r => r.Name).Select(r => new AccessRoleResponseDto
            {
                Id = r.Id, Name = r.Name, IsActive = r.IsActive, IsSystem = r.IsSystem,
                AssignableByProjectOwner = r.AssignableByProjectOwner,
                PermissionKeys = r.RolePermissions.Select(rp => rp.Permission.Key).OrderBy(k => k).ToList()
            }).ToListAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult> TransferOwnerAsync(int projectId, int newOwnerId, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        var project = await projectRepository.FindByIDAsync(projectId, cancellationToken);
        if (project is null || project.ArchivedAtUtc.HasValue)
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!await CanManageProjectAsync(projectId, ProjectPermissionKeys.ProjectsTransferOwnership, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can transfer ownership.");
        var oldOwner = project.Participants.FirstOrDefault(p => p.IsOwner && p.IsActive);
        var nextOwner = project.Participants.FirstOrDefault(p => p.UserId == newOwnerId && p.IsActive);
        if (oldOwner is null || nextOwner is null || nextOwner.IsOwner)
            return Fail(result, ServiceErrorType.Validation, "The new owner must be an active member of this project.");

        oldOwner.IsOwner = false;
        var ownerRoleId = await FindRoleIdAsync("PROJECT OWNER", cancellationToken);
        var memberRoleId = await FindRoleIdAsync("MEMBER", cancellationToken);
        if (!ownerRoleId.HasValue || !memberRoleId.HasValue)
            return Fail(result, ServiceErrorType.Conflict, "Required system roles are not seeded.");
        oldOwner.RoleId = memberRoleId;
        nextOwner.IsOwner = true;
        nextOwner.RoleId = ownerRoleId;
        audit.Record("Project.OwnerTransferred", "Project", projectId, projectId,
            new { PreviousOwnerId = oldOwner.UserId, NewOwnerId = newOwnerId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ProjectResponseDto?> FindByIDAsync(int id, CancellationToken cancellationToken = default)
    {
        var project = await projectRepository.FindByIDAsync(id, cancellationToken);
        if (project is null) return null;
        if (project.ArchivedAtUtc.HasValue)
        {
            var wasOwner = currentUser.UserId.HasValue && await permissions.HasAsync(currentUser.UserId.Value,
                id, ProjectPermissionKeys.ProjectsRead, cancellationToken);
            if (!currentUser.IsAdmin && !wasOwner) return null;
        }
        else if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
                 !await permissions.HasAsync(currentUser.UserId.Value, id, ProjectPermissionKeys.ProjectsRead, cancellationToken))) return null;
        return ProjectMapper.ToResponseDto(project);
    }

    public async Task<PagedResultDto<ProjectResponseDto>> GetAllAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => currentUser.IsAdmin
            ? await projectRepository.GetPagedAsync(pagination, cancellationToken)
            : currentUser.UserId.HasValue
                ? await projectRepository.GetAccessiblePagedAsync(currentUser.UserId.Value, pagination, cancellationToken)
                : new PagedResultDto<ProjectResponseDto> { PageNumber = pagination.PageNumber, PageSize = pagination.PageSize };

    public async Task<ServiceResult<ProjectResponseDto>> UpdateAsync(int id, ProjectDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<ProjectResponseDto>();
        var project = await projectRepository.FindByIDAsync(id, cancellationToken);
        if (project is null || project.ArchivedAtUtc.HasValue)
            return Fail(result, ServiceErrorType.NotFound, "Active project not found.");
        if (!await CanManageProjectAsync(id, ProjectPermissionKeys.ProjectsUpdate, cancellationToken))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "Only the project owner or SuperAdmin can update this project.");
        var ownerId = project.Participants.FirstOrDefault(p => p.IsOwner && p.IsActive)?.UserId;
        if (dto.OwnerId != ownerId)
            return Fail(result, ServiceErrorType.Validation, "Use the ownership transfer endpoint to change the project owner.");
        project.Name = dto.Name.Trim();
        audit.Record("Project.Updated", "Project", id, id, new { project.Name });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        result.Data = ProjectMapper.ToResponseDto(project);
        return result;
    }

    public Task<PagedResultDto<ProjectResponseDto>> GetAllProjectedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => projectRepository.GetPagedAsync(pagination, cancellationToken);

    public async Task<PagedResultDto<ProjectResponseDto>> GetArchivedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
    {
        var query = context.Projects.AsNoTracking().Where(p => p.ArchivedAtUtc != null);
        if (!currentUser.IsAdmin)
        {
            if (!currentUser.UserId.HasValue)
                return new PagedResultDto<ProjectResponseDto> { PageNumber = pagination.PageNumber, PageSize = pagination.PageSize };
            var userId = currentUser.UserId.Value;
            query = query.Where(p => p.Participants.Any(m => m.UserId == userId && m.IsOwner && !m.IsActive &&
                m.Role != null && m.Role.IsActive &&
                m.Role.RolePermissions.Any(rp => rp.Permission.Key == ProjectPermissionKeys.ProjectsRestore)));
        }
        return await query.OrderByDescending(p => p.ArchivedAtUtc)
            .Select(p => new ProjectResponseDto
            {
                Id = p.Id,
                Name = p.Name,
                OwnerId = p.Participants.Where(m => m.IsOwner).Select(m => m.UserId).FirstOrDefault(),
                IsArchived = true
            }).ToPagedResultAsync(pagination, cancellationToken);
    }

    private async Task<bool> CanManageProjectAsync(int projectId, string permissionKey, CancellationToken cancellationToken)
        => currentUser.IsAdmin || (currentUser.UserId.HasValue &&
            await projectRepository.IsProjectOwnerAsync(projectId, currentUser.UserId.Value, cancellationToken) &&
            await permissions.HasAsync(currentUser.UserId.Value, projectId, permissionKey, cancellationToken));

    private async Task<int?> FindRoleIdAsync(string normalizedName, CancellationToken cancellationToken)
        => await context.Roles.Where(r => r.NormalizedName == normalizedName && r.IsActive)
            .Select(r => (int?)r.Id).FirstOrDefaultAsync(cancellationToken);

    private static ServiceResult Fail(ServiceResult result, ServiceErrorType error, string message)
    {
        result.ErrorType = error;
        result.Errors.Add(message);
        return result;
    }

    private static ServiceResult<T> Fail<T>(ServiceResult<T> result, ServiceErrorType error, string message)
    {
        result.ErrorType = error;
        result.Errors.Add(message);
        return result;
    }
}
