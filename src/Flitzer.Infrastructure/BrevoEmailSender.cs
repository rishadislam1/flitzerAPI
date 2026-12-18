using System.Net.Http.Json;
using Flitzer.Application;

namespace Flitzer.Infrastructure;

/// <summary>Plain-text email through Brevo's HTTPS API. The key goes only in the request header.</summary>
public class BrevoEmailSender(EmailOptions options, HttpClient client) : IEmailSender
{
    private static readonly Uri Endpoint = new("https://api.brevo.com/v3/smtp/email");

    public bool Available => !string.IsNullOrWhiteSpace(options.BrevoApiKey) && !string.IsNullOrWhiteSpace(options.From);

    public async Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                sender = new { email = options.From, name = "Flitzer" },
                to = new[] { new { email = to } },
                subject,
                textContent = body,
            }),
        };
        request.Headers.Add("api-key", options.BrevoApiKey!.Trim());
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The answer's body may repeat the address, so only the status is kept.
            throw new InvalidOperationException($"Brevo answered {(int)response.StatusCode}.");
        }
    }
}
