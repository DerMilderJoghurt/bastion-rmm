using System.Text.Json;

namespace Bastion.Sensors.Hardware;

/// <summary>
/// Geht durch die Seiten einer Karte und sammelt, was über die Hardware dort steht. Die Hersteller setzen den Standard verschieden um, deshalb darf überall
/// etwas fehlen. Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/reader.go.
/// </summary>
internal sealed class RedfishReader(Func<string, CancellationToken, Task<(int Status, JsonElement? Body)>> get)
{
    private const int MostSystems = 4, MostChassis = 8, MostMembers = 200, MostPages = 5, MostSingle = 24;
    /// <summary>So heißen die Protokolle mit den Hardwarefehlern, das beste zuerst.</summary>
    private static readonly string[] Logs = ["IML", "Sel", "SEL", "SystemEventLog", "PlatformLog", "StandardLog", "Log1"];

    private readonly Machine _m = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private string? _expand;

    // ---- Seiten ----

    /// <summary>Eine Seite, undefiniert = gibt es nicht. Ging es nur nicht, steht der Bereich danach unter „nicht lesbar“.</summary>
    private async Task<JsonElement> PageAsync(string? path, string area, CancellationToken ct)
    {
        if (path is null) return default;
        int status;
        try
        {
            (status, var body) = await get(path, ct);
            if (body is { } page) return page;
        }
        catch (Exception ex) when (CardHttp.Broken(ex, ct)) { status = 0; }
        if (status is not (400 or 404 or 405 or 501)) _m.Missed.Add(area);
        return default;
    }

    /// <summary>Alle Einträge einer Liste. Wo die Karte es kann, kommen sie in einem Stück, sonst einzeln.</summary>
    /// <param name="whole">Nur, was am Stück kommt. Einzelne Seiten fragt Bastion dann nicht ab.</param>
    private async Task<List<JsonElement>> MembersAsync(string? path, string area, CancellationToken ct, int most = MostMembers, bool whole = false)
    {
        List<JsonElement> list = [];
        if (path is null) return list;
        JsonElement page = default;
        if (_expand is not null)
            try { page = (await get(path + _expand, ct)).Body ?? default; }
            catch (Exception ex) when (CardHttp.Broken(ex, ct)) { }
        if (page.ValueKind != JsonValueKind.Object) page = await PageAsync(path, area, ct);
        for (var i = 0; page.ValueKind == JsonValueKind.Object && list.Count < most; i++)
        {
            foreach (var member in Entries(page))
            {
                if (list.Count >= most) break;
                var one = member.EnumerateObject().Count() > 1 ? member : whole ? default : await PageAsync(member.Link(), area, ct);
                if (one.ValueKind == JsonValueKind.Object) list.Add(one);
            }
            var next = page.Link("Members@odata.nextLink") ?? page.Str("Members@odata.nextLink") ?? page.Str("@odata.nextLink");
            page = next is null || i + 1 >= MostPages ? default : await PageAsync(RedfishClient.Local(new Uri(next, UriKind.RelativeOrAbsolute)), area, ct);
        }
        return list;
    }

    private static IEnumerable<JsonElement> Entries(JsonElement page)
    {
        var list = page.List("Members").Concat(page.List("Items")).Where(m => m.ValueKind == JsonValueKind.Object).ToList();
        return list.Count > 0 ? list : page.List("links", "Member").Where(m => m.ValueKind == JsonValueKind.Object);
    }

    private async Task<List<JsonElement>> LinkedAsync(IEnumerable<JsonElement> links, string area, CancellationToken ct)
    {
        List<JsonElement> list = [];
        foreach (var link in links.Take(MostMembers))
            if (link.Link() is { } path && _seen.Add(path.TrimEnd('/')) && await PageAsync(path, area, ct) is { ValueKind: JsonValueKind.Object } page) list.Add(page);
        return list;
    }

    // ---- Zustand ----

