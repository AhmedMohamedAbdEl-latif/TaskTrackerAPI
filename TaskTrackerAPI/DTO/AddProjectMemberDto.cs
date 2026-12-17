using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.DTO;

public sealed class AddProjectMemberDto
{
    [Range(1, int.MaxValue)]
    public int UserId { get; set; }
    [Required]
    [Range(1, int.MaxValue)]
    public int RoleId { get; set; }
}
