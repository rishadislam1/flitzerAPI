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

        services.AddScoped<Audit>();
        services.AddScoped<AuthService>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<WorkspaceAccess>();
        services.AddScoped<WorkspaceService>();
        services.AddScoped<MemberService>();
        services.AddScoped<SyncService>();
        services.AddScoped<SharedItemService>();
        return services;
    }
}