    /// <summary>null = das Bauteil fehlt oder ist abgeschaltet.</summary>
    private static Level? Health(JsonElement part)
    {
        var status = part.At("Status");
        var level = Rate(status.Str("Health") ?? status.Str("HealthRollup") ?? status.Str("HealthRollUp"));
        return status.Str("State") switch
        {
            "Absent" => null,
            "Disabled" or "Deferring" when level == Level.Ok => null,
            "UnavailableOffline" => Level.Bad,
            "Degraded" when level == Level.Ok => Level.Warn,
            _ => level,
        };
    }

    private static Level Rate(string? health) => health?.ToUpperInvariant() switch { "WARNING" or "DEGRADED" => Level.Warn, "CRITICAL" or "FAILED" => Level.Bad, _ => Level.Ok };
    private static Level Max(Level a, Level b) => a > b ? a : b;

    /// <summary>„PSU“ sagt bei zwei Netzteilen nicht, welches. Namen ohne Nummer bekommen deshalb eine.</summary>
    private static string Numbered(string? name, int index, int count) => name is null ? $"{index + 1}" : count > 1 && !name.Any(char.IsAsciiDigit) ? $"{name} {index + 1}" : name;

    // ---- Alles ----

    public async Task<Machine> ReadAsync(JsonElement root, CancellationToken ct)
    {
        var expand = root.At("ProtocolFeaturesSupported", "ExpandQuery");
        _expand = expand.True("NoLinks") ? "?$expand=.($levels=1)" : expand.True("ExpandAll") ? "?$expand=*($levels=1)" : null;
        var systems = await MembersAsync(root.Link("Systems") ?? "/redfish/v1/Systems", "Server", ct, MostSystems);
        if (systems.Count == 0) throw new CardException(_m.Missed.Count > 0 ? "Die Karte gibt den Zustand des Servers nicht heraus. Darf der Benutzer ihn lesen?" : "Die Karte nennt keinen Server");
        var managers = await MembersAsync(root.Link("Managers") ?? "/redfish/v1/Managers", "Fernwartungskarte", ct, MostSystems);
        Card(root, systems[0], managers.FirstOrDefault());

        List<JsonElement> chassis = [];
        foreach (var system in systems)
        {
            System(system);
            chassis.AddRange(await LinkedAsync(system.List("Links", "Chassis"), "Gehäuse", ct));
            await StorageAsync(system, ct);
            await PiecesAsync(system, "Memory", "MemorySummary", Kinds.Memory, "Arbeitsspeicher", ct);
            await PiecesAsync(system, "Processors", "ProcessorSummary", Kinds.Processor, "Prozessoren", ct);
        }
        if (chassis.Count == 0) chassis = await MembersAsync(root.Link("Chassis") ?? "/redfish/v1/Chassis", "Gehäuse", ct, MostChassis);
        foreach (var one in chassis.Take(MostChassis)) await ChassisAsync(one, ct);
        foreach (var system in systems) Summary(system);
        await LogAsync(systems, managers, ct);
        return _m;
    }

    private void Card(JsonElement root, JsonElement system, JsonElement manager)
    {
        _m.Maker = system.Str("Manufacturer") ?? root.Str("Vendor");
        (_m.Model, _m.Bios, _m.Firmware) = (system.Str("Model"), system.Str("BiosVersion"), manager.Str("FirmwareVersion"));
        _m.Serial = system.Str("SKU") is { } tag && _m.Maker?.StartsWith("Dell", StringComparison.OrdinalIgnoreCase) == true ? tag : system.Str("SerialNumber");
        _m.Clock = manager.Time("DateTime");
        var model = manager.Str("Model") ?? "";
        _m.Card = model.StartsWith("iLO", StringComparison.OrdinalIgnoreCase) || model.StartsWith("iRMC", StringComparison.OrdinalIgnoreCase) || model.Contains("XClarity", StringComparison.OrdinalIgnoreCase) ? model : CardOf(_m.Maker);
        // iLO schreibt den Namen noch einmal in die Version: „iLO 5 v2.78“.
        if (_m.Firmware?.StartsWith(_m.Card, StringComparison.OrdinalIgnoreCase) == true) _m.Firmware = _m.Firmware[_m.Card.Length..].Trim();
    }

