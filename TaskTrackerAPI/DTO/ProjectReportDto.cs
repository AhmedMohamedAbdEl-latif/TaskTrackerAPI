namespace TaskTrackerAPI.DTO;

public sealed class ProjectReportDto
{
    public int ProjectId { get; set; }
    public int TotalTasks { get; set; }
    public int ToDo { get; set; }
    public int InProgress { get; set; }
    public int Done { get; set; }
    public int Cancelled { get; set; }
    public int OverdueOpenTasks { get; set; }
    public List<MemberTaskLoadDto> MemberWorkload { get; set; } = new();
}

public sealed class MemberTaskLoadDto
{
    public int UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int OpenTasks { get; set; }
    public int OverdueTasks { get; set; }
}
