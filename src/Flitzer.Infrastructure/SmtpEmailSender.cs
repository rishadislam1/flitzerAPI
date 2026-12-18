using System.Net;
using System.Net.Mail;
using Flitzer.Application;

namespace Flitzer.Infrastructure;

/// <summary>
/// The "Email" configuration section. It needs a sender and either a Brevo API key or an SMTP host;
/// without them no email is sent.
/// </summary>
public class EmailOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }

    /// <summary>Sends over HTTPS through Brevo, for hosts that block the SMTP ports. Used before SMTP.</summary>
    public string? BrevoApiKey { get; set; }

    /// <summary>STARTTLS. Turn off only for a relay on the same private network.</summary>
    public bool UseTls { get; set; } = true;
}

public class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    public bool Available => !string.IsNullOrWhiteSpace(options.Host) && !string.IsNullOrWhiteSpace(options.From);

    public async Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.UseTls };
        if (!string.IsNullOrEmpty(options.Username))
        {
            client.Credentials = new NetworkCredential(options.Username, options.Password);
        }

        using var message = new MailMessage(options.From!, to, subject, body);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, limit.Token);
    }
}