    /// <summary>Wie die Karte bei diesem Hersteller heißt.</summary>
    internal static string CardOf(string? maker) => (maker ?? "").ToUpperInvariant() switch
    {
        var m when m.StartsWith("DELL", StringComparison.Ordinal) => "iDRAC",
        var m when m.StartsWith("HP", StringComparison.Ordinal) || m.StartsWith("HEWLETT", StringComparison.Ordinal) => "iLO",
        var m when m.StartsWith("FUJITSU", StringComparison.Ordinal) || m.StartsWith("FSC", StringComparison.Ordinal) => "iRMC",
        var m when m.StartsWith("LENOVO", StringComparison.Ordinal) => "XClarity",
        var m when m.StartsWith("IBM", StringComparison.Ordinal) => "IMM",
        var m when m.StartsWith("CISCO", StringComparison.Ordinal) => "CIMC",
        _ => "BMC",
    };

    private void System(JsonElement system)
    {
        _m.Off |= system.Str("PowerState") is "Off" or "PoweringOff";
        _m.Health = Max(_m.Health, Max(Rate(system.Str("Status", "Health")), Rate(system.Str("Status", "HealthRollup") ?? system.Str("Status", "HealthRollUp"))));
    }

    /// <summary>Sammelmeldungen, wenn kein einzelnes Bauteil auffiel.</summary>
    private void Summary(JsonElement system)
    {
        var hpe = system.At("Oem", "Hpe", "AggregateHealthStatus") is { ValueKind: JsonValueKind.Object } own ? own : system.At("Oem", "Hp", "AggregateHealthStatus");
        void Roll(string kind, string field, string name) => _m.Sum(kind, name, Rate(hpe.Str(field, "Status", "Health")));
        Roll(Kinds.Fan, "Fans", "");
        Roll(Kinds.Power, "PowerSupplies", "");
        Roll(Kinds.Temperature, "Temperatures", "");
        Roll(Kinds.Memory, "Memory", "");
        Roll(Kinds.Processor, "Processors", "");
        Roll(Kinds.Controller, "Storage", "");
        Roll(Kinds.Battery, "SmartStorageBattery", "des RAID-Controllers");
        Roll(Kinds.Other, "BiosOrHardwareHealth", "BIOS oder Hardware");
        Roll(Kinds.Other, "Network", "Netzwerkkarten");
        void Spare(string kind, string field)
        {
            // „NonRedundant“ heißt nur, dass es nie ein zweites gab.
            if (hpe.Str(field) is "FailedRedundant" or "Failed" or "Degraded") _m.Sum(kind, "", Level.Warn, "verloren");
        }
        Spare(Kinds.FanSpare, "FanRedundancy");
        Spare(Kinds.PowerSpare, "PowerSupplyRedundancy");
    }

    // ---- Arbeitsspeicher und Prozessoren ----

    /// <summary>
    /// Die einzelnen Riegel und Prozessoren, wenn die Karte sie am Stück liefert. Sonst wären es bei manchen Servern 48 Seiten, die fragt Bastion nur ab, wenn die
    /// Zusammenfassung fehlt oder etwas meldet.
    /// </summary>
    private async Task PiecesAsync(JsonElement system, string field, string summary, string kind, string area, CancellationToken ct)
    {
        var total = system.At(summary);
        var known = total.Str("Status", "HealthRollup") ?? total.Str("Status", "HealthRollUp") ?? total.Str("Status", "Health");
        var value = kind == Kinds.Memory ? total.Num("TotalSystemMemoryGiB") is { } size ? $"{Text.N(size)} GB" : null : total.Str("Model");
        var fine = known is not null && Rate(known) == Level.Ok;
        var before = _m.Parts.Count;
        if (!fine || _expand is not null)
            foreach (var piece in await MembersAsync(system.Link(field), area, ct, whole: fine))
            {
                if (Health(piece) is not { } level) continue;
                // Leere Steckplätze stehen bei iLO 4 als „NotPresent“ in der Liste.
                if (piece.Str("DIMMStatus") is "NotPresent" or "Unknown" || kind == Kinds.Memory && piece.Num("CapacityMiB") == 0) continue;
                var name = piece.Str("DeviceLocator") ?? piece.Str("SocketLocator") ?? piece.Str("Socket") ?? piece.Str("Name") ?? piece.Str("Id");
                _m.Add(new Part(kind, name ?? "", level, piece.Str("Oem", "Hpe", "DIMMStatus") is "Degraded" or "DegradedError" ? "Fehler gemeldet" : null,
                    kind == Kinds.Memory ? (piece.Num("CapacityMiB") ?? piece.Num("SizeMB")) is { } mib ? $"{Text.N(mib / 1024)} GB" : null : piece.Str("Model"))
                { Note = kind == Kinds.Memory && piece.Str("PartNumber") is { } number ? $"{piece.Str("Manufacturer")} {number}".Trim() : null });
            }
        if (_m.Parts.Count == before && total.ValueKind == JsonValueKind.Object) _m.Add(kind, "", value: value);
        _m.Sum(kind, "", Rate(known));
    }

