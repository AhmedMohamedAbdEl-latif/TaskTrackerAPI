

using TaskTrackerAPI.DTO.Pagination;

namespace TaskTrackerAPI.Services
{
    public class TaskService : ITaskService
    {
        // Dependency Injection
        private readonly ITaskRepository _taskRepository;
        private readonly IProjectRepository _projectRepository;
        private readonly IUserRepository _userRepository;
        private readonly ICurrentUserService _currentUser;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ICommentRepository _commentRepository;
        private readonly IProjectPermissionService _permissions;
        private readonly IAuditLogWriter _audit;

        // Constructor
        public TaskService(
            ITaskRepository taskRepository,
            IProjectRepository projectRepository,
            IUserRepository userRepository,
            IUnitOfWork unitOfWork,
            ICurrentUserService currentUser,
            ICommentRepository commentRepository,
            IProjectPermissionService permissions,
            IAuditLogWriter audit
            )
        {
            _unitOfWork = unitOfWork;
            _taskRepository = taskRepository;
            _projectRepository = projectRepository;
            _userRepository = userRepository;
            _currentUser = currentUser;
            _commentRepository = commentRepository;
            _permissions = permissions;
            _audit = audit;
        }
        // Create a new task
        public async Task<ServiceResult<TaskResponseDto>> CreateAsync(TaskDto taskDto, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<TaskResponseDto>();

            if (!_currentUser.IsAuthenticated ||
                       !_currentUser.UserId.HasValue)
            {
                validationResult.ErrorType = ServiceErrorType.Unauthorized;
                validationResult.Errors.Add("User is not authenticated.");
                return validationResult;
            }

            if (taskDto.DueDate is not DateOnly dueDate)
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Due date is required.");
                return validationResult;
            }

