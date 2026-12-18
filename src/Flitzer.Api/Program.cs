using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flitzer.Api;
using Flitzer.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 1024 * 1024);
// Hosting services say which port to listen on in PORT.
if (builder.Configuration["PORT"] is { Length: > 0 } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{int.Parse(port)}");
}

builder.Services.AddFlitzer();
builder.Services.AddFlitzerRateLimits();
builder.Services.AddSignalR();
builder.Services.AddHostedService<Scheduler>();
builder.Services.AddSingleton<IUserIdProvider, SubjectUserId>();
builder.Services.AddScoped<WorkspaceNotifier>();
builder.Services.AddScoped<NotifyMembers>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ProblemHandling>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealth>("database");

builder.Services.AddControllers(mvc =>
{
    // JSON only, so the contract does not offer plain text.
    mvc.OutputFormatters.RemoveType<StringOutputFormatter>();
    mvc.OutputFormatters.OfType<SystemTextJsonOutputFormatter>().First().SupportedMediaTypes.Remove("text/json");
}).AddJsonOptions(json =>
{
    // A misspelled field is refused rather than silently ignored.
    json.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    json.JsonSerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    json.JsonSerializerOptions.Converters.Add(
        new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
});
// The OpenAPI generator reads these options, not the controllers' ones.
builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtKeys, JwtOptions>((options, keys, jwt) =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = keys.Key,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        options.Events = new JwtBearerEvents
        {
            // A signed-out session stops working at once, not when its access token runs out.
            OnTokenValidated = async context =>
            {
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var sessionId = context.Principal!.SessionId();
                var userId = context.Principal!.UserId();
                if (!await db.Sessions.AnyAsync(
                        s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null,
                        context.HttpContext.RequestAborted))
                {
                    context.Fail("The session has ended.");
                }
            },
        };
    });
// Everything needs a signed-in user unless it says otherwise.
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info = new OpenApiInfo { Title = "Flitzer API", Version = "v1" };
    document.Servers = [];
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
    {
        ["bearer"] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT" },
    };
    return Task.CompletedTask;
}).AddOperationTransformer((operation, context, _) =>
{
    if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
    {
        operation.Security =
            [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("bearer", context.Document)] = [] }];
    }

    return Task.CompletedTask;
}));

var app = builder.Build();

// Loaded now, so that a bad key stops the server with its reason instead of failing requests.
app.Services.GetRequiredService<JwtKeys>();

if (string.IsNullOrWhiteSpace(app.Services.GetRequiredService<JwtOptions>().PrivateKeyPem))
{
    if (!app.Environment.IsDevelopment())
    {
        throw new InvalidOperationException("Set Jwt:PrivateKeyPem to an ECDSA P-256 private key.");
    }

    app.Logger.LogWarning("No Jwt:PrivateKeyPem set: using a key that lasts until the server stops.");
}

// Off unless asked for: changing a database is the operator's decision.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
}

// Behind a reverse proxy, rate limits must see the caller's address, not the proxy's. Only
// the proxies listed are believed. A hosting service whose proxy addresses are unknown, and
// which alone can reach the server, is described by the number of proxies in front instead.
var proxies = app.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
var hops = app.Configuration.GetValue<int>("ReverseProxy:Hops");
if (proxies.Length > 0 || hops > 0)
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    };
    if (hops > 0)
    {
        forwarded.ForwardLimit = hops;
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
    }

    foreach (var proxy in proxies)
    {
        forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
    }

    app.UseForwardedHeaders(forwarded);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapHealthChecks("/health").AllowAnonymous();
app.MapControllers();
// A connection closes when its access token runs out, and reconnects with a new one.
app.MapHub<WorkspaceHub>("/hubs/workspaces", hub => hub.CloseOnAuthenticationExpiration = true);

app.Run();

public partial class Program;
