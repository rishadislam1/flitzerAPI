using Flitzer.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Flitzer.Application;

public class AuthOptions
{
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(30);
}

/// <summary>Accounts and sessions. Passwords are hashed and checked by ASP.NET Core Identity.</summary>
public class AuthService(
    IAppDb db,
    UserManager<AppUser> users,
    IPasswordHasher<AppUser> hasher,
    IAccessTokens accessTokens,
    Audit audit,
    AuthOptions options,
    TimeProvider clock,
    IGoogleIdentity google)
{
    private const string Google = "Google";

    // Checked when an address is unknown, so that takes about as long as a wrong password.
    private static readonly AppUser Nobody = new() { DisplayName = "" };
    private static string? _nobodyHash;

    public async Task<ProfileResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = request.Email.Trim();
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            UserName = email,
            Email = email,
            DisplayName = Text.Required(request.DisplayName, "display name"),
            CreatedAt = clock.GetUtcNow(),
        };

        return await db.InTransactionAsync(async () =>
        {
            Check(await users.CreateAsync(user, request.Password));
            audit.Add("user.registered", user.Id);
            await db.SaveChangesAsync(ct);
            return Profile(user);
        }, ct);
    }

    public async Task<TokenResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            _nobodyHash ??= hasher.HashPassword(Nobody, Secrets.NewToken());
            hasher.VerifyHashedPassword(Nobody, _nobodyHash, request.Password);
            throw WrongCredentials();
        }

        // A locked account answers like a wrong password, so it does not reveal that it exists.
        if (await users.IsLockedOutAsync(user))
        {
            throw WrongCredentials();
        }

        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            audit.Add("login.failed", user.Id);
            await db.SaveChangesAsync(ct);
            throw WrongCredentials();
        }

        await users.ResetAccessFailedCountAsync(user);
        return await StartSessionAsync(user, request.DeviceName, ct);
    }

    public ProvidersResponse Providers() =>
        new(google.ClientId is { } id ? new GoogleProvider(id) : null);

    /// <summary>
    /// Signs in with a Google account, creating the Flitzer account the first time. An existing
    /// account is never taken over by its address alone: its owner connects Google while signed in.
    /// </summary>
    public async Task<TokenResponse> GoogleSignInAsync(GoogleSignInRequest request, CancellationToken ct)
    {
        var external = await google.ExchangeAsync(request, ct);
        var user = await users.FindByLoginAsync(Google, external.Subject);
        if (user is null)
        {
            if (await users.FindByEmailAsync(external.Email) is not null)
            {
                throw new ConflictException("password_required",
                    "An account with this email address already exists. Sign in with your password, then connect Google.");
            }

            user = new AppUser
            {
                Id = Guid.CreateVersion7(),
                UserName = external.Email,
                Email = external.Email,
                EmailConfirmed = true,
                DisplayName = external.Name,
                CreatedAt = clock.GetUtcNow(),
            };
            await db.InTransactionAsync(async () =>
            {
                Check(await users.CreateAsync(user));
                Check(await users.AddLoginAsync(user, new UserLoginInfo(Google, external.Subject, Google)));
                audit.Add("user.registered", user.Id);
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
        }

        if (await users.IsLockedOutAsync(user))
        {
            throw WrongCredentials();
        }

        return await StartSessionAsync(user, request.DeviceName, ct);
    }

    public async Task ConnectGoogleAsync(Guid userId, GoogleSignInRequest request, CancellationToken ct)
    {
        var external = await google.ExchangeAsync(request, ct);
        var owner = await users.FindByLoginAsync(Google, external.Subject);
        if (owner?.Id == userId)
        {
            return;
        }

        if (owner is not null)
        {
            throw new ConflictException("google_in_use", "That Google account is connected to another account.");
        }

        var user = await UserAsync(userId);
        Check(await users.AddLoginAsync(user, new UserLoginInfo(Google, external.Subject, Google)));
        audit.Add("user.google_connected", userId);
        await db.SaveChangesAsync(ct);
    }

    private async Task<TokenResponse> StartSessionAsync(AppUser user, string? deviceName, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var session = new Session
        {
            UserId = user.Id,
            DeviceName = deviceName?.Trim() ?? "",
            CreatedAt = now,
            LastUsedAt = now,
        };
        db.Sessions.Add(session);
        audit.Add("login.succeeded", user.Id, subjectId: session.Id);
        return await IssueAsync(user, session, ct);
    }

    /// <summary>
    /// Exchanges a refresh token for a new pair. Each works once: using one again means someone
    /// has a copy, so the whole session ends.
    /// </summary>
    public async Task<TokenResponse> RefreshAsync(RefreshRequest request, CancellationToken ct)
    {
        var hash = Secrets.Hash(request.RefreshToken);
        var now = clock.GetUtcNow();
        var found = await (
            from token in db.RefreshTokens
            join session in db.Sessions on token.SessionId equals session.Id
            where token.TokenHash == hash
            select new { token, session }).SingleOrDefaultAsync(ct);

        if (found is null || found.session.RevokedAt is not null || found.token.ExpiresAt <= now)
        {
            throw InvalidToken();
        }

        // Only one of two simultaneous exchanges can claim the token.
        var claimed = await db.RefreshTokens
            .Where(t => t.Id == found.token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), ct);
        if (claimed == 0)
        {
            found.session.RevokedAt = now;
            audit.Add("session.token_reused", found.session.UserId, subjectId: found.session.Id);
            await db.SaveChangesAsync(ct);
            throw InvalidToken();
        }

        var user = await users.FindByIdAsync(found.session.UserId.ToString()) ?? throw InvalidToken();
        found.session.LastUsedAt = now;
        return await IssueAsync(user, found.session, ct);
    }

    public async Task LogoutAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        if (await RevokeAsync(db.Sessions.Where(s => s.Id == sessionId && s.UserId == userId), ct) == 0)
        {
            throw new NotFoundException();
        }

        audit.Add("session.revoked", userId, subjectId: sessionId);
        await db.SaveChangesAsync(ct);
    }

    public async Task LogoutEverywhereAsync(Guid userId, CancellationToken ct)
    {
        await RevokeAsync(db.Sessions.Where(s => s.UserId == userId), ct);
        audit.Add("session.all_revoked", userId);
        await db.SaveChangesAsync(ct);
    }

    public Task<List<SessionResponse>> SessionsAsync(Guid userId, Guid currentSessionId, CancellationToken ct)
    {
        var oldest = clock.GetUtcNow() - options.RefreshTokenLifetime;
        return db.Sessions
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.LastUsedAt > oldest)
            .OrderByDescending(s => s.LastUsedAt)
            .Select(s => new SessionResponse(s.Id, s.DeviceName, s.CreatedAt, s.LastUsedAt, s.Id == currentSessionId))
            .ToListAsync(ct);
    }

    public async Task<ProfileResponse> ProfileAsync(Guid userId) => Profile(await UserAsync(userId));

    public async Task<ProfileResponse> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken ct)
    {
        var user = await UserAsync(userId);
        user.DisplayName = Text.Required(request.DisplayName, "display name");
        audit.Add("user.profile_changed", userId);
        await db.SaveChangesAsync(ct);
        return Profile(user);
    }

    /// <summary>Changes the password and signs every other device out.</summary>
    public async Task ChangePasswordAsync(Guid userId, Guid sessionId, ChangePasswordRequest request, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var user = await UserAsync(userId);
            Check(await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword));
            await RevokeAsync(db.Sessions.Where(s => s.UserId == userId && s.Id != sessionId), ct);
            audit.Add("user.password_changed", userId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    private Task<int> RevokeAsync(IQueryable<Session> sessions, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return sessions.Where(s => s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct);
    }

    private async Task<TokenResponse> IssueAsync(AppUser user, Session session, CancellationToken ct)
    {
        var refresh = Secrets.NewToken();
        var expires = clock.GetUtcNow() + options.RefreshTokenLifetime;
        db.RefreshTokens.Add(new RefreshToken { SessionId = session.Id, TokenHash = Secrets.Hash(refresh), ExpiresAt = expires });
        await db.SaveChangesAsync(ct);
        var (access, accessExpires) = accessTokens.Issue(user, session.Id);
        return new TokenResponse(access, accessExpires, refresh, expires);
    }

    private async Task<AppUser> UserAsync(Guid userId) =>
        await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException();

    private static ProfileResponse Profile(AppUser user) => new(user.Id, user.Email!, user.DisplayName, user.CreatedAt);

    private static void Check(IdentityResult result)
    {
        if (result.Succeeded)
        {
            return;
        }

        if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            throw new ConflictException("email_taken", "An account with this email address already exists.");
        }

        throw new InvalidInputException("account_invalid", string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    private static UnauthorizedException WrongCredentials() =>
        new("invalid_credentials", "The email address or password is wrong.");

    private static UnauthorizedException InvalidToken() => new("invalid_refresh_token", "Sign in again.");
}
