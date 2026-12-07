using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public interface IAccessRoleService
{
    Task<ServiceResult<List<AccessRoleResponseDto>>> GetRolesAsync(CancellationToken cancellationToken = default);
    Task<List<PermissionResponseDto>> GetPermissionsAsync(CancellationToken cancellationToken = default);
    Task<ServiceResult<AccessRoleResponseDto>> CreateAsync(SaveAccessRoleDto dto, CancellationToken cancellationToken = default);
    Task<ServiceResult<AccessRoleResponseDto>> UpdateAsync(int id, SaveAccessRoleDto dto, CancellationToken cancellationToken = default);
    Task<ServiceResult> DeactivateAsync(int id, CancellationToken cancellationToken = default);
}

public sealed class AccessRoleService(TaskTrackerContext context, ICurrentUserService currentUser, IAuditLogWriter audit) : IAccessRoleService
{
    public async Task<ServiceResult<List<AccessRoleResponseDto>>> GetRolesAsync(CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<List<AccessRoleResponseDto>>();
        if (!currentUser.IsAdmin) return Forbidden(result);
        result.Data = await context.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
            .OrderBy(r => r.Name).Select(r => new AccessRoleResponseDto
            {
                Id = r.Id, Name = r.Name, IsActive = r.IsActive, IsSystem = r.IsSystem,
                AssignableByProjectOwner = r.AssignableByProjectOwner,
                PermissionKeys = r.RolePermissions.Select(rp => rp.Permission.Key).OrderBy(k => k).ToList()
            }).ToListAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<List<PermissionResponseDto>> GetPermissionsAsync(CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAdmin) return new();
        var ownerOnlyKeys = ProjectPermissionKeys.OwnerOnly.ToArray();
        return await context.Permissions.AsNoTracking().OrderBy(p => p.Key)
            .Select(p => new PermissionResponseDto
            {
                Key = p.Key,
                Description = p.Description,
                IsOwnerOnly = ownerOnlyKeys.Contains(p.Key)
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<ServiceResult<AccessRoleResponseDto>> CreateAsync(SaveAccessRoleDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<AccessRoleResponseDto>();
        if (!currentUser.IsAdmin) return Forbidden(result);
        var validation = await ValidateAsync(dto);
        if (validation is not null) return Fail(result, validation, ServiceErrorType.Validation);
        var normalizedName = dto.Name.Trim().ToUpperInvariant();
        if (normalizedName is "MEMBER" or "PROJECT OWNER")
            return Fail(result, "This role name is reserved for a system role.", ServiceErrorType.Validation);
        if (await context.Roles.AnyAsync(r => r.NormalizedName == normalizedName, cancellationToken))
            return Fail(result, "A role with this name already exists.", ServiceErrorType.Conflict);
        var permissions = await context.Permissions.Where(p => dto.PermissionKeys.Contains(p.Key)).ToListAsync(cancellationToken);
        var role = new AccessRole
        {
            Name = dto.Name.Trim(), NormalizedName = normalizedName,
            AssignableByProjectOwner = dto.AssignableByProjectOwner, IsActive = true,
            RolePermissions = permissions.Select(p => new RolePermission { Permission = p }).ToList()
        };
        await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        context.Roles.Add(role);
        await context.SaveChangesAsync(cancellationToken);
        audit.Record("Role.Created", "Role", role.Id, details: new { role.Name, PermissionKeys = dto.PermissionKeys });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        result.Success = true;
        result.Data = Map(role);
        return result;
    }

    public async Task<ServiceResult<AccessRoleResponseDto>> UpdateAsync(int id, SaveAccessRoleDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<AccessRoleResponseDto>();
        if (!currentUser.IsAdmin) return Forbidden(result);
        var role = await context.Roles.Include(r => r.RolePermissions).ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (role is null) return Fail(result, "Role not found.", ServiceErrorType.NotFound);
        var validation = await ValidateAsync(dto);
        if (validation is not null) return Fail(result, validation, ServiceErrorType.Validation);
        var normalizedName = dto.Name.Trim().ToUpperInvariant();
        if (role.IsSystem && (normalizedName != role.NormalizedName || dto.AssignableByProjectOwner != role.AssignableByProjectOwner))
            return Fail(result, "System role names and assignment rules cannot be changed.", ServiceErrorType.Validation);
        if (await context.Roles.AnyAsync(r => r.Id != id && r.NormalizedName == normalizedName, cancellationToken))
            return Fail(result, "A role with this name already exists.", ServiceErrorType.Conflict);
        var old = new { role.Name, PermissionKeys = role.RolePermissions.Select(rp => rp.Permission.Key).OrderBy(k => k).ToArray() };
        if (!role.IsSystem)
        {
            role.Name = dto.Name.Trim();
            role.NormalizedName = normalizedName;
            role.AssignableByProjectOwner = dto.AssignableByProjectOwner;
        }
        var permissions = await context.Permissions.Where(p => dto.PermissionKeys.Contains(p.Key)).ToListAsync(cancellationToken);
        context.RolePermissions.RemoveRange(role.RolePermissions);
        role.RolePermissions = permissions.Select(p => new RolePermission { RoleId = id, PermissionId = p.Id }).ToList();
        audit.Record("Role.Updated", "Role", id, details: new { Old = old, New = new { role.Name, dto.PermissionKeys } });
        await context.SaveChangesAsync(cancellationToken);
        result.Success = true;
        result.Data = Map(role);
        return result;
    }

    public async Task<ServiceResult> DeactivateAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        if (!currentUser.IsAdmin) return Forbidden(result);
        var role = await context.Roles.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (role is null) return Fail(result, "Role not found.", ServiceErrorType.NotFound);
        if (role.IsSystem) return Fail(result, "System roles cannot be deactivated.", ServiceErrorType.Conflict);
        if (!role.IsActive) return Fail(result, "Role is already inactive.", ServiceErrorType.Conflict);
        if (await context.ProjectParticipants.AnyAsync(m => m.RoleId == id && m.IsActive, cancellationToken))
            return Fail(result, "Reassign active members before deactivating this role.", ServiceErrorType.Conflict);
        role.IsActive = false;
        role.AssignableByProjectOwner = false;
        audit.Record("Role.Deactivated", "Role", id, details: new { role.Name });
        await context.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    private Task<string?> ValidateAsync(SaveAccessRoleDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) return Task.FromResult<string?>("Role name is required.");
        if (dto.PermissionKeys.Count != dto.PermissionKeys.Distinct(StringComparer.Ordinal).Count()) return Task.FromResult<string?>("Permission keys must be unique.");
        var allowed = ProjectPermissionKeys.Catalog.Keys.ToHashSet(StringComparer.Ordinal);
        if (dto.PermissionKeys.Any(key => !allowed.Contains(key))) return Task.FromResult<string?>("One or more permission keys are not supported by this application.");
        if (dto.PermissionKeys.Any(ProjectPermissionKeys.IsOwnerOnly))
            return Task.FromResult<string?>("Project-owner-only permissions cannot be assigned to a member role.");
        return Task.FromResult<string?>(null);
    }

    private static AccessRoleResponseDto Map(AccessRole role) => new()
    {
        Id = role.Id, Name = role.Name, IsActive = role.IsActive, IsSystem = role.IsSystem,
        AssignableByProjectOwner = role.AssignableByProjectOwner,
        PermissionKeys = role.RolePermissions.Select(rp => rp.Permission?.Key ?? string.Empty).Where(k => k.Length > 0).OrderBy(k => k).ToList()
    };

    private static ServiceResult<T> Forbidden<T>(ServiceResult<T> result)
        => Fail(result, "Only SuperAdmin can manage roles and permissions.", ServiceErrorType.Forbidden);
    private static ServiceResult Forbidden(ServiceResult result)
    { result.ErrorType = ServiceErrorType.Forbidden; result.Errors.Add("Only SuperAdmin can manage roles and permissions."); return result; }
    private static ServiceResult Fail(ServiceResult result, string message, ServiceErrorType type)
    { result.ErrorType = type; result.Errors.Add(message); return result; }
    private static ServiceResult<T> Fail<T>(ServiceResult<T> result, string message, ServiceErrorType type)
    { result.ErrorType = type; result.Errors.Add(message); return result; }
}
