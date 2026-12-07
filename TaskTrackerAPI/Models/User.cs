using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.Models
{
    public class User
    {
        public int Id { get; set; }

        [MaxLength(70)]
        [Required]
        public string Name { get; set; } = string.Empty;

        [MaxLength(100)]
        [Required]
        public string Email { get; set; } = string.Empty;

        public bool IsSuperAdmin { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime? DeactivatedAtUtc { get; set; }
        public int? DeactivatedByUserId { get; set; }
        [MaxLength(64)]
        public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

        public bool TwoFactorEnabled { get; set; }

        [MaxLength(2000)]
        public string? TwoFactorSecretProtected { get; set; }

        [MaxLength(2000)]
        public string? TwoFactorRecoveryCodeHashesJson { get; set; }

        public long? TwoFactorLastUsedTimeStep { get; set; }

        [MaxLength(255)]
        [Required]
        public string PasswordHash { get; set; } = string.Empty;
    }

}
