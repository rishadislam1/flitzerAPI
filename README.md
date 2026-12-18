# Flitzer API (`flitzerAPI`)

The optional cloud backend for [Flitzer](https://github.com/rishadislam1/flitzer). The desktop app never needs it to build or send requests.

## What it does

- Accounts: registration, sign-in, sign-out, profile, password change, device sessions.
- Organizations, workspaces, settings, invitations, members, ownership transfer.
- Roles (owner, editor, viewer) checked on the server for every request.
- At most **5 members per workspace**, owner included. A pending invitation holds a seat.
- Names and descriptions of shared collections and environments.
- Audit events, input validation, problem-details errors and rate limits.

Not here yet: synchronization of requests and variables, real-time collaboration, email, password reset, two-factor sign-in, scheduled runs and monitoring.

## Layout

| Folder | Contents |
|---|---|
| `src/Flitzer.Domain` | Entities, roles, permissions, the seat limit |
| `src/Flitzer.Application` | Use cases and the wire types |
| `src/Flitzer.Infrastructure` | PostgreSQL (EF Core), Identity, token signing, migrations |
| `src/Flitzer.Api` | Controllers, authentication, errors, rate limits |
| `tests` | xUnit unit and integration tests |
| `docs/openapi.v1.json` | The API contract clients are written against |

## Getting started

Needs the .NET 10 SDK or newer with the ASP.NET Core 10 runtime, and PostgreSQL 16 or newer.

```powershell
dotnet tool restore
```

Tell it where the database is. This is kept in user secrets, outside the repository:

```powershell
dotnet user-secrets set "ConnectionStrings:Flitzer" "Host=localhost;Database=flitzer;Username=flitzer;Password=YOUR_PASSWORD" --project src/Flitzer.Api
```

Create the tables. The server never changes the database by itself:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
```

```powershell
dotnet ef database update --project src/Flitzer.Infrastructure --startup-project src/Flitzer.Api
```

```powershell
dotnet run --project src/Flitzer.Api --launch-profile https
```

| URL | Purpose |
|---|---|
| `https://localhost:7071/health` | Is the server up and the database reachable |
| `https://localhost:7071/openapi/v1.json` | OpenAPI document (development only) |

If the certificate is rejected, run `dotnet dev-certs https --trust` once.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings:Flitzer` | none | Required |
| `Jwt:PrivateKeyPem` | none | ECDSA P-256 private key that signs access tokens. Required outside development; in development a temporary key is made, so a restart signs everyone out |
| `Jwt:AccessTokenLifetime` | 15 minutes | |
| `Auth:RefreshTokenLifetime` | 30 days | |
| `RateLimits:AuthPerMinute` | 10 | Per address: registration, sign-in, token refresh, password change |
| `RateLimits:InvitationsPerHour` | 30 | Per person |
| `RateLimits:RequestsPerMinute` | 300 | Per person, or address when signed out |

Make a signing key with `openssl ecparam -name prime256v1 -genkey -noout` (Git for Windows ships `openssl`) and keep it in user secrets, environment variables or a secret store. Never commit it.

Behind a reverse proxy, configure forwarded headers first, or every caller shares one rate limit.

## Using the API

- Sign in at `POST /api/v1/auth/login`, then send `Authorization: Bearer <accessToken>`.
- `POST /api/v1/auth/refresh` returns a new pair. Each refresh token works once; using one again ends the session.
- Errors are RFC 9457 problems with a stable `code`, for example `workspace_full` or `version_conflict`.
- Someone outside a workspace gets `404`; a member whose role is too low gets `403`.
- No email is sent yet. Creating an invitation returns its token once, for the inviter to pass on. Only an account with the invited address can accept it. Addresses are not verified, so pass the token only to the person it is for.

## Tests

Integration tests need a PostgreSQL server where they may create and drop their own databases:

```powershell
$env:FLITZER_TEST_DB = "Host=127.0.0.1;Username=postgres;Password=YOUR_PASSWORD"
```

```powershell
dotnet test Flitzer.slnx
```

After a deliberate change to the API, set `UPDATE_OPENAPI=1`, run the tests and commit `docs/openapi.v1.json`.

## Synchronization

| Endpoint | Purpose |
|---|---|
| `GET /api/v1/workspaces/{id}/sync?since=` | Changes after a position, in order |
| `POST /api/v1/workspaces/{id}/sync` | Push changes, each with the version it was based on |
| `GET /api/v1/workspaces/{id}/items/{itemId}/versions` | Up to 50 earlier versions |
| `GET /api/v1/workspaces/{id}/activity` | Who did what (any member) |
| `/hubs/workspaces` (SignalR) | `changed(workspaceId)` to current members |

A push never overwrites newer work: it answers `conflict` with the current item. Collections, folders and requests need the collection permission, environments the environment permission; outsiders get 404. The desktop app removes secrets before upload; the server stores content as sent.

Behind a proxy, allow WebSocket upgrades for `/hubs`. Change notices reach clients of one server instance only; running several needs a SignalR backplane.

## Design documents

- [System architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SYSTEM_ARCHITECTURE.md)
- [Database design](https://github.com/rishadislam1/flitzer/blob/main/docs/DATABASE_DESIGN.md)
- [Security architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SECURITY_ARCHITECTURE.md)
- [Development roadmap](https://github.com/rishadislam1/flitzer/blob/main/docs/DEVELOPMENT_ROADMAP.md)
