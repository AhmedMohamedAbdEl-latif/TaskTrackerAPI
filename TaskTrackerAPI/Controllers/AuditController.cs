using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Controllers;

[ApiController]
[Route("api/audit")]
[Authorize]
public sealed class AuditController(IAuditLogService audit) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetGlobal([FromQuery] PaginationQueryDto pagination, [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken cancellationToken)
    {
        var result = await audit.GetGlobalAsync(pagination, fromUtc, toUtc, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }

    [HttpGet("projects/{projectId:int}")]
    public async Task<IActionResult> GetProject([Range(1, int.MaxValue)] int projectId, [FromQuery] PaginationQueryDto pagination, [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken cancellationToken)
    {
        var result = await audit.GetProjectAsync(projectId, pagination, fromUtc, toUtc, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }
}
