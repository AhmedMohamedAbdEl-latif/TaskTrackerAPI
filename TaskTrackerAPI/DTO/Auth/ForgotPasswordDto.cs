using System.ComponentModel.DataAnnotations;

namespace TaskTrackerAPI.DTO.Auth;

public sealed class ForgotPasswordDto
{
    [Required, EmailAddress, MaxLength(100)]
    public string Email { get; set; } = string.Empty;
}
