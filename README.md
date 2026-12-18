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

Create the tables. The server changes the database only if `Database:MigrateOnStartup` is set:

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

## Docker and hosting

`docker compose up --build` runs the server and PostgreSQL after you fill in `.env`. [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) walks through that, free hosting and Google sign-in.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `ConnectionStrings:Flitzer` | none | Required |
| `Jwt:PrivateKeyPem` | none | ECDSA P-256 private key that signs access tokens. Required outside development; in development a temporary key is made, so a restart signs everyone out |
| `Google:ClientId`, `Google:ClientSecret` | none | Turns on Sign in with Google. See below |
| `ReverseProxy:KnownProxies` | none | Addresses of reverse proxies whose `X-Forwarded-For` is believed. Set it behind a proxy, or rate limits count everyone as one address |
| `Database:MigrateOnStartup` | false | Creates and updates the tables when the server starts, for hosts where `dotnet ef` cannot be run |
| `ReverseProxy:Hops` | 0 | Number of proxies in front, when their addresses are unknown and only they can reach the server |
| `PORT` | none | Port to listen on, as hosting services set it |
| `Jwt:AccessTokenLifetime` | 15 minutes | |
| `Auth:RefreshTokenLifetime` | 30 days | |
| `RateLimits:AuthPerMinute` | 10 | Per address: registration, sign-in, token refresh, password change |
| `RateLimits:InvitationsPerHour` | 30 | Per person |
| `RateLimits:RequestsPerMinute` | 300 | Per person, or address when signed out |

Make a signing key with `openssl ecparam -name prime256v1 -genkey -noout` (Git for Windows ships `openssl`) and keep it in user secrets, environment variables or a secret store. Never commit it.

Behind a reverse proxy, configure forwarded headers first, or every caller shares one rate limit.

## Sign in with Google

1. In [Google Cloud Console](https://console.cloud.google.com/apis/credentials), configure the consent screen, then create an OAuth client ID of type **Desktop app**.
2. Give the server its id and secret, never in a committed file:

```
dotnet user-secrets set "Google:ClientId" "YOUR_ID.apps.googleusercontent.com" --project src/Flitzer.Api
dotnet user-secrets set "Google:ClientSecret" "YOUR_SECRET" --project src/Flitzer.Api
```

The desktop app asks the server for the client id, opens the system browser with PKCE and a loopback address, and hands the code to the server, which exchanges it and checks the identity token. An existing password account is not taken over by its email address: its owner signs in and connects Google.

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

## Monitoring

Members of a workspace see its monitors; owners and editors create, change, pause, run and delete them. A monitor checks one request, or runs a shared collection or folder with its tests, every few minutes.

| Endpoint (under `/api/v1/workspaces/{id}/monitors`) | Purpose |
|---|---|
| `GET`, `POST`, `GET/PUT/DELETE {monitorId}` | Manage monitors |
| `POST {monitorId}/pause`, `.../resume`, `.../runs` | Pause, resume, run now |
| `GET {monitorId}/runs`, `.../runs/{runId}` | History, and one run's report and logs |
| `GET {monitorId}/stats?days=`, `.../alerts` | Uptime and response times; alert emails |
| `GET /api/v1/monitoring/limits` | What this server allows and has set up |

This server never calls the monitored API. Due runs are queued in PostgreSQL by a background service; a separate **worker** (`apps/runner` in the desktop repository, the same engine as the app) takes them over `/internal/runner` with a key, and reports back. A monitor goes down after its set number of consecutive failures; the chosen members are emailed then and when it recovers. A run no worker takes is recorded as an error and does not count against the API.

## Deploying monitoring

1. Apply the `Monitoring` migration: `dotnet ef database update` as above.
2. Set the configuration below from a secret store or environment variables (`__` separates levels).
3. Run at least one worker: build `apps/runner/Dockerfile` from the desktop repository, or `npm run build -w @flitzer/cloud-runner` and `node apps/runner/dist/main.js`.

| Setting | Meaning |
|---|---|
| `Monitoring__RunnerKey` | 32 or more random characters, also given to workers. Without it no worker can connect |
| `Monitoring__SecretKeys__v1`, `Monitoring__SecretKeyVersion=v1` | 32 random bytes in base64 (`openssl rand -base64 32`), for monitor secrets. Keep old versions to read old values; losing a key loses the secrets |
| `Email__Host`, `Email__Port` (587), `Email__Username`, `Email__Password`, `Email__From` | SMTP for invitations and alerts. Without email, invitation codes are passed on by hand and alerts are only recorded |
| `Email__BrevoApiKey`, `Email__From` | Sends over HTTPS through Brevo instead of SMTP. `Email__From` must be a sender verified there |
| `Monitoring__MinIntervalMinutes` (5), `MaxMonitorsPerWorkspace` (25), `MaxRequestsPerRun` (100) | Limits, shown to users |
| `Monitoring__RequestTimeoutSeconds` (30), `RunTimeoutSeconds` (300), `MaxResponseBytes` (5 MB) | Limits on one run |
| `Monitoring__RetentionDays` (30), `MaxRunsPerMonitor` (10000), `AlertRepeatMinutes` (15) | History and alert spacing |

Worker: `FLITZER_API_URL`, `FLITZER_RUNNER_KEY`, `RUNNER_CONCURRENCY` (4), `RUNNER_POLL_MS` (5000), `RUNNER_BLOCKED_PORTS`, `RUNNER_ALLOW_RANGES`. The address must be `https` unless local; `RUNNER_ALLOW_HTTP=true` permits http on a private network.

Network requirements:

- The reverse proxy must not expose `/internal/` to the internet; only workers need it.
- The worker refuses private, loopback, link-local and metadata addresses after name resolution, on every redirect. **Also** restrict it at the network: allow outbound internet and the API only, no database, no internal subnets, and require IMDSv2 or disable the metadata service on its host.
- `RUNNER_ALLOW_RANGES` opens private ranges to **every** monitor of **every** workspace. Leave it empty on a shared server. Metadata addresses stay closed regardless.
- Run the worker as its own container or machine, without the API's configuration.

## Design documents

- [System architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SYSTEM_ARCHITECTURE.md)
- [Database design](https://github.com/rishadislam1/flitzer/blob/main/docs/DATABASE_DESIGN.md)
- [Security architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SECURITY_ARCHITECTURE.md)
- [Development roadmap](https://github.com/rishadislam1/flitzer/blob/main/docs/DEVELOPMENT_ROADMAP.md)
