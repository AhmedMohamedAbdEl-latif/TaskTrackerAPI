using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.DTO;

public sealed class SaveAccessRoleDto
{
    [Required, MaxLength(80)]
    public string Name { get; set; } = string.Empty;
    public List<string> PermissionKeys { get; set; } = new();
    public bool AssignableByProjectOwner { get; set; }
}

public sealed class AccessRoleResponseDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsSystem { get; set; }
    public bool AssignableByProjectOwner { get; set; }
    public List<string> PermissionKeys { get; set; } = new();
}

public sealed class PermissionResponseDto
{
    public string Key { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsOwnerOnly { get; set; }
}

public sealed class TransferProjectOwnerDto
{
    [Range(1, int.MaxValue)]
    public int NewOwnerId { get; set; }
}

public sealed class AssignProjectRoleDto
{
    [Range(1, int.MaxValue)]
    public int RoleId { get; set; }
}

public sealed class RestoreProjectDto
{
    [Range(1, int.MaxValue)]
    public int? NewOwnerId { get; set; }
}