    // ---- Laufwerke ----

    private async Task StorageAsync(JsonElement system, CancellationToken ct)
    {
        const string area = "Laufwerke";
        var before = _m.Parts.Count;
        var found = await MembersAsync(system.Link("Storage"), area, ct);
        foreach (var storage in found)
        {
            var controllers = storage.List("StorageControllers").Where(c => c.ValueKind == JsonValueKind.Object).ToList();
            if (controllers.Count == 0 && storage.Link("Controllers") is { } more) controllers = await MembersAsync(more, area, ct);
            foreach (var c in controllers)
                if (Health(c) is { } level) _m.Add(new Part(Kinds.Controller, c.Str("Name") ?? c.Str("Model") ?? storage.Str("Name") ?? "", level) { Note = c.Str("Name") is { } name && c.Str("Model") is { } model && model != name ? model : null });
            foreach (var d in await LinkedAsync(storage.List("Drives"), area, ct)) Drive(d);
            foreach (var v in await MembersAsync(storage.Link("Volumes"), area, ct)) if (Volume(v) is { } volume) _m.Add(volume);
            if (Health(storage) is { } all && controllers.Count == 0) _m.Sum(Kinds.Controller, storage.Str("Name") ?? "", all);
        }
        if (found.Count == 0)
            foreach (var simple in await MembersAsync(system.Link("SimpleStorage"), area, ct))
                foreach (var d in simple.List("Devices")) if (Health(d) is { } level) _m.Add(Kinds.Drive, d.Str("Name"), level, null, d.Str("Model"));
        await SmartStorageAsync(system, before, area, ct);
        Drives(before);
    }

    /// <summary>iLO 4 und 5 führen Smart-Array-Controller an eigener Stelle, iLO 5 manche zusätzlich auch wie alle anderen.</summary>
    /// <param name="start">Ab hier stehen in der Liste die Bauteile dieses Servers.</param>
    private async Task SmartStorageAsync(JsonElement system, int start, string area, CancellationToken ct)
    {
        var hpe = system.Link("Oem", "Hpe", "Links", "SmartStorage") ?? system.Link("Oem", "Hp", "Links", "SmartStorage") ?? system.Link("Oem", "Hp", "links", "SmartStorage");
        if (hpe is null) return;
        // Was schon in der Liste steht. Jedes davon passt nur einmal.
        var open = _m.Parts.Skip(start).ToList();
        void Join(Part part, Func<Part, bool> same)
        {
            part = Machine.Tidy(part);
            if (open.Find(p => p.Kind == part.Kind && same(p)) is not { } known) { _m.Add(part); return; }
            open.Remove(known);
            _m.Parts[_m.Parts.IndexOf(known)] = known.Worse(part) with { Serial = known.Serial ?? part.Serial };
        }
        var smart = await PageAsync(hpe, area, ct);
        foreach (var array in await MembersAsync(smart.Link("Links", "ArrayControllers") ?? smart.Link("links", "ArrayControllers"), area, ct))
        {
            var names = new[] { array.Str("Model"), array.Str("Name") }.OfType<string>().Select(Text.Core).ToList();
            if (Health(array) is { } level) Join(new(Kinds.Controller, array.Str("Model") ?? array.Str("Name") ?? "", level, Serial: array.Str("SerialNumber")), p => names.Contains(Text.Core(p.Name)) || p.Note is { } note && names.Contains(Text.Core(note)));
            string? To(string what) => array.Link("Links", what) ?? array.Link("links", what);
            foreach (var d in await MembersAsync(To("PhysicalDrives"), area, ct)) Drive(d);
            // Beide Stellen benennen denselben Verbund nicht immer gleich, dann verraten ihn Art und Größe.
            foreach (var v in await MembersAsync(To("LogicalDrives"), area, ct))
                if (Volume(v) is { } volume)
                    Join(volume, open.Exists(p => p.Kind == Kinds.Volume && Text.Core(p.Name) == Text.Core(volume.Name)) ? p => Text.Core(p.Name) == Text.Core(volume.Name)
                        : p => p.Size is > 0 and var a && volume.Size is { } b && Math.Abs(a - b) < a * .02 && p.Value == volume.Value);
        }
    }

