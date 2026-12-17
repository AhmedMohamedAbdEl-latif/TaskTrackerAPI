using System.ComponentModel.DataAnnotations;
// GET: api/projects:  Entity-based retrieval followed by mapping in the Service layer.
// GET: api/projects/projected: DTO projection directly in the database query.


using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace TaskTrackerAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class ProjectsController : ApiControllerBase
    {
        // Dependency Injection
        private readonly IProjectService _projectService;

        // Constructor
        public ProjectsController(IProjectService projectService)
        {
            _projectService = projectService;
        }
        // GET: api/projects
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> GetAllProjects(
            [FromQuery] PaginationQueryDto pagination,
            CancellationToken cancellationToken)
        {
            var projects = await _projectService.GetAllAsync(pagination, cancellationToken);

            return Ok(SuccessResult(projects));
        }

        [Authorize]
        [HttpGet("archived")]
        public async Task<IActionResult> GetArchived([FromQuery] PaginationQueryDto pagination, CancellationToken cancellationToken)
            => Ok(SuccessResult(await _projectService.GetArchivedAsync(pagination, cancellationToken)));

        [Authorize(Roles = "SuperAdmin")]
        [HttpGet("available-owners")]
        public async Task<IActionResult> GetAvailableOwners(CancellationToken cancellationToken)
            => Ok(SuccessResult(await _projectService.GetAvailableProjectOwnersAsync(cancellationToken)));

        [Authorize]
        [HttpPost("{Id}/archive")]
        public async Task<IActionResult> Archive([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {
            var result = await _projectService.DeleteAsync(Id, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(SuccessResult());
        }

        // GET: api/projects/projected
        [Authorize(Roles = "SuperAdmin")]
        [HttpGet("projected")]
        public async Task<IActionResult> GetAllProjected(
            [FromQuery] PaginationQueryDto pagination,
            CancellationToken cancellationToken)
        {
            var projects = await _projectService.GetAllProjectedAsync(pagination, cancellationToken);
            return Ok(SuccessResult(projects));
        }

        // GET: api/projects/{id}
        [Authorize(Roles = "SuperAdmin")]
        [HttpPost]
        public async Task<IActionResult> Create(ProjectDto projectDto, CancellationToken cancellationToken)
        {
            var result = await _projectService.CreateAsync(projectDto, cancellationToken);

            if (!result.Success)
                return HandleError(result);

            return CreatedAtAction(
                nameof(FindByID),
                new { Id = result.Data!.Id },
                result);

        }

        // GET: api/projects/{id}
        [Authorize]
        [HttpGet("{Id}")]
        public async Task<IActionResult> FindByID([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {

            var project = await _projectService.FindByIDAsync(Id, cancellationToken);
            if (project == null)
                return NotFoundError("Project not found.");

            return Ok(SuccessResult(project));
        }

        // PUT: api/projects/{id}
        [Authorize]
        [HttpPut("{Id}")]
        public async Task<IActionResult> Update([Range(1, int.MaxValue)] int Id, ProjectDto projectDto, CancellationToken cancellationToken)
        {
            var result = await _projectService.UpdateAsync(Id, projectDto, cancellationToken);

            if (!result.Success)
                return HandleError(result);

            return Ok(SuccessResult(result.Data!));

        }

        // DELETE: api/projects/{id}
        [Authorize]
        [HttpDelete("{Id}")]
        public async Task<IActionResult> Delete([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {

            var result = await _projectService.DeleteAsync(Id, cancellationToken);

            if (!result.Success)
                return HandleError(result);

            return Ok(SuccessResult());
        }

        [Authorize]
        [HttpPost("{Id}/restore")]
        public async Task<IActionResult> Restore([Range(1, int.MaxValue)] int Id, RestoreProjectDto request, CancellationToken cancellationToken)
        {
            var result = await _projectService.RestoreAsync(Id, request.NewOwnerId, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(SuccessResult());
        }

        [Authorize]
        [HttpGet("{Id}/members")]
        public async Task<IActionResult> GetMembers([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {
            var result = await _projectService.GetMembersAsync(Id, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(result);
        }

        [Authorize]
        [HttpGet("{Id}/available-members")]
        public async Task<IActionResult> GetAvailableMembers([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {
            var result = await _projectService.GetAvailableMembersAsync(Id, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(result);
        }

        [Authorize]
        [HttpGet("{Id}/my-permissions")]
        public async Task<IActionResult> GetMyPermissions([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {
            var result = await _projectService.GetCurrentUserPermissionsAsync(Id, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(result);
        }

        [Authorize]
        [HttpGet("{Id}/available-roles")]
        public async Task<IActionResult> GetAssignableRoles([Range(1, int.MaxValue)] int Id, CancellationToken cancellationToken)
        {
            var result = await _projectService.GetAssignableRolesAsync(Id, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(result);
        }

        [Authorize]
        [HttpPost("{Id}/members")]
        public async Task<IActionResult> AddMember([Range(1, int.MaxValue)] int Id, AddProjectMemberDto request, CancellationToken cancellationToken)
        {
            var result = await _projectService.AddMemberAsync(Id, request, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(result);
        }

        [Authorize]
        [HttpDelete("{Id}/members/{userId}")]
        public async Task<IActionResult> RemoveMember([Range(1, int.MaxValue)] int Id, [Range(1, int.MaxValue)] int userId, CancellationToken cancellationToken)
        {
            var result = await _projectService.RemoveMemberAsync(Id, userId, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(SuccessResult());
        }

        [Authorize]
        [HttpPut("{Id}/members/{userId}/role")]
        public async Task<IActionResult> AssignMemberRole([Range(1, int.MaxValue)] int Id, [Range(1, int.MaxValue)] int userId, AssignProjectRoleDto request, CancellationToken cancellationToken)
        {
            var result = await _projectService.AssignMemberRoleAsync(Id, userId, request.RoleId, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(SuccessResult());
        }

        [Authorize]
        [HttpPatch("{Id}/owner/{newOwnerId}")]
        public async Task<IActionResult> TransferOwner([Range(1, int.MaxValue)] int Id, [Range(1, int.MaxValue)] int newOwnerId, CancellationToken cancellationToken)
        {
            var result = await _projectService.TransferOwnerAsync(Id, newOwnerId, cancellationToken);
            if (!result.Success) return HandleError(result);
            return Ok(SuccessResult());
        }

    }
}
