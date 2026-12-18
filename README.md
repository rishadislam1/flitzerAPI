# APIForge API (`flitzerAPI`)

Optional cloud backend for [APIForge](https://github.com/rishadislam1/flitzer): accounts, team workspaces (maximum 5 members), sync, real-time collaboration and monitoring. The desktop client never needs it to send requests.

> **Status: not started.** The code is the ASP.NET Core Web API starter with its weather forecast sample.

## Planned stack

ASP.NET Core Web API, PostgreSQL, Entity Framework Core, ASP.NET Core Identity, JWT, SignalR, Hangfire, xUnit. Only ASP.NET Core and OpenAPI are set up today.

## Getting started

Requires the .NET 10 SDK or newer, with the ASP.NET Core 10 runtime.

```bash
dotnet restore PostManAPI.slnx
dotnet build PostManAPI.slnx
dotnet run --project PostManAPI --launch-profile https
```

| URL | Purpose |
|---|---|
| `https://localhost:7071/weatherforecast` | Sample endpoint |
| `https://localhost:7071/openapi/v1.json` | OpenAPI document (development only) |

If the browser rejects the certificate, run `dotnet dev-certs https --trust` once.

## Design documents

- [System architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SYSTEM_ARCHITECTURE.md)
- [Database design](https://github.com/rishadislam1/flitzer/blob/main/docs/DATABASE_DESIGN.md)
- [Security architecture](https://github.com/rishadislam1/flitzer/blob/main/docs/SECURITY_ARCHITECTURE.md)
- [Development roadmap](https://github.com/rishadislam1/flitzer/blob/main/docs/DEVELOPMENT_ROADMAP.md) (backend begins at Phase 19)

Do not commit secrets; keep connection strings and keys in user secrets or environment variables.
