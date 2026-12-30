# Verwendete Programme und Bibliotheken

Bastion RMM steht unter der [AGPL-3.0](LICENSE). Die folgenden Teile stammen von anderen und behalten ihre eigene Lizenz.

## Webdienst und Agent (.NET)

| Paket | Lizenz |
|---|---|
| .NET, ASP.NET Core, Entity Framework Core, SignalR, System.Management, System.Security.Cryptography.Pkcs (Microsoft) | MIT |
| Npgsql und Npgsql.EntityFrameworkCore.PostgreSQL | PostgreSQL |
| EFCore.NamingConventions | Apache-2.0 |
| BouncyCastle.Cryptography | MIT |
| QRCoder | MIT |
| Tmds.DBus.Protocol | MIT |
| Lextm.SharpSnmpLib | MIT |
| MaxMind.Db | Apache-2.0 |
| SkiaSharp (enthält Skia) | MIT, Skia BSD-3-Clause |
| SSH.NET | MIT |
| FluentFTP | MIT |
| Microsoft.IdentityModel (OpenID Connect, SAML) | MIT |
| Anthropic (SDK für den KI-Chat) | Apache-2.0 |
| Certes (Let's Encrypt) | MIT |
| DnsClient.NET | Apache-2.0 |
| MailKit und MimeKit (Postfach für Workflows) | MIT |
| Microsoft.Extensions.AI.Abstractions | MIT |
| ITfoxtec.Identity.Saml2 | BSD-3-Clause |
| Novell.Directory.Ldap.NETStandard | MIT |
| SMBLibrary | LGPL-3.0-or-later, Quelltext: [github.com/TalAloni/SMBLibrary](https://github.com/TalAloni/SMBLibrary) |
| Microsoft.Data.Sqlite (enthält SQLite) | MIT, SQLite gemeinfrei |
| SQLitePCLRaw | Apache-2.0 |

## Weboberfläche

| Teil | Lizenz | Text |
|---|---|---|
| noVNC | MPL-2.0 | `src/Bastion.Server/wwwroot/lib/novnc/LICENSE.txt` |
| pako (in noVNC) | MIT, Zlib | `src/Bastion.Server/wwwroot/lib/novnc/vendor/pako/LICENSE` |
| xterm.js | MIT | `src/Bastion.Server/wwwroot/lib/xterm/LICENSE.txt` |
| Leaflet | BSD-2-Clause | `src/Bastion.Server/wwwroot/lib/leaflet/LICENSE.txt` |
| Swagger UI | Apache-2.0 | `src/Bastion.Server/wwwroot/lib/swagger-ui/LICENSE.txt` |
| Karten von [Natural Earth](https://www.naturalearthdata.com/) | gemeinfrei | `src/Bastion.Server/wwwroot/lib/naturalearth/README.txt` |
| Herstellerliste zu MAC-Adressen aus [oui-data](https://github.com/silverwind/oui-data) | BSD-2-Clause | `src/Bastion.Server/Discovery/vendors-LICENSE.txt` |

## Daten zu Schwachstellen

Bastion liefert diese Daten nicht mit, der Server lädt sie im Betrieb direkt bei der Quelle. Es gelten deren Bedingungen.

| Quelle | Anbieter |
|---|---|
| [National Vulnerability Database](https://nvd.nist.gov/) | NIST. Dieses Produkt nutzt Daten der NVD, wird aber nicht von der NVD unterstützt oder zertifiziert. |
| [CVE List](https://github.com/CVEProject/cvelistV5) | CVE Program, [Nutzungsbedingungen](https://www.cve.org/Legal/TermsOfUse) |
| [Known Exploited Vulnerabilities](https://github.com/cisagov/kev-data) | CISA, CC0 |
| [Security Update Guide](https://msrc.microsoft.com/update-guide) | Microsoft |
| [Debian Security Tracker](https://security-tracker.debian.org/) | Debian |
| [Ubuntu OVAL](https://security-metadata.canonical.com/oval/) | Canonical |
| [Alpine secdb](https://secdb.alpinelinux.org/) | Alpine Linux |
| [FreeBSD VuXML](https://vuxml.freebsd.org/) | FreeBSD Project |
| [OSV](https://osv.dev/) für Red Hat, AlmaLinux, Rocky Linux und openSUSE | die jeweilige Distribution |

## Daten für die Weltkarte und den Internetanbieter

Auch diese Daten lädt der Server im Betrieb selbst, sie liegen weder im Repository noch im Image.

| Quelle | Lizenz |
|---|---|
| [IP Geolocation by DB-IP](https://db-ip.com) (City Lite für Orte, ASN Lite für den Internetanbieter) | CC BY 4.0 |
| [GeoNames](https://www.geonames.org/) (Postleitzahlen) | CC BY 4.0 |
| [OpenStreetMap](https://www.openstreetmap.org/copyright), nur wenn die Straßenkarte eingeschaltet ist, der Browser lädt sie dann direkt | ODbL |

## Agent in Go

| Modul | Lizenz |
|---|---|
| github.com/coder/websocket | ISC |
| github.com/creack/pty | MIT |
| github.com/andybalholm/brotli | MIT |
| github.com/gosnmp/gosnmp | BSD-2-Clause |
| github.com/ebitengine/purego (nur macOS) | Apache-2.0 |
| golang.org/x/sys, golang.org/x/crypto/ssh | BSD-3-Clause |
| github.com/pkg/sftp | BSD-2-Clause |
| github.com/kr/fs | BSD-3-Clause |
| golang.org/x/crypto/x509roots/fallback (Liste der Zertifizierungsstellen von Mozilla) | BSD-3-Clause, Liste MPL-2.0 |

## Bastion Connect (Go)

| Modul | Lizenz |
|---|---|
| golang.zx2c4.com/wireguard, golang.zx2c4.com/wireguard/windows, golang.zx2c4.com/wintun | MIT |
| gvisor.dev/gvisor, github.com/google/btree, github.com/ebitengine/purego | Apache-2.0 |
| github.com/Microsoft/go-winio | MIT |
| github.com/coder/websocket | ISC |
| github.com/godbus/dbus | BSD-2-Clause |
| github.com/jezek/xgb | BSD-3-Clause |
| golang.org/x/… | BSD-3-Clause |
| Schrift Inter | OFL-1.1, Text in `src/Bastion.Connect/assets/inter-LICENSE.txt` |

## Beim Bau des Images geladen

Diese Programme liegen nicht im Repository. Das Dockerfile lädt sie von den Herstellern, sie bleiben unverändert und laufen als eigene Programme oder Treiber. Neuere Versionen von PowerShell 7 und ffmpeg holen Server und Agents ab 0.80.0 selbst von dort. Von ffmpeg bleiben nur das Programm, seine Bibliotheken und die Lizenz.

| Programm | Lizenz |
|---|---|
| PowerShell 7 | MIT |
| ffmpeg (Build von BtbN ohne GPL-Teile) | LGPL, Text liegt dem Programm bei |
| Wintun (`wintun.dll`) von WireGuard LLC | [Prebuilt Binaries License](https://github.com/WireGuard/wintun/blob/master/prebuilt-binaries-license.txt), Text liegt Bastion Connect bei |

## Von den Agents geladen

| Programm | Lizenz |
|---|---|
| [RustDesk](https://github.com/rustdesk/rustdesk) | AGPL-3.0 |

RustDesk liegt weder im Repository noch im Image. Ist es in Bastion eingeschaltet, laden die Agents es unverändert vom Hersteller. Es läuft als eigenes Programm. Der [RustDesk-Server](https://github.com/rustdesk/rustdesk-server) aus `rustdesk/docker-compose.yml` steht ebenfalls unter der AGPL-3.0 und kommt als Image des Herstellers.

Die Werkzeuge von Sysinternals und NirSoft im Hintergrundmodus liegen ebenfalls weder im Repository noch im Image. Das Gerät lädt sie vom Hersteller, es gelten dessen Bedingungen. Adressen und Prüfsummen in `src/Bastion.Server/Background/tools.json` stammen aus den Listen [ScoopInstaller/Nirsoft](https://github.com/ScoopInstaller/Nirsoft) (MIT, Copyright (c) 2019-2022 MCOfficer, 2022-2024 Ross Smith II) und [niheaven/scoop-sysinternals](https://github.com/niheaven/scoop-sysinternals) (MIT, Copyright (c) Hsiao-nan Cheung).

## Zusätzliche Erlaubnis für Wintun

Als zusätzliche Erlaubnis nach Abschnitt 7 der AGPL-3.0 darf Bastion Connect zusammen mit der unveränderten `wintun.dll` von WireGuard LLC weitergegeben werden, auch wenn deren Lizenz nicht mit der AGPL vereinbar ist. Für alle übrigen Teile gilt die AGPL-3.0 unverändert.
