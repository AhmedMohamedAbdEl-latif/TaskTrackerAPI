namespace TaskTrackerAPI.DTO;

public sealed class ProjectParticipantResponseDto
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsOwner { get; set; }
    public int? RoleId { get; set; }
    public string? RoleName { get; set; }
    public DateTime JoinedAtUtc { get; set; }
}