            if (taskDto.Status is not ProjectTaskStatus taskStatus ||
                !Enum.IsDefined(typeof(ProjectTaskStatus), taskStatus))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid task status.");
                return validationResult;
            }
            if (taskStatus != ProjectTaskStatus.ToDo)
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("New tasks must start in ToDo status.");
                return validationResult;
            }

            var project = await _projectRepository.FindByIDAsync(taskDto.ProjectId, cancellationToken);

            if (project == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Project not found");

                return validationResult;
            }

            var currentUserId = _currentUser.UserId.Value;

            if (project.ArchivedAtUtc.HasValue || (!_currentUser.IsAdmin &&
                !await _permissions.HasAsync(currentUserId, project.Id, ProjectPermissionKeys.TasksCreate, cancellationToken)))
            {
                validationResult.ErrorType = ServiceErrorType.Forbidden;
                validationResult.Errors.Add("You are not allowed to create tasks in this project.");

                return validationResult;
            }

            var assignedUserExists = await _projectRepository.IsActiveMemberAsync(project.Id, taskDto.AssignedUserId, cancellationToken);

            if (!assignedUserExists)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Assigned user not found.");

                return validationResult;
            }

            if (taskDto.AssignedUserId != currentUserId && !_currentUser.IsAdmin &&
                !await _permissions.HasAsync(currentUserId, project.Id, ProjectPermissionKeys.TasksAssign, cancellationToken))
            {
                validationResult.ErrorType = ServiceErrorType.Forbidden;
                validationResult.Errors.Add("You do not have permission to assign tasks to other members.");
                return validationResult;
            }

            if (dueDate < DateOnly.FromDateTime(DateTime.UtcNow))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Due date cannot be in the past.");

                return validationResult;
            }

            var task = new ProjectTask
            {
                Title = taskDto.Title.Trim(),
                Description = taskDto.Description,
                DueDate = dueDate,
                Status = taskStatus,
                ProjectId = taskDto.ProjectId,
                Project = project,
                AssignedUserId = taskDto.AssignedUserId,
                AssignedUser = project.Participants.First(p => p.UserId == taskDto.AssignedUserId).User
            };

            await using var transaction = await _unitOfWork.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
            _taskRepository.Create(task);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            _audit.Record("Task.Created", "Task", task.Id, task.ProjectId,
                new { task.Title, task.DueDate, task.Status, task.AssignedUserId });
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            validationResult.Success = true;
            validationResult.Data = TaskMapper.ToResponseDto(task);

            return validationResult;
        }

        // Delete a task
        public async Task<ServiceResult> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult();

            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);

            if (task == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Task not found.");
                return validationResult;
            }

            if (task.Project.ArchivedAtUtc.HasValue)
                return SetError(validationResult, ServiceErrorType.Conflict, "Tasks in archived projects are read-only.");

            // Authorization is based on the assigned project permission.
            if (!_currentUser.IsAdmin)
            {
                var userId = _currentUser.UserId;

                if (!userId.HasValue)
                {
                    validationResult.ErrorType = ServiceErrorType.Unauthorized;
                    validationResult.Errors.Add("User is not authenticated.");
                    return validationResult;
                }

                var canDelete = await _permissions.HasAsync(userId.Value, task.ProjectId, ProjectPermissionKeys.TasksDelete, cancellationToken);

                if (!canDelete)
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add(
                        "You are not allowed to delete this task.");
                    return validationResult;
                }
            }

            // Referential integrity: prevent deleting tasks with comments.
            var hasComments =
                await _commentRepository.HasCommentsByTaskIdAsync(id, cancellationToken);

            if (hasComments)
            {
                validationResult.ErrorType = ServiceErrorType.Conflict;
                validationResult.Errors.Add(
                    "Task cannot be deleted because it has comments.");
                return validationResult;
            }

            _taskRepository.Delete(task);
            _audit.Record("Task.Deleted", "Task", task.Id, task.ProjectId,
                new { task.Title, task.Status, task.AssignedUserId });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            validationResult.Success = true;
            return validationResult;
        }

        // Find a task by ID
        public async Task<ServiceResult<TaskResponseDto>> FindByIDAsync(int id, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<TaskResponseDto>();

            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);

            if (task == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Task not found.");
                return validationResult;
            }

            if (!_currentUser.IsAdmin)
            {
                if (!_currentUser.UserId.HasValue)
                {
                    validationResult.ErrorType = ServiceErrorType.Unauthorized;
                    validationResult.Errors.Add("User is not authenticated.");
                    return validationResult;
                }

                var canAccess = await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId,
                    ProjectPermissionKeys.TasksRead, cancellationToken);

                if (!canAccess)
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add("You are not allowed to view this task.");
                    return validationResult;
                }
            }

            validationResult.Success = true;
            validationResult.Data = TaskMapper.ToResponseDto(task);

            return validationResult;
        }

        // Get tasks by project ID
        public async Task<ServiceResult<PagedResultDto<TaskResponseDto>>> GetByProjectID(
            int projectId,
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<PagedResultDto<TaskResponseDto>>();

            if (!pagination.IsValid())
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid pagination parameters.");
                return validationResult;
            }

            var project = await _projectRepository.FindByIDAsync(projectId, cancellationToken);

            if (project == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Project not found.");
                return validationResult;
            }

            int? accessibleUserId = null;
            if (!_currentUser.IsAdmin)
            {
                if (!_currentUser.UserId.HasValue)
                {
                    validationResult.ErrorType = ServiceErrorType.Unauthorized;
                    validationResult.Errors.Add("User is not authenticated.");
                    return validationResult;
                }

                accessibleUserId = _currentUser.UserId.Value;
                if (!await _permissions.HasAsync(accessibleUserId.Value, projectId, ProjectPermissionKeys.TasksRead, cancellationToken))
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add("You do not have permission to view this project's tasks.");
                    return validationResult;
                }
            }

            validationResult.Data = await _taskRepository.GetPagedByProjectAsync(
                projectId,
                pagination,
                accessibleUserId,
                cancellationToken);
            validationResult.Success = true;
            return validationResult;
        }

        // Get tasks by status
        public async Task<ServiceResult<PagedResultDto<TaskResponseDto>>> GetByStatus(
              ProjectTaskStatus status,
              PaginationQueryDto pagination,
              CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<PagedResultDto<TaskResponseDto>>();

            if (!pagination.IsValid())
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid pagination parameters.");
                return validationResult;
            }

            if (!Enum.IsDefined(typeof(ProjectTaskStatus), status))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid task status.");
                return validationResult;
            }

            int? accessibleUserId = null;
            if (!_currentUser.IsAdmin)
            {
                if (!_currentUser.UserId.HasValue)
                {
                    validationResult.ErrorType = ServiceErrorType.Unauthorized;
                    validationResult.Errors.Add("User is not authenticated.");
                    return validationResult;
                }

                accessibleUserId = _currentUser.UserId.Value;
                var membership = await _projectRepository.GetActiveProjectIdForUserAsync(accessibleUserId.Value, cancellationToken);
                if (!membership.HasValue)
                {
                    validationResult.Data = new PagedResultDto<TaskResponseDto>
                    {
                        PageNumber = pagination.PageNumber,
                        PageSize = pagination.PageSize
                    };
                    validationResult.Success = true;
                    return validationResult;
                }
                if (!await _permissions.HasAsync(accessibleUserId.Value, membership.Value, ProjectPermissionKeys.TasksRead, cancellationToken))
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add("You do not have permission to view tasks.");
                    return validationResult;
                }
            }

            validationResult.Data = await _taskRepository.GetPagedByStatusAsync(
                status,
                pagination,
                accessibleUserId,
                cancellationToken);
            validationResult.Success = true;
            return validationResult;
        }

        // Get tasks by user ID
        public async Task<ServiceResult<PagedResultDto<TaskResponseDto>>> GetTasksByUserAsync(
            int requestedUserId,
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<PagedResultDto<TaskResponseDto>>();

            if (!pagination.IsValid())
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid pagination parameters.");
                return validationResult;
            }

            if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue)
            {
                validationResult.ErrorType = ServiceErrorType.Unauthorized;
                validationResult.Errors.Add("User is not authenticated.");
                return validationResult;
            }

            if (!_currentUser.IsAdmin &&
                requestedUserId != _currentUser.UserId.Value)
            {
                validationResult.ErrorType = ServiceErrorType.Forbidden;
                validationResult.Errors.Add("You are not allowed to view these tasks.");
                return validationResult;
            }
            if (!_currentUser.IsAdmin)
            {
                var membership = await _projectRepository.GetActiveProjectIdForUserAsync(requestedUserId, cancellationToken);
                if (!membership.HasValue)
                {
                    validationResult.Data = new PagedResultDto<TaskResponseDto>
                    {
                        PageNumber = pagination.PageNumber,
                        PageSize = pagination.PageSize
                    };
                    validationResult.Success = true;
                    return validationResult;
                }
                if (!await _permissions.HasAsync(requestedUserId, membership.Value, ProjectPermissionKeys.TasksRead, cancellationToken))
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add("You do not have permission to view these tasks.");
                    return validationResult;
                }
            }

            validationResult.Data = await _taskRepository.GetPagedByUserAsync(
                requestedUserId,
                pagination,
                cancellationToken);

            validationResult.Success = true;

            return validationResult;
        }

        // Get task statistics
        public async Task<TaskStatsDto> GetStatsAsync(CancellationToken cancellationToken = default)
        {
            return await _taskRepository.GetStatsAsync(cancellationToken);
        }

        // List all tasks
        public async Task<ServiceResult<PagedResultDto<TaskResponseDto>>> ListAllAsync(
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<PagedResultDto<TaskResponseDto>>();
            if (!pagination.IsValid())
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid pagination parameters.");
                return validationResult;
            }

            if (_currentUser.IsAdmin)
            {
                validationResult.Data = await _taskRepository.GetPagedAsync(
                    pagination,
                    cancellationToken: cancellationToken);
            }
            else
            {
                var userId = _currentUser.UserId;

                if (!_currentUser.IsAuthenticated || !userId.HasValue)
                {
                    validationResult.ErrorType = ServiceErrorType.Unauthorized;
                    validationResult.Errors.Add("User is not authenticated.");
                    return validationResult;
                }

                var membership = await _projectRepository.GetActiveProjectIdForUserAsync(userId.Value, cancellationToken);
                if (!membership.HasValue)
                {
                    validationResult.Data = new PagedResultDto<TaskResponseDto>
                    {
                        PageNumber = pagination.PageNumber,
                        PageSize = pagination.PageSize
                    };
                    validationResult.Success = true;
                    return validationResult;
                }
                if (!await _permissions.HasAsync(userId.Value, membership.Value, ProjectPermissionKeys.TasksRead, cancellationToken))
                {
                    validationResult.ErrorType = ServiceErrorType.Forbidden;
                    validationResult.Errors.Add("You do not have permission to view tasks.");
                    return validationResult;
                }
                validationResult.Data = await _taskRepository.GetPagedAsync(
                    pagination,
                    userId.Value,
                    cancellationToken);
            }

            validationResult.Success = true;

            return validationResult;
        }

        // Update a task

        public async Task<ServiceResult> UpdateAsync(int id, TaskDto taskDto, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult();

            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);

            if (task == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Task not found.");
                return validationResult;
            }

            if (!_currentUser.UserId.HasValue || (!_currentUser.IsAdmin &&
                !await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.TasksEdit, cancellationToken)))
            {
                validationResult.ErrorType = ServiceErrorType.Forbidden;
                validationResult.Errors.Add(
                    "You do not have permission to edit task details."
                    );
                return validationResult;
            }

            if (task.ProjectId != taskDto.ProjectId)
                return SetError(validationResult, ServiceErrorType.Validation, "Tasks cannot be moved between projects through this endpoint.");
            if (task.Project.ArchivedAtUtc.HasValue)
                return SetError(validationResult, ServiceErrorType.Conflict, "Tasks in archived projects are read-only.");

            if (taskDto.DueDate is not DateOnly dueDate)
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Due date is required.");
                return validationResult;
            }

            if (taskDto.Status is not ProjectTaskStatus taskStatus ||
                !Enum.IsDefined(typeof(ProjectTaskStatus), taskStatus))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid task status.");
                return validationResult;
            }

            var destinationProject =
                await _projectRepository.FindByIDAsync(taskDto.ProjectId, cancellationToken);

            if (destinationProject == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Project not found.");
                return validationResult;
            }

            var userExists = await _projectRepository.IsActiveMemberAsync(taskDto.ProjectId, taskDto.AssignedUserId, cancellationToken);

            if (!userExists)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Assigned user not found.");
                return validationResult;
            }

            if (task.AssignedUserId != taskDto.AssignedUserId && !_currentUser.IsAdmin &&
                !await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.TasksAssign, cancellationToken))
                return SetError(validationResult, ServiceErrorType.Forbidden, "You do not have permission to reassign this task.");

            if (dueDate != task.DueDate &&
                dueDate < DateOnly.FromDateTime(DateTime.UtcNow))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Due date cannot be in the past.");

                return validationResult;
            }

            if (taskStatus != task.Status)
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Use the task status endpoint to change status.");
                return validationResult;
            }

            var oldValues = new { task.Title, task.Description, task.DueDate, task.AssignedUserId };
            task.Title = taskDto.Title.Trim();
            task.Description = taskDto.Description;
            task.DueDate = dueDate;
            task.Status = taskStatus;
            task.ProjectId = taskDto.ProjectId;
            task.AssignedUserId = taskDto.AssignedUserId;

            _audit.Record("Task.Updated", "Task", id, task.ProjectId,
                new { Old = oldValues, New = new { task.Title, task.Description, task.DueDate, task.AssignedUserId } });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            validationResult.Success = true;
            return validationResult;
        }

        // List all tasks with projected data
        public async Task<PagedResultDto<TaskResponseDto>> ListAllProjectedAsync(
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            return await _taskRepository.GetPagedAsync(
                pagination,
                cancellationToken: cancellationToken);
        }

        // Update the status of a task
        public async Task<ServiceResult> UpdateStatusAsync(int id, UpdateTaskStatusDto statusDto, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult();
            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);

            if (task == null)
            {
                validationResult.ErrorType = ServiceErrorType.NotFound;
                validationResult.Errors.Add("Task not found.");
                return validationResult;
            }

            if (!_currentUser.UserId.HasValue || (!_currentUser.IsAdmin &&
                !await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.TasksChangeStatus, cancellationToken)))
            {
                validationResult.ErrorType = _currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized;
                validationResult.Errors.Add("You do not have permission to update task status.");
                return validationResult;
            }

            if (task.Project.ArchivedAtUtc.HasValue)
                return SetError(validationResult, ServiceErrorType.Conflict, "Tasks in archived projects are read-only.");


            if (statusDto.Status is not ProjectTaskStatus newStatus)
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Status is required.");
                return validationResult;
            }

            if (!Enum.IsDefined(typeof(ProjectTaskStatus), statusDto.Status.Value))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid task status.");
                return validationResult;
            }

            if (!IsValidStatusTransition(
                task.Status,
                newStatus
                ))
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add($"can not change task status from {task.Status} to {newStatus}.");
                return validationResult;
            }

            if (task.Status == newStatus)
            {
                validationResult.Success = true;

                return validationResult;
            }

            var oldStatus = task.Status;
            task.Status = newStatus;
            _audit.Record("Task.StatusChanged", "Task", id, task.ProjectId,
                new { OldStatus = (int)oldStatus, NewStatus = (int)newStatus });
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            validationResult.Success = true;

            return validationResult;
        }

        public async Task<ServiceResult> CancelAsync(int id, CancellationToken cancellationToken = default)
        {
            var result = new ServiceResult();
            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);
            if (task is null) return SetError(result, ServiceErrorType.NotFound, "Task not found.");
            if (!_currentUser.UserId.HasValue || (!_currentUser.IsAdmin &&
                !await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.TasksCancel, cancellationToken)))
                return SetError(result, _currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                    "You do not have permission to cancel this task.");
            if (task.Project.ArchivedAtUtc.HasValue)
                return SetError(result, ServiceErrorType.Conflict, "Tasks in archived projects are read-only.");
            if (task.Status is not (ProjectTaskStatus.ToDo or ProjectTaskStatus.InProgress))
                return SetError(result, ServiceErrorType.Conflict, "Only open tasks can be cancelled.");

            var previous = task.Status;
            task.Status = ProjectTaskStatus.Cancelled;
            _audit.Record("Task.Cancelled", "Task", id, task.ProjectId,
                new { OldStatus = (int)previous, NewStatus = (int)task.Status });
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            result.Success = true;
            return result;
        }

        public async Task<ServiceResult> ReopenCancelledAsync(int id, CancellationToken cancellationToken = default)
        {
            var result = new ServiceResult();
            var task = await _taskRepository.FindByIDAsync(id, cancellationToken);
            if (task is null) return SetError(result, ServiceErrorType.NotFound, "Task not found.");
            if (!_currentUser.UserId.HasValue || (!_currentUser.IsAdmin &&
                !await _permissions.HasAsync(_currentUser.UserId.Value, task.ProjectId, ProjectPermissionKeys.TasksReopenCancelled, cancellationToken)))
                return SetError(result, _currentUser.UserId.HasValue ? ServiceErrorType.Forbidden : ServiceErrorType.Unauthorized,
                    "You do not have permission to reopen this task.");
            if (task.Project.ArchivedAtUtc.HasValue)
                return SetError(result, ServiceErrorType.Conflict, "Tasks in archived projects are read-only.");
            if (task.Status != ProjectTaskStatus.Cancelled)
                return SetError(result, ServiceErrorType.Conflict, "Only cancelled tasks can be reopened.");

            task.Status = ProjectTaskStatus.ToDo;
            _audit.Record("Task.Reopened", "Task", id, task.ProjectId,
                new { OldStatus = (int)ProjectTaskStatus.Cancelled, NewStatus = (int)ProjectTaskStatus.ToDo });
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            result.Success = true;
            return result;
        }

        public static bool IsValidStatusTransition(
            ProjectTaskStatus currentStatus,
            ProjectTaskStatus newStatus)
        {
            return (currentStatus, newStatus) switch
            {
                _ when currentStatus == newStatus => true,

                (ProjectTaskStatus.ToDo,
                ProjectTaskStatus.InProgress) => true,

                (ProjectTaskStatus.InProgress,
                ProjectTaskStatus.Done) => true,

                _ => false
            };

        }

        private static ServiceResult SetError(ServiceResult result, ServiceErrorType errorType, string message)
        {
            result.ErrorType = errorType;
            result.Errors.Add(message);
            return result;
        }

        public async Task<ServiceResult<PagedResultDto<TaskResponseDto>>> GetPagedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default)
        {
            var validationResult = new ServiceResult<PagedResultDto<TaskResponseDto>>();

            if (!_currentUser.IsAdmin)
            {
                validationResult.ErrorType = ServiceErrorType.Forbidden;
                validationResult.Errors.Add("Only admin can access this endpoint.");

                return validationResult;
            }

            if (!pagination.IsValid())
            {
                validationResult.ErrorType = ServiceErrorType.Validation;
                validationResult.Errors.Add("Invalid pagination parameters.");

                return validationResult;
            }

            var pagedTasks = await _taskRepository.GetPagedAsync(
                pagination,
                cancellationToken: cancellationToken);

            validationResult.Success = true;
            validationResult.Data = pagedTasks;

            return validationResult;
        }

    }
}
