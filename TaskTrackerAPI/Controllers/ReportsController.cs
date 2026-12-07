using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize]
public sealed class ReportsController(IReportService reports) : ApiControllerBase
{
    [HttpGet("projects/{projectId:int}")]
    public async Task<IActionResult> GetProject([Range(1, int.MaxValue)] int projectId, CancellationToken cancellationToken)
    {
        var result = await reports.GetProjectReportAsync(projectId, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }
}
