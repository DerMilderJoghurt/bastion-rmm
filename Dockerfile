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
COPY src/Bastion.Sensors.Ping/Bastion.Sensors.Ping.csproj src/Bastion.Sensors.Ping/
COPY src/Bastion.Server/Bastion.Server.csproj src/Bastion.Server/
RUN dotnet restore src/Bastion.Server/Bastion.Server.csproj -a $TARGETARCH

COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Sensors.Ping/ src/Bastion.Sensors.Ping/
COPY src/Bastion.Server/ src/Bastion.Server/
COPY packaging/ packaging/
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
        linux-*) cp packaging/linux/* packaging/unix/* $out/ ;; \
        osx-*)   cp packaging/macos/* packaging/unix/* $out/ ;; \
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

# ---- Bastion Connect: Programm für den PC des Technikers (SSH, RDP, VPN) für Windows x64, Linux und macOS ----
# Eigene Version in src/Bastion.Connect/VERSION. Der Treiber Wintun kommt unverändert und signiert von WireGuard LLC.
FROM --platform=$BUILDPLATFORM golang:1.27 AS connect
ARG WINTUN_VERSION=0.14.1
ARG WINTUN_ZIP_SHA256=07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51
ARG WINTUN_DLL_SHA256=e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce
RUN apt-get update && apt-get install -y --no-install-recommends zip unzip && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY src/Bastion.Connect/go.mod src/Bastion.Connect/go.sum ./
RUN go mod download
COPY src/Bastion.Connect/ ./
RUN set -eu; \
    curl -fsSL -o /tmp/wintun.zip "https://www.wintun.net/builds/wintun-$WINTUN_VERSION.zip"; \
    echo "$WINTUN_ZIP_SHA256  /tmp/wintun.zip" | sha256sum -c -; \
    unzip -p /tmp/wintun.zip '*/amd64/wintun.dll' > assets/wintun.dll; \
    unzip -p /tmp/wintun.zip '*LICENSE.txt' > assets/wintun-LICENSE.txt; \
    echo "$WINTUN_DLL_SHA256  assets/wintun.dll" | sha256sum -c -; \
    mkdir -p /connect /tools; \
    CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -trimpath -ldflags "-s -w -H windowsgui" -o /connect/bastion-connect.exe .; \
    for target in linux/amd64 linux/arm64 darwin/amd64 darwin/arm64; do \
        CGO_ENABLED=0 GOOS=${target%/*} GOARCH=${target#*/} go build -trimpath -ldflags "-s -w" -o "/connect/${target%/*}-${target#*/}/bastion-connect" .; \
    done; \
    for arch in amd64 arm64; do CGO_ENABLED=0 GOOS=darwin GOARCH=$arch go build -trimpath -ldflags "-s -w" -o "/tmp/remote-$arch" ./macos/remote; done; \
    cp -r VERSION linux macos windows assets/inter-LICENSE.txt /connect/; cp winres/icon256.png /connect/icon.png; \
    tool() { echo "$(cat VERSION)-$(sha256sum "$2" | cut -c1-12)" > "/tools/connect-$1.version"; }; \
    for arch in amd64 arm64; do \
        rid=$(echo $arch | sed s/amd64/x64/); \
        rm -rf /tmp/linux /tmp/mac; mkdir -p /tmp/linux; app="/tmp/mac/Bastion Connect.app/Contents"; mkdir -p "$app/MacOS" "$app/Resources"; \
        cp /connect/linux-$arch/bastion-connect /connect/icon.png /tmp/linux/; \
        (cd /tmp/linux && zip -q9 /tools/connect-linux-$rid.zip bastion-connect icon.png); \
        tool linux-$rid /connect/linux-$arch/bastion-connect; \
        cp /connect/darwin-$arch/bastion-connect "$app/MacOS/"; cp macos/icon.icns "$app/Resources/"; \
        sed "s/@VERSION@/$(cat VERSION)/" macos/Info.plist > "$app/Info.plist"; \
        app="/tmp/mac/Bastion Fernwartung.app/Contents"; mkdir -p "$app/MacOS" "$app/Resources"; \
        cp "/tmp/remote-$arch" "$app/MacOS/bastion-remote"; cp macos/icon.icns "$app/Resources/"; cp macos/remote/Info.plist "$app/"; \
        (cd /tmp/mac && zip -q9r /tools/connect-osx-$rid.zip "Bastion Connect.app" "Bastion Fernwartung.app"); \
        tool osx-$rid /connect/darwin-$arch/bastion-connect; \
    done; \
    (cd /connect && zip -q9 /tools/connect-win-x64.zip bastion-connect.exe); \
    tool win-x64 /connect/bastion-connect.exe; \
    ls -l /connect /tools

# ---- Laufzeit ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
# Sicherheitsupdates für das Basis-Image, das oft einige Tage hinterherhinkt. Steht hinter COPY, damit Docker den Schritt
# bei jeder neuen Version wiederholt statt ihn aus dem Cache zu nehmen.
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
COPY LICENSE THIRD-PARTY-NOTICES.md ./
COPY --from=agents /packages ./agents
COPY --from=tools /tools ./tools
COPY --from=connect /tools ./tools
COPY --from=connect /connect ./connect

ENV DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080 8443

# Datenverzeichnis (u. a. selbstsigniertes Zertifikat), gehört dem App-Benutzer.
RUN mkdir -p /data && chown $APP_UID /data
VOLUME /data

# Läuft als unprivilegierter Benutzer "app" aus dem Basis-Image.
USER $APP_UID
ENTRYPOINT ["dotnet", "Bastion.Server.dll"]
