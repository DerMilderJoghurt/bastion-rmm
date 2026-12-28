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
COPY src/Bastion.Sensors.Network/Bastion.Sensors.Network.csproj src/Bastion.Sensors.Network/
COPY src/Bastion.Sensors.Hardware/Bastion.Sensors.Hardware.csproj src/Bastion.Sensors.Hardware/
COPY src/Bastion.Sensors.WatchGuard/Bastion.Sensors.WatchGuard.csproj src/Bastion.Sensors.WatchGuard/
COPY src/Bastion.Server/Bastion.Server.csproj src/Bastion.Server/
RUN dotnet restore src/Bastion.Server/Bastion.Server.csproj -a $TARGETARCH

COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Sensors.Ping/ src/Bastion.Sensors.Ping/
COPY src/Bastion.Sensors.Network/ src/Bastion.Sensors.Network/
COPY src/Bastion.Sensors.Hardware/ src/Bastion.Sensors.Hardware/
COPY src/Bastion.Sensors.WatchGuard/ src/Bastion.Sensors.WatchGuard/
COPY src/Bastion.Server/ src/Bastion.Server/
COPY packaging/ packaging/
COPY src/Bastion.Agent.Go/install.sh src/Bastion.Agent.Go/uninstall.sh src/Bastion.Agent.Go/go.mod src/Bastion.Agent.Go/
# Nur gelesen, nicht gebaut: Daraus entsteht die Liste der Komponenten auf der Seite „Über …“ (About/Components.cs).
COPY src/Bastion.Agent/Bastion.Agent.csproj src/Bastion.Agent/
COPY src/Bastion.Connect/go.mod src/Bastion.Connect/
COPY Dockerfile ./
RUN dotnet publish src/Bastion.Server/Bastion.Server.csproj -c Release -a $TARGETARCH \
      --no-restore -o /app ${VERSION:+-p:Version=$VERSION} -p:UseAppHost=false

