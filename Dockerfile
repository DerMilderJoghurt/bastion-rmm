# syntax=docker/dockerfile:1

# ---- Build (läuft auf der Plattform des Builders, erzeugt Code für die Zielplattform) ----
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
# Leer = Version aus Directory.Build.props. Mit --build-arg VERSION=x.y.z überschreibbar (CI).
ARG VERSION=
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src

COPY Directory.Build.props BastionRmm.slnx ./
COPY src/Bastion.Shared/Bastion.Shared.csproj src/Bastion.Shared/
COPY src/Bastion.Server/Bastion.Server.csproj src/Bastion.Server/
RUN dotnet restore src/Bastion.Server/Bastion.Server.csproj -a $TARGETARCH

COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Server/ src/Bastion.Server/
RUN dotnet publish src/Bastion.Server/Bastion.Server.csproj -c Release -a $TARGETARCH \
      --no-restore -o /app ${VERSION:+-p:Version=$VERSION} -p:UseAppHost=false

# ---- Agent-Pakete für alle Plattformen (einmal gebaut, für beide Image-Architekturen gleich) ----
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS agents
# Leer = Version aus Directory.Build.props. Mit --build-arg VERSION=x.y.z überschreibbar (CI).
ARG VERSION=
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
RUN apt-get update && apt-get install -y --no-install-recommends zip && rm -rf /var/lib/apt/lists/*
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Agent/ src/Bastion.Agent/
COPY packaging/ packaging/
RUN set -eu; mkdir -p /packages; \
    for rid in win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64; do \
      out=/out/$rid; \
      dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r $rid -o $out ${VERSION:+-p:Version=$VERSION}; \
      case $rid in \
        win-*)   cp packaging/windows/* $out/ && (cd $out && zip -qr /packages/bastion-agent-$rid.zip .) ;; \
        linux-*) cp packaging/linux/* $out/ ;; \
        osx-*)   cp packaging/macos/* $out/ ;; \
      esac; \
      case $rid in \
        win-*) ;; \
        *) chmod 0755 $out/bastion-agent $out/*.sh && tar -czf /packages/bastion-agent-$rid.tar.gz -C $out --owner=0 --group=0 . ;; \
      esac; \
    done; \
    ls -l /packages

# ---- Laufzeit ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
COPY --from=agents /packages ./agents

ENV DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080 8443

# Datenverzeichnis (u. a. selbstsigniertes Zertifikat), gehört dem App-Benutzer.
RUN mkdir -p /data && chown $APP_UID /data
VOLUME /data

# Läuft als unprivilegierter Benutzer "app" aus dem Basis-Image.
USER $APP_UID
ENTRYPOINT ["dotnet", "Bastion.Server.dll"]