    private void Drive(JsonElement d)
    {
        if (Health(d) is not { } level) return;
        var soon = d.True("FailurePredicted") || d.List("DiskDriveStatusReasons").Any(r => r.ValueKind == JsonValueKind.String && r.GetString()?.Contains("Predictive", StringComparison.OrdinalIgnoreCase) == true);
        var state = soon ? "Ausfall angekündigt" : level == Level.Bad ? "ausgefallen" : null;
        if (soon) level = Max(level, Level.Warn);
        // So stuft HPE den Verschleiß ein.
        var wear = d.Str("Oem", "Hpe", "WearStatus") ?? d.Str("WearStatus");
        var (worn, why) = wear switch
        {
            "SSDWearOut" => (Level.Bad, "verschlissen"), "TwoPercentThreshold" => (Level.Bad, "Restlebensdauer unter 2 %"),
            "FivePercentThreshold" => (Level.Warn, "Restlebensdauer unter 5 %"), "FiftySixDayThreshold" => (Level.Warn, "in weniger als 56 Tagen verschlissen"), _ => (Level.Ok, ""),
        };
        if (worn > level) (level, state) = (worn, why);
        // HPE nennt auch, wie viel verbraucht ist, alle anderen nur, was noch bleibt.
        var (left, used) = (d.Num("PredictedMediaLifeLeftPercent"), d.Num("SSDEnduranceUtilizationPercentage"));
        var life = left is null or 0 && used is { } u ? Math.Max(0, 100 - u) : left;
        if ((d.Str("MediaType") ?? "SSD") != "SSD") life = null;
        var place = d.Str("Location") ?? d.List("Location").FirstOrDefault().Str("Info") ?? d.Str("PhysicalLocation", "PartLocation", "ServiceLabel") ?? d.Str("PhysicalLocation", "Info");
        // „Port=1I:Box=1:Bay=1“
        if (place?.Contains('=') == true) place = place.Replace('=', ' ').Replace(':', ' ');
        var name = d.Str("Location") ?? d.Str("Name") ?? d.Str("Id") ?? "";
        var size = d.Num("CapacityBytes") / 1e9 ?? d.Num("CapacityGB") ?? d.Num("CapacityMiB") * 1.048576 / 1000;
        var part = Machine.Tidy(new(Kinds.Drive, name, level, state, Text.Size(size), d.Str("SerialNumber"))
        {
            Life = life, Doubt = life == 0 && used is null && level == Level.Ok, Unworn = wear == "OK", Place = place == name ? null : place, Note = d.Str("Model") is { } model && model != name ? model : null,
        });
        if (part.Serial is null || _m.Parts.Find(p => p.Kind == Kinds.Drive && p.Serial == part.Serial) is not { } known) { _m.Add(part); return; }
        // Auf dem zweiten Weg steht manchmal, was auf dem ersten fehlt.
        var better = part.Life is not null && (known.Life is null || known.Doubt);
        _m.Parts[_m.Parts.IndexOf(known)] = known.Worse(part) with { Life = better ? part.Life : known.Life, Doubt = better ? part.Doubt : known.Doubt, Unworn = known.Unworn || part.Unworn, Place = known.Place ?? (place == known.Name ? null : place), Note = known.Note ?? part.Note };
    }

