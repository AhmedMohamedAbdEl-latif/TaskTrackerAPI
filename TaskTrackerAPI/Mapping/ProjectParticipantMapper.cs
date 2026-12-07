namespace TaskTrackerAPI.Mapping;

public static class ProjectParticipantMapper
{
    public static ProjectParticipantResponseDto ToResponseDto(ProjectParticipant participant) => new()
    {
        UserId = participant.UserId,
        Name = participant.User.Name,
        Email = participant.User.Email,
        IsOwner = participant.IsOwner,
        RoleId = participant.RoleId,
        RoleName = participant.Role?.Name,
        JoinedAtUtc = participant.JoinedAtUtc
    };
}
