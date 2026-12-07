namespace TaskTrackerAPI.Services.Auth;

public interface IEmailSender
{
    Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken = default);
}
