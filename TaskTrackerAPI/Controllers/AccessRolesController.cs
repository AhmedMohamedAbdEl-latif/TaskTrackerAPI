using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Controllers;

[ApiController]
[Route("api/access-roles")]
[Authorize(Roles = "SuperAdmin")]
public sealed class AccessRolesController(IAccessRoleService roles) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var result = await roles.GetRolesAsync(cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }

    [HttpGet("permissions")]
    public async Task<IActionResult> GetPermissions(CancellationToken cancellationToken)
        => Ok(SuccessResult(await roles.GetPermissionsAsync(cancellationToken)));

    [HttpPost]
    public async Task<IActionResult> Create(SaveAccessRoleDto dto, CancellationToken cancellationToken)
    {
        var result = await roles.CreateAsync(dto, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update([Range(1, int.MaxValue)] int id, SaveAccessRoleDto dto, CancellationToken cancellationToken)
    {
        var result = await roles.UpdateAsync(id, dto, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(result);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Deactivate([Range(1, int.MaxValue)] int id, CancellationToken cancellationToken)
    {
        var result = await roles.DeactivateAsync(id, cancellationToken);
        if (!result.Success) return HandleError(result);
        return Ok(SuccessResult());
    }
}
