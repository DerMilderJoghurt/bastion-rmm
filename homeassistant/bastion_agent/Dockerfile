# Home Assistant baut dieses Image auf dem Gerät selbst. Darin steckt nur, was der Agent zum Starten braucht, er selbst kommt vom Bastion-Server.
FROM ghcr.io/home-assistant/base:3.24-2026.11.1@sha256:5021aac8a4b7f2a1397e23a9749dfe9f736463ffa471df6b200216c68d530fe6

# openssl prüft den Fingerabdruck eines selbst signierten Zertifikats, tzdata gibt den Protokollen die richtige Uhrzeit.
RUN apk add --no-cache openssl tzdata

ARG TARGETARCH
ARG CLI_VERSION=6.1.1

# „ha“ für die Shell in Bastion. Ohne geht es auch, deshalb hält ein gescheiterter Download den Bau nicht auf.
RUN set -eu; \
    case "${TARGETARCH:-$(uname -m)}" in arm64|aarch64) arch=aarch64 ;; *) arch=amd64 ;; esac; \
    if curl -fsSL --retry 3 -o /usr/bin/ha "https://github.com/home-assistant/cli/releases/download/${CLI_VERSION}/ha_${arch}"; \
    then chmod 0755 /usr/bin/ha; else rm -f /usr/bin/ha; echo "Der Befehl ha fehlt, die App läuft auch ohne."; fi

COPY run.sh /run.sh
RUN chmod 0755 /run.sh

# Der Agent sieht selbst nach sich, die Dienstverwaltung des Grundimages bleibt außen vor.
ENTRYPOINT []
CMD ["/run.sh"]

LABEL io.hass.type="app" io.hass.arch="aarch64|amd64"
