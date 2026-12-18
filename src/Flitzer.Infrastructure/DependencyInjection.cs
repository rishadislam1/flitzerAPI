using Flitzer.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flitzer.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddFlitzer(this IServiceCollection services)
    {
        // Read when first used, so tests and hosting can supply their own configuration.
        services.AddDbContext<AppDbContext>((provider, options) =>
        {
            var connection = provider.GetRequiredService<IConfiguration>().GetConnectionString("Flitzer")
                ?? throw new InvalidOperationException("Set the connection string ConnectionStrings:Flitzer.");
            options.UseNpgsql(connection);
        });
        services.AddScoped<IAppDb>(provider => provider.GetRequiredService<AppDbContext>());

        services.AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                // Length matters more than a mix of character types.
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 5;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<AppDbContext>();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider =>
            provider.GetRequiredService<IConfiguration>().GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions());
        services.AddSingleton(provider =>
            provider.GetRequiredService<IConfiguration>().GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions());
        services.AddSingleton<JwtKeys>();
        services.AddSingleton<IAccessTokens>(provider => provider.GetRequiredService<JwtKeys>());

        services.AddKeyedSingleton("google", (_, _) => new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
        services.AddSingleton<IGoogleIdentity>(provider => new GoogleIdentity(
            provider.GetRequiredService<IConfiguration>().GetSection("Google").Get<GoogleOptions>() ?? new GoogleOptions(),
            provider.GetRequiredKeyedService<HttpClient>("google")));

        services.AddScoped<Audit>();
        services.AddScoped<AuthService>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<WorkspaceAccess>();
        services.AddScoped<WorkspaceService>();
        services.AddScoped<MemberService>();
        services.AddScoped<SyncService>();
        services.AddScoped<SharedItemService>();

        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IConfiguration>().GetSection("Monitoring")
                .Get<MonitorOptions>() ?? new MonitorOptions();
            return options.RunnerKey is { Length: > 0 and < 32 }
                ? throw new InvalidOperationException("Monitoring:RunnerKey must be at least 32 characters.")
                : options;
        });
        services.AddSingleton(provider =>
            provider.GetRequiredService<IConfiguration>().GetSection("Email").Get<EmailOptions>() ?? new EmailOptions());
        services.AddSingleton<ISecretBox, SecretBox>();
        services.AddSingleton<IEmailSender>(provider =>
        {
            var email = provider.GetRequiredService<EmailOptions>();
            return string.IsNullOrWhiteSpace(email.BrevoApiKey)
                ? new SmtpEmailSender(email)
                : new BrevoEmailSender(email, new HttpClient(new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                    AllowAutoRedirect = false,
                })
                { Timeout = TimeSpan.FromSeconds(15) });
        });
        services.AddSingleton<WorkerPresence>();
        services.AddScoped<MonitorService>();
        services.AddScoped<RunQueue>();
        return services;
    }
}
