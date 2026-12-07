namespace TaskTrackerAPI.DTO
{
    public class ProjectResponseDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int OwnerId { get; set; }
        public bool IsArchived { get; set; }
    }
}
