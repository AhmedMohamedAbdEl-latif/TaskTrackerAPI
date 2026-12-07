namespace TaskTrackerAPI.Services
{
    public interface IProjectService
    {
        Task<PagedResultDto<ProjectResponseDto>> GetAllAsync(
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default);

        Task<ProjectResponseDto?> FindByIDAsync(int id, CancellationToken cancellationToken = default);

        Task<ServiceResult<ProjectResponseDto>> CreateAsync(
            ProjectDto projectDto, CancellationToken cancellationToken = default);

        Task<ServiceResult<ProjectResponseDto>> UpdateAsync(
            int id, ProjectDto projectDto, CancellationToken cancellationToken = default);

        Task<ServiceResult> DeleteAsync(int id, CancellationToken cancellationToken = default);
        Task<ServiceResult> RestoreAsync(int id, int? newOwnerId = null, CancellationToken cancellationToken = default);
        Task<ServiceResult<List<ProjectParticipantResponseDto>>> GetMembersAsync(int projectId, CancellationToken cancellationToken = default);
        Task<ServiceResult<List<UserResponseDto>>> GetAvailableMembersAsync(int projectId, CancellationToken cancellationToken = default);
        Task<List<UserResponseDto>> GetAvailableProjectOwnersAsync(CancellationToken cancellationToken = default);
        Task<ServiceResult<CurrentProjectAccessDto>> GetCurrentUserPermissionsAsync(int projectId, CancellationToken cancellationToken = default);
        Task<ServiceResult<ProjectParticipantResponseDto>> AddMemberAsync(int projectId, AddProjectMemberDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult> RemoveMemberAsync(int projectId, int userId, CancellationToken cancellationToken = default);
        Task<ServiceResult> AssignMemberRoleAsync(int projectId, int userId, int roleId, CancellationToken cancellationToken = default);
        Task<ServiceResult<List<AccessRoleResponseDto>>> GetAssignableRolesAsync(int projectId, CancellationToken cancellationToken = default);
        Task<ServiceResult> TransferOwnerAsync(int projectId, int newOwnerId, CancellationToken cancellationToken = default);

        Task<PagedResultDto<ProjectResponseDto>> GetAllProjectedAsync(
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default);
        Task<PagedResultDto<ProjectResponseDto>> GetArchivedAsync(PaginationQueryDto pagination, CancellationToken cancellationToken = default);
    }

}