    /// <summary>Erst wenn alle Wege gelesen sind, steht fest, wie die Laufwerke heißen und welche Angaben zum Verschleiß stimmen.</summary>
    private void Drives(int start)
    {
        // Manche Karten nennen nur die Bauart, dann unterscheidet sie der Steckplatz.
        var same = _m.Parts.Skip(start).Where(p => p.Kind == Kinds.Drive).GroupBy(p => p.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var number = new Dictionary<string, int>();
        for (var i = start; i < _m.Parts.Count; i++)
        {
            var p = _m.Parts[i];
            if (p.Kind != Kinds.Drive) continue;
            if (same.Contains(p.Name))
            {
                number[p.Name] = number.GetValueOrDefault(p.Name) + 1;
                p = p.Place is { } place ? p with { Name = place, Place = null, Note = p.Name } : p with { Name = $"{p.Name} {number[p.Name]}".Trim() };
            }
            // Nicht jede Karte kennt die Werte jeder SSD, manche melden dann 0 %. Solange sonst nichts dafür spricht, ist das kein Ausfall.
            if (p.Doubt)
                p = p.Unworn ? p with { Life = null, Note = string.Join(" · ", new[] { p.Note, "meldet 0 % Restlebensdauer, gilt laut Karte aber nicht als verschlissen" }.OfType<string>()) }
                    : p.Level > Level.Ok ? p : p with { Life = null, Level = Level.Warn, State = "meldet 0 % Restlebensdauer, sonst in Ordnung" };
            _m.Parts[i] = p;
        }
    }

    private static Part? Volume(JsonElement v)
    {
        if (Health(v) is not { } level) return null;
        var work = v.List("Operations").FirstOrDefault();
        // „RAID1“, „1“ und „RAID 1“ sind dasselbe.
        var raid = v.Str("RAIDType") ?? (v.Str("Raid") is { } r ? $"RAID{r}" : v.Str("VolumeType"));
        if (raid is not null && raid.StartsWith("RAID", StringComparison.OrdinalIgnoreCase) && raid.Length > 4 && char.IsAsciiDigit(raid[4])) raid = $"RAID {raid[4..]}";
        var name = v.Str("LogicalDriveName") ?? v.Str("DisplayName") ?? v.Str("Name") ?? v.Str("Id");
        var size = v.Num("CapacityBytes") / 1e9 ?? v.Num("CapacityMiB") * 1.048576 / 1000;
        var rebuild = work.Str("OperationName") is { } what && (what.Contains("rebuild", StringComparison.OrdinalIgnoreCase) || what.Contains("reconstruct", StringComparison.OrdinalIgnoreCase));
        if (rebuild) level = Max(level, Level.Warn);
        return Machine.Tidy(new(Kinds.Volume, name ?? "", level, rebuild ? work.Num("PercentageComplete") is { } done ? $"wird wiederhergestellt, {Text.N(done)} %" : "wird wiederhergestellt" : level == Level.Warn ? "nicht vollständig" : "ausgefallen",
            string.Join(", ", new[] { raid, Text.Size(size) }.OfType<string>())) { Size = size });
    }

    // ---- Gehäuse ----

    private async Task ChassisAsync(JsonElement chassis, CancellationToken ct)
    {
        var thermal = await PageAsync(chassis.Link("Thermal"), "Temperaturen und Lüfter", ct);
        if (thermal.List("Fans").Any() || thermal.List("Temperatures").Any())
        {
            Fans([.. thermal.List("Fans")]);
            foreach (var t in thermal.List("Temperatures")) Temperature(t, t.Num("ReadingCelsius") ?? t.Num("CurrentReading"));
            Spare(thermal.List("Redundancy").Concat(thermal.List("Fans").SelectMany(f => f.List("Redundancy"))), Kinds.FanSpare);
        }
        else if (chassis.Link("ThermalSubsystem") is { } newer)
        {
            var subsystem = await PageAsync(newer, "Temperaturen und Lüfter", ct);
            Fans(await MembersAsync(subsystem.Link("Fans"), "Lüfter", ct));
            Spare(subsystem.List("FanRedundancy"), Kinds.FanSpare);
            var metrics = await PageAsync(subsystem.Link("ThermalMetrics"), "Temperaturen", ct);
            if (metrics.Num("TemperatureSummaryCelsius", "Intake", "Reading") is { } intake) _m.Inlet ??= intake;
            // Hier fehlt der Zustand. Den hat nur die Seite des einzelnen Fühlers, und die gibt es am Stück nur, wenn die Karte zusammenfassen kann.
            var sensors = _expand is null ? [] : (await MembersAsync(chassis.Link("Sensors"), "Temperaturen", ct)).Where(s => s.Str("ReadingType") == "Temperature").ToList();
            foreach (var t in sensors) Temperature(t, t.Num("Reading"));
            if (sensors.Count == 0) foreach (var t in metrics.List("TemperatureReadingsCelsius")) Temperature(t, t.Num("Reading"));
        }

        var power = await PageAsync(chassis.Link("Power"), "Netzteile", ct);
        if (power.List("PowerSupplies").Any() || power.List("PowerControl").Any())
        {
            _m.Watts ??= power.List("PowerControl").FirstOrDefault().Num("PowerConsumedWatts") is > 0 and var watts ? watts : null;
            Supplies([.. power.List("PowerSupplies")]);
            Spare(power.List("Redundancy").Concat(power.List("PowerSupplies").SelectMany(p => p.List("Redundancy"))), Kinds.PowerSpare);
            foreach (var v in power.List("Voltages")) if (Health(v) is { } level) _m.Add(Kinds.Voltage, v.Str("Name"), level, null, v.Num("ReadingVolts") is { } volts ? $"{Text.N(volts)} V" : null);
        }
        else if (chassis.Link("PowerSubsystem") is { } newer)
        {
            var subsystem = await PageAsync(newer, "Netzteile", ct);
            Supplies(await MembersAsync(subsystem.Link("PowerSupplies"), "Netzteile", ct));
            Spare(subsystem.List("PowerSupplyRedundancy"), Kinds.PowerSpare);
        }
        if (_m.Watts is null && chassis.Link("EnvironmentMetrics") is { } environment && (await PageAsync(environment, "Verbrauch", ct)).Num("PowerWatts", "Reading") is > 0 and var used) _m.Watts = used;
    }

    private void Fans(IReadOnlyList<JsonElement> fans)
    {
        for (var i = 0; i < fans.Count; i++)
        {
            var f = fans[i];
            if (Health(f) is not { } level) continue;
            var percent = f.Num("SpeedPercent", "Reading");
            var (reading, unit) = (percent ?? f.Num("Reading") ?? f.Num("CurrentReading"), percent is not null ? "Percent" : f.Str("ReadingUnits") ?? f.Str("Units"));
            if (unit == "Percent" && reading is { } p) _m.FanPercent = Math.Max(_m.FanPercent ?? 0, p);
            _m.Add(Kinds.Fan, Numbered(f.Str("Name") ?? f.Str("FanName") ?? f.Str("MemberId"), i, fans.Count), level, reading == 0 && level == Level.Bad ? "steht" : null, reading is { } r ? $"{Text.N(r)} {(unit == "Percent" ? "%" : "U/min")}" : null);
        }
    }

    private void Temperature(JsonElement t, double? celsius)
    {
        // Manche Karten melden für einen nicht belegten Fühler 0 Grad.
        if (celsius is not { } c || c == 0 || Health(t) is not { } level) return;
        double? At(string old, string now) => t.Num(old) is > 0 and var limit ? limit : t.Num("Thresholds", now, "Reading") is > 0 and var other ? other : null;
        if (c >= At("UpperThresholdCritical", "UpperCritical")) level = Level.Bad;
        else if (c >= At("UpperThresholdNonCritical", "UpperCaution")) level = Max(level, Level.Warn);
        var name = t.Str("Name") ?? t.Str("DeviceName") ?? t.Str("MemberId") ?? t.Link("DataSourceUri")?.Split('/')[^1] ?? "";
        if (_m.Inlet is null && t.Str("PhysicalContext") == "Intake") _m.Inlet = c;
        _m.Temperature(name, c, level, $"{Text.N(c)} °C, zu heiß");
    }

    private void Supplies(IReadOnlyList<JsonElement> supplies)
    {
        for (var i = 0; i < supplies.Count; i++)
        {
            var p = supplies[i];
            if (Health(p) is not { } level) continue;
            // iLO nennt alle Netzteile gleich, unterscheiden lassen sie sich nur am Einschub.
            var bay = p.Num("Oem", "Hpe", "BayNumber") ?? p.Num("Oem", "Hp", "BayNumber");
            var watts = p.Num("PowerOutputWatts") ?? p.Num("LastPowerOutputWatts") ?? p.Num("PowerInputWatts");
            var dead = level > Level.Ok && p.Num("LineInputVoltage") == 0;
            _m.Add(new Part(Kinds.Power, bay is { } b ? Text.N(b) : Numbered(p.Str("Name") ?? p.Str("MemberId"), i, supplies.Count), level, dead ? "kein Strom" : level == Level.Bad ? "ausgefallen" : null, watts is { } w ? $"{Text.N(w)} W" : null) { Note = p.Str("Model") });
        }
    }

    private void Spare(IEnumerable<JsonElement> groups, string kind)
    {
        foreach (var g in groups) if (g.ValueKind == JsonValueKind.Object && g.At("Status").ValueKind == JsonValueKind.Object && Health(g) is > Level.Ok) { _m.Sum(kind, "", Level.Warn, "verloren"); return; }
    }

    // ---- Protokoll ----

    private async Task LogAsync(List<JsonElement> systems, List<JsonElement> managers, CancellationToken ct)
    {
        const string area = "Protokoll";
        foreach (var owner in systems.Concat(managers))
        {
            if (owner.Link("LogServices") is not { } services) continue;
            var list = Entries(await PageAsync(services, area, ct)).Select(e => (Path: e.Link(), Id: e.Str("Id") ?? e.Link()?.TrimEnd('/').Split('/')[^1])).ToList();
            foreach (var name in Logs)
            {
                if (list.FirstOrDefault(s => s.Id == name).Path is not { } path) continue;
                var service = await PageAsync(path, area, ct);
                if (service.Link("Entries") is not { } entries) continue;
                _m.Clock ??= service.Time("DateTime");
                foreach (var e in await EntriesAsync(entries, area, ct)) Entry(e);
                return;
            }
        }
    }

    /// <summary>Stehen die Einträge nicht gleich in der Liste, reichen die ersten und letzten: Manche Karten beginnen mit dem neuesten, andere mit dem ältesten.</summary>
    private async Task<List<JsonElement>> EntriesAsync(string path, string area, CancellationToken ct)
    {
        JsonElement page = default;
        if (_expand is not null)
            try { page = (await get(path + _expand, ct)).Body ?? default; }
            catch (Exception ex) when (CardHttp.Broken(ex, ct)) { }
        if (page.ValueKind != JsonValueKind.Object) page = await PageAsync(path, area, ct);
        if (page.ValueKind != JsonValueKind.Object) return [];
        var all = Entries(page).ToList();
        if (all.Count > 0 && all[0].EnumerateObject().Count() > 1)
        {
            // Bei mehreren Seiten kann das Neueste auf der letzten stehen.
            for (var i = 1; i < MostPages && (page.Str("Members@odata.nextLink") ?? page.Str("@odata.nextLink")) is { } next; i++)
            {
                page = await PageAsync(RedfishClient.Local(new Uri(next, UriKind.RelativeOrAbsolute)), area, ct);
                all.AddRange(Entries(page));
            }
            return all;
        }
        var some = all.Count <= MostSingle ? all : [.. all.Take(MostSingle / 2), .. all.TakeLast(MostSingle / 2)];
        return await LinkedAsync(some, area, ct);
    }

    private void Entry(JsonElement e)
    {
        var hpe = e.At("Oem", "Hpe") is { ValueKind: JsonValueKind.Object } own ? own : e.At("Oem", "Hp");
        if (Rate(e.Str("Severity") ?? e.Str("MessageSeverity")) == Level.Ok || e.True("Resolved") || hpe.True("Repaired")) return;
        if (e.Time("Created") is not { } at || e.Str("Message") is not { } text) return;
        _m.Log.Add(new(hpe.Time("Updated") is { } again && again > at ? again : at, text.Length > 160 ? text[..160] + "…" : text));
    }
}
