# syntax=docker/dockerfile:1

# ---- Build (läuft auf der Plattform des Builders, erzeugt Code für die Zielplattform) ----
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
ARG VERSION=0.1.0
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src

COPY Directory.Build.props BastionRmm.slnx ./
COPY src/Bastion.Shared/Bastion.Shared.csproj src/Bastion.Shared/
COPY src/Bastion.Server/Bastion.Server.csproj src/Bastion.Server/
RUN dotnet restore src/Bastion.Server/Bastion.Server.csproj -a $TARGETARCH

COPY src/Bastion.Shared/ src/Bastion.Shared/
COPY src/Bastion.Server/ src/Bastion.Server/
RUN dotnet publish src/Bastion.Server/Bastion.Server.csproj -c Release -a $TARGETARCH \
      --no-restore -o /app -p:Version=$VERSION -p:UseAppHost=false

# ---- Laufzeit ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

ENV DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080 8443

# Datenverzeichnis (u. a. selbstsigniertes Zertifikat), gehört dem App-Benutzer.
RUN mkdir -p /data && chown $APP_UID /data
VOLUME /data

# Läuft als unprivilegierter Benutzer "app" aus dem Basis-Image.
USER $APP_UID
ENTRYPOINT ["dotnet", "Bastion.Server.dll"]
