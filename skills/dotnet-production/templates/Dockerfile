# syntax=docker/dockerfile:1
# Multi-stage build for an ASP.NET Core API. Replace Store.Api with your project name.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore layer: copy only what restore needs so it caches between code changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Store.Api/Store.Api.csproj src/Store.Api/
RUN dotnet restore src/Store.Api/Store.Api.csproj
COPY . .
RUN dotnet publish src/Store.Api/Store.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

# Chiseled: no shell, no package manager, non-root by default. Use aspnet:10.0 if you need ICU or a shell.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=1
EXPOSE 8080
ENTRYPOINT ["dotnet", "Store.Api.dll"]
