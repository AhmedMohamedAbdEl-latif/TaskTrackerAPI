namespace TaskTrackerAPI.Services;

public sealed class CommentService(
    ICommentRepository comments,
    IUserRepository users,
    ITaskRepository tasks,
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUser,
    IProjectPermissionService permissions,
    IAuditLogWriter audit) : ICommentService
{
    public async Task<ServiceResult<CommentResponseDto>> CreateAsync(CreateCommentDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<CommentResponseDto>();
        if (!currentUser.UserId.HasValue) return Fail(result, ServiceErrorType.Unauthorized, "User is not authenticated.");
        var task = await tasks.FindByIDAsync(dto.TaskId, cancellationToken);
        if (task is null) return Fail(result, ServiceErrorType.NotFound, "Task not found.");
        if (task.Project.ArchivedAtUtc.HasValue) return Fail(result, ServiceErrorType.Conflict, "Comments cannot be added to archived projects.");
        if (!currentUser.IsAdmin && !await permissions.HasAsync(currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.CommentsCreate, cancellationToken))
            return Fail(result, ServiceErrorType.Forbidden, "You do not have permission to comment on this task.");
        if (!await users.ExistsAsync(currentUser.UserId.Value, cancellationToken))
            return Fail(result, ServiceErrorType.NotFound, "User not found.");

        var comment = new Comment
        {
            UserId = currentUser.UserId.Value, TaskId = dto.TaskId,
            Content = dto.Content.Trim(), CreatedAt = DateTime.UtcNow
        };
        await using var transaction = await unitOfWork.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        comments.Create(comment);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        audit.Record("Comment.Created", "Comment", comment.Id, task.ProjectId,
            new { comment.TaskId, comment.UserId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        result.Success = true;
        result.Data = CommentMapper.ToResponseDto(comment);
        return result;
    }

    public async Task<ServiceResult<CommentResponseDto>> UpdateAsync(int id, UpdateCommentDto dto, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<CommentResponseDto>();
        var comment = await comments.GetByIdAsync(id, cancellationToken);
        if (comment is null) return Fail(result, ServiceErrorType.NotFound, "Comment not found.");
        if (comment.Task.Project.ArchivedAtUtc.HasValue) return Fail(result, ServiceErrorType.Conflict, "Comments in archived projects are read-only.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue || comment.UserId != currentUser.UserId.Value ||
            !await permissions.HasAsync(currentUser.UserId.Value, comment.Task.ProjectId, ProjectPermissionKeys.CommentsUpdateOwn, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You can only edit your own comments when your project role allows it.");

        comment.Content = dto.Content.Trim();
        audit.Record("Comment.Updated", "Comment", id, comment.Task.ProjectId,
            new { comment.TaskId, comment.UserId, ContentChanged = true });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        result.Data = CommentMapper.ToResponseDto(comment);
        return result;
    }

    public async Task<ServiceResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult();
        var comment = await comments.GetByIdAsync(id, cancellationToken);
        if (comment is null) return Fail(result, ServiceErrorType.NotFound, "Comment not found.");
        if (comment.Task.Project.ArchivedAtUtc.HasValue) return Fail(result, ServiceErrorType.Conflict, "Comments in archived projects are read-only.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue || comment.UserId != currentUser.UserId.Value ||
            !await permissions.HasAsync(currentUser.UserId.Value, comment.Task.ProjectId, ProjectPermissionKeys.CommentsDeleteOwn, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You can only delete your own comments when your project role allows it.");

        comments.Delete(comment);
        audit.Record("Comment.Deleted", "Comment", id, comment.Task.ProjectId,
            new { comment.TaskId, comment.UserId });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        result.Success = true;
        return result;
    }

    public async Task<ServiceResult<CommentResponseDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<CommentResponseDto>();
        var comment = await comments.GetByIdAsync(id, cancellationToken);
        if (comment is null) return Fail(result, ServiceErrorType.NotFound, "Comment not found.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
            !await permissions.HasAsync(currentUser.UserId.Value, comment.Task.ProjectId, ProjectPermissionKeys.CommentsRead, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You do not have permission to view this comment.");
        result.Success = true;
        result.Data = CommentMapper.ToResponseDto(comment);
        return result;
    }

    public async Task<ServiceResult<PagedResultDto<CommentResponseDto>>> GetByTaskIdAsync(int taskId, PaginationQueryDto pagination, CancellationToken cancellationToken = default)
    {
        var result = new ServiceResult<PagedResultDto<CommentResponseDto>>();
        var task = await tasks.FindByIDAsync(taskId, cancellationToken);
        if (task is null) return Fail(result, ServiceErrorType.NotFound, "Task not found.");
        if (!currentUser.IsAdmin && (!currentUser.UserId.HasValue ||
            !await permissions.HasAsync(currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.CommentsRead, cancellationToken)))
            return Fail(result, currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                "You do not have permission to view this task's comments.");
        result.Data = await comments.GetPagedAsync(pagination, taskId, cancellationToken);
        result.Success = true;
        return result;
    }

    public Task<PagedResultDto<CommentResponseDto>> ListAllAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => comments.GetPagedAsync(pagination, cancellationToken: cancellationToken);

    public Task<PagedResultDto<CommentResponseDto>> GetAllProjectedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        => comments.GetPagedAsync(pagination, cancellationToken: cancellationToken);

    private static ServiceResult Fail(ServiceResult result, ServiceErrorType error, string message)
    { result.ErrorType = error; result.Errors.Add(message); return result; }
    private static ServiceResult<T> Fail<T>(ServiceResult<T> result, ServiceErrorType error, string message)
    { result.ErrorType = error; result.Errors.Add(message); return result; }
}
