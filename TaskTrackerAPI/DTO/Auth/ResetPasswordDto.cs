using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.DTO.Auth;

public sealed class ResetPasswordDto
{
    [Required, MinLength(32), MaxLength(128)]
    public string Token { get; set; } = string.Empty;
    [Required, MinLength(12), MaxLength(128)]
    public string NewPassword { get; set; } = string.Empty;
}
