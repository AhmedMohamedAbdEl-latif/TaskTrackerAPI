using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models
{
    public class Project
    {
        public int Id { get; set; }
        [MaxLength(100)]
        [Required]
        public string Name { get; set; } = string.Empty;
        public DateTime? ArchivedAtUtc { get; set; }
        public int? ArchivedByUserId { get; set; }
        public ICollection<ProjectParticipant> Participants { get; set; } = new List<ProjectParticipant>();
    }
}
