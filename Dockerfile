# syntax=docker/dockerfile:1

# ---- Build (läuft auf der Plattform des Builders, erzeugt Code für die Zielplattform) ----
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
# Version des Servers. Leer = aus Bastion.Server.csproj. Mit --build-arg VERSION=x.y.z überschreibbar (CI).
ARG VERSION=
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src

COPY Directory.Build.props AgentVersion.props BastionRmm.slnx ./
COPY src/Bastion.Shared/Bastion.Shared.csproj src/Bastion.Shared/
COPY src/Bastion.Server/Bastion.Server.csproj src/Bastion.Server/
RUN dotnet restore src/Bastion.Server/Bastion.Server.csproj -a $TARGETARCH

COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Server/ src/Bastion.Server/
RUN dotnet publish src/Bastion.Server/Bastion.Server.csproj -c Release -a $TARGETARCH \
      --no-restore -o /app ${VERSION:+-p:Version=$VERSION} -p:UseAppHost=false

# ---- Agent-Pakete für alle Plattformen (einmal gebaut, für beide Image-Architekturen gleich) ----
# Die Version kommt aus AgentVersion.props, nicht aus VERSION. Ohne Änderung am Agent nimmt Docker diese Stufe aus dem Cache.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS agents
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
RUN apt-get update && apt-get install -y --no-install-recommends zip && rm -rf /var/lib/apt/lists/*
WORKDIR /src

COPY Directory.Build.props AgentVersion.props ./
COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Agent/ src/Bastion.Agent/
COPY packaging/ packaging/
RUN set -eu; mkdir -p /packages; \
    for rid in win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64; do \
      out=/out/$rid; \
      dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r $rid -o $out; \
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

# ---- Zusatzprogramme für Windows-Agents: portable PowerShell 7 (MIT) und ffmpeg (LGPL-Build ohne x264) ----
# Die Agents holen sie im Hintergrund vom Server, wenn sie ihnen fehlen. Diese Stufe hängt nicht an VERSION,
# Docker nimmt sie also aus dem Cache, bis sich die Versionen hier ändern.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS tools
ARG PWSH_VERSION=7.6.11
ARG FFMPEG_BRANCH=8.1
RUN apt-get update && apt-get install -y --no-install-recommends zip unzip && rm -rf /var/lib/apt/lists/*
RUN set -eu; mkdir -p /tools /work; cd /work; \
    for arch in x64 arm64; do \
      curl -fsSL -o pwsh.zip "https://github.com/PowerShell/PowerShell/releases/download/v$PWSH_VERSION/PowerShell-$PWSH_VERSION-win-$arch.zip"; \
      mv pwsh.zip /tools/pwsh-win-$arch.zip; \
      echo "$PWSH_VERSION" > /tools/pwsh-win-$arch.version; \
      case $arch in x64) ff=win64 ;; arm64) ff=winarm64 ;; esac; \
      curl -fsSL -o ff.zip "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n$FFMPEG_BRANCH-latest-$ff-lgpl-$FFMPEG_BRANCH.zip" \
        || curl -fsSL -o ff.zip "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-$ff-lgpl.zip"; \
      rm -rf ff pkg; mkdir -p pkg; unzip -q ff.zip -d ff; \
      cp ff/*/bin/ffmpeg.exe ff/*/LICENSE.txt pkg/; \
      (cd pkg && zip -q9 /tools/ffmpeg-win-$arch.zip ffmpeg.exe LICENSE.txt); \
      echo "$FFMPEG_BRANCH-$(sha256sum pkg/ffmpeg.exe | cut -c1-12)" > /tools/ffmpeg-win-$arch.version; \
      rm -rf ff ff.zip pkg; \
    done; \
    ls -l /tools; cat /tools/*.version

# ---- Laufzeit ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
COPY --from=agents /packages ./agents
COPY --from=tools /tools ./tools

ENV DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080 8443

# Datenverzeichnis (u. a. selbstsigniertes Zertifikat), gehört dem App-Benutzer.
RUN mkdir -p /data && chown $APP_UID /data
VOLUME /data

# Läuft als unprivilegierter Benutzer "app" aus dem Basis-Image.
USER $APP_UID
ENTRYPOINT ["dotnet", "Bastion.Server.dll"]
