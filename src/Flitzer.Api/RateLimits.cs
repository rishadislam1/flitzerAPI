using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Flitzer.Api;

public class RateLimitOptions
{
    /// <summary>Registrations, sign-ins and token exchanges per minute from one address.</summary>
    public int AuthPerMinute { get; set; } = 10;

    /// <summary>Invitations one person can create or accept per hour.</summary>
    public int InvitationsPerHour { get; set; } = 30;

    /// <summary>All requests per minute from one person, or one address before signing in.</summary>
    public int RequestsPerMinute { get; set; } = 300;
}

public static class RateLimits
{
    public const string Auth = "auth";
    public const string Invitations = "invitations";

    public static IServiceCollection AddFlitzerRateLimits(this IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((options, configuration) =>
        {
            var limits = configuration.GetSection("RateLimits").Get<RateLimitOptions>() ?? new RateLimitOptions();

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                Window(Person(context), limits.RequestsPerMinute, TimeSpan.FromMinutes(1)));
            options.AddPolicy(Auth, context => Window(Address(context), limits.AuthPerMinute, TimeSpan.FromMinutes(1)));
            options.AddPolicy(Invitations, context =>
                Window(Person(context), limits.InvitationsPerHour, TimeSpan.FromHours(1)));

            options.OnRejected = async (context, _) =>
            {
                var response = context.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                {
                    response.Headers.RetryAfter = ((int)wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                var problem = new ProblemDetails { Status = response.StatusCode, Detail = "Too many requests. Try again later." };
                problem.Extensions["code"] = "rate_limited";
                await context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>()
                    .TryWriteAsync(new ProblemDetailsContext { HttpContext = context.HttpContext, ProblemDetails = problem });
            };
        });
        return services;
    }

    // Behind a reverse proxy, forwarded headers must be configured for this to be the client.
    private static string Address(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string Person(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true ? context.User.UserId().ToString() : Address(context);

    private static RateLimitPartition<string> Window(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
        });
}
