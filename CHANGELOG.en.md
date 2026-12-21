# Changelog

All notable changes to Bastion RMM. Format based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow [SemVer](https://semver.org/).
Deutsche Fassung: [CHANGELOG.md](CHANGELOG.md)

## [0.1.1] - 2026-12-21

### Fixed
- Windows: The service description shows umlauts correctly again ("Agent für Bastion RMM" instead of "Agent fÃ¼r Bastion RMM"). Running the installer again also fixes devices that are already installed.

## [0.1.0] - 2026-12-21

### Added
- First release: server (ASP.NET Core, PostgreSQL) as a Docker image and agent for Windows, Linux and macOS (x64 and ARM64).
- Agents enroll with an enrollment token and appear in the device list with operating system, CPU, memory and online status.
- "Install agent" page with downloads of the agent packages and a ready-made install command for each platform.
- Runs behind a reverse proxy such as Caddy without its own certificate, or with a custom or self-signed certificate.
- Agents can pin the server certificate by its fingerprint.
- Versioned releases with agent packages and checksums, server image with a version tag.
