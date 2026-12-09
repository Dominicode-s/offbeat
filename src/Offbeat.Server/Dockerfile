# Build from the repository root: docker build -f src/Offbeat.Server/Dockerfile .
# (global.json is left out on purpose: it pins the Windows dev SDK's patch band, which the SDK image needn't match.)

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY Directory.Build.props .editorconfig ./
COPY src/Offbeat.Core/Offbeat.Core.csproj src/Offbeat.Core/
COPY src/Offbeat.Server/Offbeat.Server.csproj src/Offbeat.Server/
RUN dotnet restore src/Offbeat.Server/Offbeat.Server.csproj
COPY src/Offbeat.Core/ src/Offbeat.Core/
COPY src/Offbeat.Server/ src/Offbeat.Server/
ARG VERSION=0.0.0
ARG COMMIT=unknown
RUN dotnet publish src/Offbeat.Server/Offbeat.Server.csproj -c Release --no-restore -o /app "-p:Version=${VERSION}" "-p:SourceRevisionId=${COMMIT}"

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Npgsql looks for the GSSAPI (Kerberos) library at start-up; without it the runtime logs a missing-library error.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0
EXPOSE 8080
# The image's unprivileged user.
USER $APP_UID
ENTRYPOINT ["dotnet", "Offbeat.Server.dll"]
