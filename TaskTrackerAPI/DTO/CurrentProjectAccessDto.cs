namespace TaskTrackerAPI.DTO;

public sealed class CurrentProjectAccessDto
{
    public int OwnerId { get; set; }
    public bool IsOwner { get; set; }
    public List<string> PermissionKeys { get; set; } = new();
}
