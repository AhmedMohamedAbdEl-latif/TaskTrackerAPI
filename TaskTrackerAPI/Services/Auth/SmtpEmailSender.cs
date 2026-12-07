using System.Net;
using System.Net.Mail;

namespace TaskTrackerAPI.Services.Auth;

public sealed class SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken = default)
    {
        var host = configuration["Email:Smtp:Host"];
        var from = configuration["Email:From"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
        {
            logger.LogError("Password reset email was not sent because Email:Smtp:Host or Email:From is not configured.");
            return false;
        }

        if (!int.TryParse(configuration["Email:Smtp:Port"], out var port) || port is < 1 or > 65535)
        {
            logger.LogError("Password reset email was not sent because Email:Smtp:Port is invalid.");
            return false;
        }

        using var message = new MailMessage(from, recipient, subject, body) { IsBodyHtml = false };
#pragma warning disable SYSLIB0014
        using var client = new SmtpClient(host, port)
        {
            EnableSsl = bool.TryParse(configuration["Email:Smtp:EnableSsl"], out var ssl) && ssl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false
        };
        var username = configuration["Email:Smtp:Username"];
        var password = configuration["Email:Smtp:Password"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password);
        try
        {
            await client.SendMailAsync(message, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is SmtpException or OperationCanceledException)
        {
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
            logger.LogError(exception, "Password reset email delivery failed.");
            return false;
        }
#pragma warning restore SYSLIB0014
    }
}

public sealed class UnconfiguredEmailSender(ILogger<UnconfiguredEmailSender> logger) : IEmailSender
{
    public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken = default)
    {
        logger.LogError("Email delivery is unavailable because no email provider is configured.");
        return Task.FromResult(false);
    }
}
