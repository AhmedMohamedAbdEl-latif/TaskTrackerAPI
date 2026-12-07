using System.Data;
using Microsoft.EntityFrameworkCore;

namespace TaskTrackerAPI.Services;

public sealed class UserService(
    IUserRepository userRepository,
    ICurrentUserService currentUser,
    IProjectRepository projectRepository,
    IUnitOfWork unitOfWork,
    TaskTrackerContext context,
    IAuditLogWriter audit) : IUserService
{
    public async Task<ServiceResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        if (!currentUser.IsAdmin) return Fail(result, ServiceErrorType.Forbidden, "Only SuperAdmin can deactivate users.");
        await using var tx = await unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await unitOfWork.AcquireApplicationLockAsync("AdminMembership", cancellationToken);
        var user = await userRepository.FindByIDAsync(id, cancellationToken);
        if (user is null) return Fail(result, ServiceErrorType.NotFound, "User not found.");
        if (!user.IsActive) return Fail(result, ServiceErrorType.Conflict, "User is already deactivated.");

        if (user.IsSuperAdmin && await userRepository.CountSuperAdminAsync(cancellationToken) <= 1)
            return Fail(result, ServiceErrorType.Conflict, "Cannot deactivate the last SuperAdmin account.");
        if (await projectRepository.HasProjectsAsync(id, cancellationToken))
            return Fail(result, ServiceErrorType.Conflict, "Transfer ownership or archive the user's active projects before deactivation.");
        if (await context.Tasks.AnyAsync(t => t.AssignedUserId == id &&
                (t.Status == ProjectTaskStatus.ToDo || t.Status == ProjectTaskStatus.InProgress), cancellationToken))
            return Fail(result, ServiceErrorType.Conflict, "Reassign or cancel this user's open tasks before deactivation.");

        var now = DateTime.UtcNow;
        var memberships = await context.ProjectParticipants.Where(m => m.UserId == id && m.IsActive).ToListAsync(cancellationToken);
        foreach (var membership in memberships)
        {
            membership.IsActive = false;
            membership.LeftAtUtc = now;
        }
        user.IsActive = false;
        user.DeactivatedAtUtc = now;
        user.DeactivatedByUserId = currentUser.UserId;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("User.Deactivated", "User", id, details: new { user.Email });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult> ReactivateAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        if (!currentUser.IsAdmin) return Fail(result, ServiceErrorType.Forbidden, "Only SuperAdmin can reactivate users.");
        await using var tx = await unitOfWork.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await unitOfWork.AcquireApplicationLockAsync("AdminMembership", cancellationToken);
        var user = await userRepository.FindByIDAsync(id, cancellationToken);
        if (user is null) return Fail(result, ServiceErrorType.NotFound, "User not found.");
        if (user.IsActive) return Fail(result, ServiceErrorType.Conflict, "User is already active.");
        user.IsActive = true;
        user.DeactivatedAtUtc = null;
        user.DeactivatedByUserId = null;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("User.Reactivated", "User", id, details: new { user.Email });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<UserResponseDto?> FindByIDAsync(int id, CancellationToken cancellationToken = default)
    {
        var user = await userRepository.FindByIDAsync(id, cancellationToken);
        return user is null ? null : UserMapper.ToResponseDto(user);
    }

    public Task<PagedResultDto<UserResponseDto>> ListAllAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => userRepository.GetPagedAsync(pagination, cancellationToken);

    public async Task<ServiceResult<UserResponseDto>> UpdateAsync(int id, UserDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<UserResponseDto>();
        var user = await userRepository.FindByIDAsync(id, cancellationToken);
        if (user is null) return Fail(result, ServiceErrorType.NotFound, "User not found.");
        if (!user.IsActive) return Fail(result, ServiceErrorType.Conflict, "Deactivated accounts cannot be updated.");
        if (string.IsNullOrWhiteSpace(dto.Email) || dto.Email.Any(char.IsWhiteSpace))
            return Fail(result, ServiceErrorType.Validation, "Email format is invalid.");

        var normalizedEmail = dto.Email.Trim().ToLowerInvariant();
        var otherUser = await userRepository.FindByEmailAsync(normalizedEmail, cancellationToken);
        if (otherUser is not null && otherUser.Id != id)
            return Fail(result, ServiceErrorType.Conflict, "Email is already registered.");

        var oldName = user.Name;
        var oldEmail = user.Email;
        user.Name = dto.Name.Trim();
        user.Email = normalizedEmail;
        audit.Record("User.ProfileUpdated", "User", id, details: new { OldName = oldName, NewName = user.Name, OldEmail = oldEmail, NewEmail = normalizedEmail });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        result.Data = UserMapper.ToResponseDto(user);
        return result;
    }

    public Task<PagedResultDto<UserResponseDto>> GetAllProjectedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => userRepository.GetPagedAsync(pagination, cancellationToken);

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