# ---- Agent für Windows und der Bildschirmteil für Linux und macOS, beide in .NET (einmal gebaut, für beide Image-Architekturen gleich) ----
# Die Version kommt aus AgentVersion.props, nicht aus VERSION. Ohne Änderung am Agent nimmt Docker diese Stufe aus dem Cache.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS agents
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
RUN apt-get update && apt-get install -y --no-install-recommends zip && rm -rf /var/lib/apt/lists/*
WORKDIR /src

COPY Directory.Build.props AgentVersion.props ./
COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Agent/ src/Bastion.Agent/
# Der Agent trägt die Skripte zum Entfernen für Linux und macOS in sich, deshalb der ganze Ordner.
COPY packaging/ packaging/
RUN set -eu; mkdir -p /packages; \
    for rid in win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64; do \
      out=/out/$rid; \
      dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r $rid -o $out; \
      case $rid in \
        win-*) cp packaging/windows/* $out/ && (cd $out && zip -qr /packages/bastion-agent-$rid.zip .) ;; \
        *)     chmod 0755 $out/bastion-agent && (cd $out && zip -q /packages/bastion-agent-screen-$rid.zip bastion-agent) ;; \
      esac; \
    done; \
    ls -l /packages

# ---- Agent in Go für Linux und macOS, dazu der kleine für OPNsense, NAS, Router und Linux ohne systemd (dieselbe Version aus AgentVersion.props) ----
FROM --platform=$BUILDPLATFORM golang:1.27 AS go-agents
WORKDIR /src/src/Bastion.Agent.Go
COPY src/Bastion.Agent.Go/go.mod src/Bastion.Agent.Go/go.sum ./
RUN go mod download
COPY AgentVersion.props /src/
COPY packaging/ /src/packaging/
COPY src/Bastion.Agent.Go/ ./
RUN ./build.sh "$(sed -n 's:.*<AgentVersion>\(.*\)</AgentVersion>.*:\1:p' /src/AgentVersion.props)" /packages && ls -l /packages

# ---- Zusatzprogramme für Windows-Agents: portable PowerShell 7 (MIT) und ffmpeg (LGPL-Build ohne x264) ----
# Die Agents laden sie selbst bei Microsoft und BtbN (ab 0.80.0). Diese Kopien sind der Ersatzweg für Geräte ohne Internet,
# neuere Versionen holt der Webservice später selbst. Die .source-Datei nennt dieselbe Version beim Herausgeber: Adresse, SHA-256 und Größe.
# Diese Stufe hängt nicht an VERSION, Docker nimmt sie also aus dem Cache, bis sich die Versionen hier ändern.
# ffmpeg kommt aus einem Monatsbuild von BtbN, die bleiben zwei Jahre abrufbar (die Tagesbuilds nur zwei Wochen).
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS tools
ARG PWSH_VERSION=7.6.11
ARG PWSH_SHA256_X64=6be9b24d7675e053209e4c7a388f01524d95c8eb083523b45ee40523d91a463a
ARG PWSH_SHA256_ARM64=ae726960c8259f5423cae95a2043c45550320077f4f24df5d75affc5f4d1e268
ARG FFMPEG_RELEASE=autobuild-2026-11-30-12-45
ARG FFMPEG_BUILD=n8.1.3-1018-g945159fc5b
ARG FFMPEG_VERSION=8.1.3-1018
ARG FFMPEG_BRANCH=8.1
ARG FFMPEG_SHA256_X64=ee25bbe9f737686b2184ff119cada3f3db3371e73d9a5839c63feaee84537d4e
ARG FFMPEG_SHA256_ARM64=dde12c5d3b03a9c1d6aa1084fd792f3071da7009b4b518e51c34e5cddaaee503
RUN apt-get update && apt-get install -y --no-install-recommends zip unzip && rm -rf /var/lib/apt/lists/*
RUN set -eu; mkdir -p /tools /work; cd /work; \
    fetch() { \
      curl -fsSL --retry 3 -o "$1" "$2" || { echo "Nicht abrufbar: $2" >&2; exit 1; }; \
      echo "$3  $1" | sha256sum -c - >/dev/null || { echo "Falsche Prüfsumme: $2" >&2; exit 1; }; \
      echo "$2 $3 $(stat -c %s "$1")" > "$4"; \
    }; \
    for arch in x64 arm64; do \
      case $arch in \
        x64) ff=win64; pwsh_sha=$PWSH_SHA256_X64; ff_sha=$FFMPEG_SHA256_X64 ;; \
        arm64) ff=winarm64; pwsh_sha=$PWSH_SHA256_ARM64; ff_sha=$FFMPEG_SHA256_ARM64 ;; \
      esac; \
      fetch pwsh.zip "https://github.com/PowerShell/PowerShell/releases/download/v$PWSH_VERSION/PowerShell-$PWSH_VERSION-win-$arch.zip" $pwsh_sha /tools/pwsh-win-$arch.source; \
      mv pwsh.zip /tools/pwsh-win-$arch.zip; \
      echo "$PWSH_VERSION" > /tools/pwsh-win-$arch.version; \
      fetch ff.zip "https://github.com/BtbN/FFmpeg-Builds/releases/download/$FFMPEG_RELEASE/ffmpeg-$FFMPEG_BUILD-$ff-lgpl-shared-$FFMPEG_BRANCH.zip" $ff_sha /tools/ffmpeg-win-$arch.source; \
      rm -rf ff pkg; mkdir -p pkg; unzip -q ff.zip -d ff; \
      cp ff/*/bin/ffmpeg.exe ff/*/bin/*.dll ff/*/LICENSE.txt pkg/; \
      (cd pkg && zip -q9 /tools/ffmpeg-win-$arch.zip *); \
      echo "$FFMPEG_VERSION" > /tools/ffmpeg-win-$arch.version; \
      rm -rf ff ff.zip pkg; \
    done; \
    ls -l /tools; cat /tools/*.version /tools/*.source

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
COPY --from=go-agents /packages ./agents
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
