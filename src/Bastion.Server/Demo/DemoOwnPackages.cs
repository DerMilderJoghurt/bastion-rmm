using System.Security.Cryptography;
using System.Text;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Packages;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Eigene Pakete der Demo (ab 0.101.0). Die Dateien dazu gibt es nicht, hochladen und herunterladen geht in der Demo ohnehin nicht.</summary>
internal static class DemoOwnPackages
{
    internal const string Publisher = "Beispiel Software GmbH", Clock = "Beispiel Zeiterfassung", ClockNow = "9.3.0", Tested = "26.5.0";
    private const int MB = 1024 * 1024;
    private const string Erp = "beispiel-warenwirtschaft", Time = "beispiel-zeiterfassung", Till = "kassensoftware-probe", Templates = "firmenvorlagen", Scanner = "beispiel-scannertreiber";
    private const string Server = "erp_server", License = "erp_lizenz";

    private sealed record Release(string Version, int Days, bool Released, string Install, params (string Name, int Size)[] Files);

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        Fields(services.GetRequiredService<IDataProtectionProvider>(), db, w);
        var (orders, files) = (services.GetRequiredService<OwnOrders>(), services.GetRequiredService<OwnFiles>());
        var local = (await db.OwnStores.FirstAsync(s => s.Standard)).Id;
        OwnStoreEntity Store(string name, string kind, int days, long? free, StoreSettings settings, StoreSecret secret)
        {
            OwnStoreEntity s = new()
            {
                Id = DemoData.Id("store:" + name), Name = name, Kind = kind, SettingsJson = System.Text.Json.JsonSerializer.Serialize(settings, System.Text.Json.JsonSerializerOptions.Web), Secret = files.Protect(secret),
                TestedUtc = w.Now.AddHours(-days), FreeBytes = free, CreatedUtc = w.Now.AddDays(-days),
            };
            db.OwnStores.Add(s);
            return s;
        }
        var nas = Store("NAS im Büro", StoreKinds.Smb, 30, 2_140L * 1024 * MB, new(Server: "nas.example.com", Share: "pakete", Folder: "bastion", User: "bastion"), new(Password: "demo"));
        Store("S3 beim Anbieter", StoreKinds.S3, 12, null, new(Address: "https://s3.example.com", Share: "bastion-pakete", Region: "eu-central-1", User: "DEMO"), new(Password: "demo"));

