# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first, so a code change does not download the packages again.
COPY Directory.Build.props ./
COPY src/Flitzer.Api/Flitzer.Api.csproj src/Flitzer.Api/
COPY src/Flitzer.Application/Flitzer.Application.csproj src/Flitzer.Application/
COPY src/Flitzer.Domain/Flitzer.Domain.csproj src/Flitzer.Domain/
COPY src/Flitzer.Infrastructure/Flitzer.Infrastructure.csproj src/Flitzer.Infrastructure/
RUN dotnet restore src/Flitzer.Api/Flitzer.Api.csproj

COPY src/ src/
RUN dotnet publish src/Flitzer.Api/Flitzer.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# Not root. Listens on $PORT when the host sets it, otherwise 8080.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Flitzer.Api.dll"]
