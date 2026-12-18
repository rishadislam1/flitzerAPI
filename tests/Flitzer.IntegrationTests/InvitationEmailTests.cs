using System.Net;
using Flitzer.Application;
using Flitzer.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Flitzer.IntegrationTests;

public class MailFactory : ApiFactory
{
    public Mailbox Mail { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(Mail));
    }
}

public class InvitationEmailTests(MailFactory api) : IClassFixture<MailFactory>
{
    [Fact]
    public async Task Emails_the_code_and_keeps_the_invitation_when_email_fails()
    {
        var owner = await api.UserAsync("Owner");
        var team = await owner.WorkspaceAsync("Team www.evil.example");

        var sent = await owner.InviteAsync(team.Id, "new.person@example.test");

        Assert.True(sent.EmailSent);
        var (to, subject, body) = Assert.Single(api.Mail.Sent);
        Assert.Equal("new.person@example.test", to);
        Assert.Contains("Owner invited you to Team on Flitzer", subject);
        Assert.Contains(sent.Token, body);
        Assert.DoesNotContain("evil", body);

        api.Mail.FailuresLeft = 1;
        var failed = await owner.InviteAsync(team.Id, "other.person@example.test");

        Assert.False(failed.EmailSent);
        Assert.NotEmpty(failed.Token);
    }

    private sealed class Capture(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }

    [Fact]
    public async Task Sends_through_Brevo_and_reports_a_refusal_without_the_key()
    {
        var options = new EmailOptions { BrevoApiKey = "test-key", From = "team@example.test" };
        var accepted = new Capture(HttpStatusCode.Created);

        await new BrevoEmailSender(options, new HttpClient(accepted)).SendAsync("a@example.test", "Hi", "Text", default);

        Assert.Equal("https://api.brevo.com/v3/smtp/email", accepted.Request!.RequestUri!.ToString());
        Assert.Equal("test-key", accepted.Request.Headers.GetValues("api-key").Single());
        Assert.Contains("\"textContent\":\"Text\"", accepted.Body);

        var refused = new BrevoEmailSender(options, new HttpClient(new Capture(HttpStatusCode.Unauthorized)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => refused.SendAsync("a@example.test", "Hi", "Text", default));
        Assert.Equal("Brevo answered 401.", error.Message);
    }
}