        void Package(string slug, string name, string text, string kind, string? installedAs, Guid? customer, string? arch, Guid store, string uninstall, params Release[] versions)
        {
            var id = DemoData.Id("own:" + slug);
            db.OwnPackages.Add(new()
            {
                Id = id, Slug = slug, Name = name, Description = text, InstalledAs = installedAs, CustomerId = customer, Unlisted = slug == Templates, KeepDays = slug == Erp ? 90 : null, KeepVersions = slug == Erp ? 3 : null, CreatedUtc = w.Now.AddDays(-versions.Max(v => v.Days)), CreatedBy = DemoMode.UserName,
                UpdatedUtc = w.Now.AddDays(-versions.Min(v => v.Days)), UpdatedBy = "k.probe",
            });
            foreach (var v in versions)
            {
                OwnVersionEntity version = new()
                {
                    Id = DemoData.Id($"own:{slug}:{v.Version}"), PackageId = id, Version = v.Version, Kind = kind, Mark = InstallerKinds.Find(kind)?.Short, Publisher = Publisher, Signer = v.Released ? Publisher : null, Arch = arch,
                    InstallArgs = orders.Protect(v.Install), UninstallArgs = orders.Protect(uninstall), TimeoutMinutes = 60, CreatedUtc = w.Now.AddDays(-v.Days), CreatedBy = DemoMode.UserName,
                    ReleasedUtc = v.Released ? w.Now.AddDays(-v.Days).AddHours(5) : null, ReleasedBy = v.Released ? "k.probe" : null,
                };
                foreach (var ((file, size), i) in v.Files.Select((f, i) => (f, i)))
                {
                    var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"demo:{slug}:{v.Version}:{file}")));
                    db.OwnFiles.Add(new() { Sha256 = sha, Size = size * 1024L + slug.Length * 37 + i, StoreId = store, CreatedUtc = version.CreatedUtc });
                    version.Files.Add(new() { Position = i, Name = file, Sha256 = sha });
                }
                db.OwnVersions.Add(version);
            }
        }
        const string erp = "/qn /norestart SERVER={{" + Server + "}} LIZENZ={{" + License + "}}";
        Package(Erp, "Beispiel Warenwirtschaft", "Client der Warenwirtschaft. Server und Lizenz kommen aus den Feldern am Kunden.", InstallerKinds.Msi, "Beispiel Warenwirtschaft *", null, "64", local, "/qn /norestart",
            new("26.5.0", 1, false, erp, ("warenwirtschaft-26.5.0.msi", 318_400)), new("26.4.1", 34, true, erp, ("warenwirtschaft-26.4.1.msi", 311_200)), new("26.3.2", 96, true, erp, ("warenwirtschaft-26.3.2.msi", 309_700)));
        Package(Time, Clock, "Stempeluhr am Arbeitsplatz", InstallerKinds.Inno, null, null, "64", local, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            new Release(ClockNow, 6, true, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", ("zeiterfassung-setup-9.3.0.exe", 41_300)), new("9.2.0", 120, true, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", ("zeiterfassung-setup-9.2.0.exe", 40_800)));
        Package(Till, "Kassensoftware Probe", "Nur für die Kasse im Hotel", InstallerKinds.Nsis, null, w.CustomerOf(w.Machine("HL-KASSE-01")).Id, "32", nas.Id, "/S",
            new("14.9.0", 3, true, @"/S /CONFIG=""{{Paketordner}}\kasse.ini""", ("kasse-setup.exe", 188_900), ("kasse.ini", 2)), new("14.8.3", 210, true, @"/S /CONFIG=""{{Paketordner}}\kasse.ini""", ("kasse-setup-14.8.3.exe", 187_100), ("kasse-14.8.3.ini", 2)));
        Package(Templates, "Firmenvorlagen", "Briefpapier, Signatur und Schriften", InstallerKinds.Unknown, null, w.CustomerOf(w.Machine("DO-PC-01")).Id, null, local, "/entfernen",
            new Release("2026.12", 20, true, @"/still /quelle=""{{Paketordner}}""", ("vorlagen.exe", 1_900), ("briefpapier.dotx", 240), ("schriften.zip", 6_100)));
        Package(Scanner, "Beispiel Scannertreiber", "Noch nicht getestet", InstallerKinds.InstallShield, null, null, "64", local, "", new Release("4.1.0", 2, false, "/s /v\"/qn /norestart\"", ("scanner-setup.exe", 96_400)));

        var c = PackageRules.Fresh(OwnPackaging.Manager);
        ConfigPackage Of(string slug, string name) => new(OwnBook.KeyOf(slug), name);
        (c.Id, c.Name, c.Enabled, c.Rules, c.Times, c.Days, c.AtBoot, c.Kiosk, c.KioskRemove, c.Tags, c.CreatedUtc, c.CreatedBy, c.UpdatedUtc, c.UpdatedBy) =
            (DemoData.Id("packages:Firmensoftware"), "Firmensoftware", true, [DemoData.Id("rule:Arbeitsplätze Demo Logistik")], [12 * 60], 31, true, true, false, ["Arbeitsplatz"], w.Now.AddDays(-33), DemoMode.UserName, w.Now.AddDays(-5), "k.probe");
        c.PackagesJson = PackageRules.ToJson([Of(Time, Clock), Of(Erp, "Beispiel Warenwirtschaft"), Of(Templates, "Firmenvorlagen")]);
        db.PackageConfigs.Add(c);
        await db.SaveChangesAsync();
        await orders.LoadAsync(db);
    }

    private static void Fields(IDataProtectionProvider protection, BastionDbContext db, DemoData.World w)
    {
        var category = db.CustomFieldCategories.First(c => c.Name == "Vertrag").Id;
        CustomFieldEntity Add(string tech, string name, string type, int position)
        {
            CustomFieldEntity f = new() { Id = DemoData.Id("field:" + tech), CategoryId = category, TechName = tech, Name = name, Type = type, Targets = ["customer"], InheritTo = ["server", "client"], Position = position, CreatedUtc = w.Now.AddDays(-90) };
            db.CustomFields.Add(f);
            return f;
        }
        var (server, license) = (Add(Server, "Server der Warenwirtschaft", "text", 2), Add(License, "Lizenz der Warenwirtschaft", "password", 3));
        void Set(CustomFieldEntity f, Guid customer, string value) => db.CustomFieldValues.Add(new() { FieldId = f.Id, Scope = "customer", TargetId = customer, Value = value, UpdatedBy = w.Staff[0].Username, UpdatedUtc = w.Now.AddDays(-34) });
        var (logistics, hotel) = (w.CustomerOf(w.Machine("DO-PC-01")).Id, w.CustomerOf(w.Machine("HL-KASSE-01")).Id);
        Set(server, logistics, "erp.logistik.example"); Set(server, hotel, "erp.hotel.example");
        // Beim Hotel fehlt die Lizenz, daran sieht man „Nicht gestartet“.
        Set(license, logistics, protection.CreateProtector(CustomFieldService.PasswordPurpose).Protect("BEISPIEL-0000"));
    }

    /// <summary>Was in den letzten Wochen mit den eigenen Paketen geschehen ist.</summary>
    public static async Task HistoryAsync(BastionDbContext db, DemoData.World w, PackageConfigEntity config)
    {
        PackageJobEntity Add(string machine, bool byConfig, string slug, string name, string action, string state, double hours, string? from, string? to, string occasion = PackageRules.Manual)
        {
            var at = w.Now.AddHours(-hours);
            PackageJobEntity j = new()
            {
                Id = Guid.CreateVersion7(at), AgentId = w.Machine(machine).Id, ConfigId = byConfig ? config.Id : null, By = byConfig ? config.Name : "k.probe", Occasion = byConfig ? "slot" : occasion, Source = OwnPackaging.Manager, PackageId = OwnBook.KeyOf(slug), Name = name,
                Action = action, FromVersion = from, Version = to, State = state, CreatedUtc = at.AddMinutes(-5), StartedUtc = state == PackageJobEntity.Blocked ? null : at.AddMinutes(-4), AtUtc = at, UntilUtc = at.AddHours(6),
            };
            db.PackageJobs.Add(j);
            return j;
        }
        foreach (var (m, i) in w.Machines.Where(m => m is { Windows: true, IsServer: false, Index: var n } && n % 3 == 1 && !m.Has("pos")).Select((m, i) => (m, i)))
            Add(m.Name, w.CustomerOf(m).Name == "Demo Logistik AG", Time, Clock, PackageRules.Upgrade, PackageJobEntity.Ok, 70 + i * 3.4, "9.2.0", ClockNow);
        foreach (var name in new[] { "DO-PC-01", "DO-PC-02", "KS-PC-01" })
        {
            Add(name, true, Templates, "Firmenvorlagen", PackageRules.Install, PackageJobEntity.Ok, 440 + name[^1], null, "2026.12");
            db.OwnInstalls.Add(new() { AgentId = w.Machine(name).Id, PackageId = DemoData.Id("own:" + Templates), Version = "2026.12", AtUtc = w.Now.AddDays(-18) });
        }
        // Der Test ist freiwillig, hier ist er gelaufen.
        var test = Add("DO-PC-03", false, Erp, "Beispiel Warenwirtschaft", PackageRules.Upgrade, PackageJobEntity.Ok, 20, "26.4.1", "26.5.0", PackageRules.Test);
        (await db.OwnVersions.FirstAsync(v => v.Id == DemoData.Id($"own:{Erp}:26.5.0"))).TestJobId = test.Id;

        const string missing = "Das Feld „Lizenz der Warenwirtschaft“ ist nicht ausgefüllt";
        await FailAsync(Add("HL-PC-BÜRO", false, Erp, "Beispiel Warenwirtschaft", PackageRules.Upgrade, PackageJobEntity.Blocked, 28, "26.4.1", "26.4.1"), new(PackageRules.Upgrade, OwnBook.KeyOf(Erp), "Beispiel Warenwirtschaft", OwnPackaging.Manager, false, default, "26.4.1", Message: missing));
        await FailAsync(Add("HAN-PC-04", false, Time, Clock, PackageRules.Upgrade, PackageJobEntity.Failed, 7, "9.2.0", ClockNow), new(PackageRules.Upgrade, OwnBook.KeyOf(Time), Clock, OwnPackaging.Manager, false, default, ClockNow, 5,
            Message: "Das Installationsprogramm hat mit Code 5 beendet.", Log: InstallLog.Pack("""
            [start] zeiterfassung-setup-9.3.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART runAs=System
            Setup version: Inno Setup version 6.5.4
            Windows version: 10.0.26200  (NT platform: Yes)
            User privileges: Administrative
            Dest filename: C:\Program Files\Beispiel\Zeit\zeit.exe
            Existing file is in use by another process (32). Retrying.
            The existing file appears to be in use. Defaulting to Abort for suppressed message box.
            User canceled the installation process.
            Rolling back changes.
            [ende] Exit-Code 5
            """)));
        await db.SaveChangesAsync();

        async Task FailAsync(PackageJobEntity j, InstallReportDto report)
        {
            j.JobId = "demo" + j.Id.ToString("N")[..12];
            (j.Code, j.Message, j.Cause) = (report.Code, report.Message, InstallCauses.Find(OwnPackaging.Manager, report.Code, null, report.Message, report.Log is null ? null : InstallLog.Unpack(report.Log)));
            await InstallErrors.SaveAsync(db, j.AgentId, report with { AtUtc = j.AtUtc, JobId = j.JobId }, w.Now);
        }
    }
}
