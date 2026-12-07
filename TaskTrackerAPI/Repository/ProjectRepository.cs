
using Microsoft.EntityFrameworkCore;
using TaskTrackerAPI.DTO.Pagination;
using TaskTrackerAPI.Services;

namespace TaskTrackerAPI.Repository
{
    public class ProjectRepository : IProjectRepository
    {
        private readonly TaskTrackerContext _context;

        public ProjectRepository(
            TaskTrackerContext context
)
        {
            _context = context;
        }

        public async Task<bool> HasTasksAsync(
            int projectId,
            CancellationToken cancellationToken = default)
        {
            return await _context.Tasks.AnyAsync(
                t => t.ProjectId == projectId,
                cancellationToken);
        }

        public async Task<bool> HasProjectsAsync(
            int userId,
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects.AnyAsync(
                p => p.Participants.Any(m => m.UserId == userId && m.IsOwner && m.IsActive),
                cancellationToken);
        }

        public async Task<bool> HasActiveMembershipAsync(int userId, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.AnyAsync(m => m.UserId == userId && m.IsActive, cancellationToken);

        public async Task<bool> IsActiveMemberAsync(int projectId, int userId, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.AnyAsync(m => m.ProjectId == projectId && m.UserId == userId && m.IsActive, cancellationToken);

        public async Task<bool> IsProjectOwnerAsync(int projectId, int userId, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.AnyAsync(m => m.ProjectId == projectId && m.UserId == userId && m.IsActive && m.IsOwner, cancellationToken);

        public async Task<bool> IsUserAvailableForProjectAsync(int userId, CancellationToken cancellationToken = default)
            => !await _context.ProjectParticipants.AnyAsync(m => m.UserId == userId && m.IsActive, cancellationToken);

        public async Task<int?> GetActiveProjectIdForUserAsync(int userId, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.Where(m => m.UserId == userId && m.IsActive)
                .Select(m => (int?)m.ProjectId).FirstOrDefaultAsync(cancellationToken);

        public async Task<List<ProjectParticipant>> GetParticipantsAsync(int projectId, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.Include(m => m.User).Include(m => m.Role)
                .Where(m => m.ProjectId == projectId && m.IsActive).OrderByDescending(m => m.IsOwner).ThenBy(m => m.User.Name)
                .ToListAsync(cancellationToken);

        public async Task<ProjectParticipant?> GetParticipantAsync(int projectId, int userId, bool activeOnly = true, CancellationToken cancellationToken = default)
            => await _context.ProjectParticipants.Include(m => m.User).Include(m => m.Role)
                .Where(m => m.ProjectId == projectId && m.UserId == userId && (!activeOnly || m.IsActive))
                .OrderByDescending(m => m.IsActive).FirstOrDefaultAsync(cancellationToken);

        public void AddParticipant(ProjectParticipant participant) => _context.ProjectParticipants.Add(participant);

        public void Create(Project project)
        {
            _context.Projects.Add(project);
        }

        public void Delete(Project project)
        {
            _context.Projects.Remove(project);
        }

        public async Task<bool> ExistsAsync(
            int id,
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects.AnyAsync(
                p => p.Id == id,
                cancellationToken);
        }

        public void Update(Project project)
        {
            _context.Projects.Update(project);
        }

        // Checks whether the user has a task assigned within the specified project.
        public async Task<bool> HasTaskAssignedToUserAsync(
            int projectId,
            int userId,
            CancellationToken cancellationToken = default)
        {
            return await _context.Tasks.AnyAsync(
                t => t.ProjectId == projectId &&
                     t.AssignedUserId == userId,
                cancellationToken);
        }


        public async Task<Project?> FindByIDAsync(
              int id,
              CancellationToken cancellationToken = default)
        {
            return await _context.Projects.Include(p => p.Participants).ThenInclude(m => m.User)
                .Include(p => p.Participants).ThenInclude(m => m.Role)
                .FirstOrDefaultAsync(
                    p => p.Id == id,
                    cancellationToken);
        }

        public async Task<List<Project>> GetAllAsync(
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects
                .AsNoTracking()
                .OrderBy(p => p.Id)
                .ToListAsync(cancellationToken);
        }

        public async Task<List<ProjectResponseDto>> GetAllProjectedAsync(
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects
                .OrderBy(p => p.Id)
                .Where(p => p.ArchivedAtUtc == null)
                .Select(p => new ProjectResponseDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    OwnerId = p.Participants.Where(m => m.IsOwner).Select(m => m.UserId).FirstOrDefault(),
                    IsArchived = p.ArchivedAtUtc != null
                })
                .ToListAsync(cancellationToken);
        }

        public async Task<PagedResultDto<ProjectResponseDto>> GetPagedAsync(
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects
                .AsNoTracking()
                .Where(p => p.ArchivedAtUtc == null)
                .OrderBy(p => p.Id)
                .Select(p => new ProjectResponseDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    OwnerId = p.Participants.Where(m => m.IsOwner).Select(m => m.UserId).FirstOrDefault(),
                    IsArchived = p.ArchivedAtUtc != null
                })
                .ToPagedResultAsync(pagination, cancellationToken);
        }

        public async Task<PagedResultDto<ProjectResponseDto>> GetAccessiblePagedAsync(
            int userId,
            PaginationQueryDto pagination,
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects
                .AsNoTracking()
                .Where(p => p.ArchivedAtUtc == null && p.Participants.Any(m => m.UserId == userId && m.IsActive && m.User.IsActive &&
                    m.Role != null && m.Role.IsActive &&
                    m.Role.RolePermissions.Any(rp => rp.Permission.Key == ProjectPermissionKeys.ProjectsRead)))
                .OrderBy(p => p.Id)
                .Select(p => new ProjectResponseDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    OwnerId = p.Participants.Where(m => m.IsOwner).Select(m => m.UserId).FirstOrDefault(),
                    IsArchived = p.ArchivedAtUtc != null
                })
                .ToPagedResultAsync(pagination, cancellationToken);
        }

        public async Task<List<Project>> GetAccessibleProjectsAsync(
            int userId,
            CancellationToken cancellationToken = default)
        {
            return await _context.Projects
                .AsNoTracking()
                .Where(p =>
                    p.ArchivedAtUtc == null && p.Participants.Any(m => m.UserId == userId && m.IsActive && m.User.IsActive &&
                        m.Role != null && m.Role.IsActive &&
                        m.Role.RolePermissions.Any(rp => rp.Permission.Key == ProjectPermissionKeys.ProjectsRead)))
                .OrderBy(p => p.Id)
                .ToListAsync(cancellationToken);
        }
    }
}
