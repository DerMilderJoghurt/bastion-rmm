using System.Globalization;
using System.Text;

namespace Bastion.Server.Snmp;

/// <summary>Was hinter SYNTAX steht oder was ein Modul als eigenen Typ festlegt.</summary>
/// <param name="Base">Grundtyp oder Name des Typs, auf dem dieser aufbaut, zum Beispiel „INTEGER“ oder „DisplayString“.</param>
/// <param name="Names">Aufzählung, bei BITS die Nummern der Bits.</param>
/// <param name="Range">Erlaubte Werte oder Länge, so wie es dasteht.</param>
/// <param name="Hint">DISPLAY-HINT.</param>
public sealed record MibType(string Base, IReadOnlyDictionary<long, string>? Names = null, string? Range = null, string? Hint = null);

public enum MibKind { Group, Scalar, Table, Row, Column, Notification }

/// <param name="Parent">Name, unter dem das Symbol hängt. Leer = <paramref name="Arcs"/> beginnt ganz oben.</param>
public sealed record MibSymbol(string Name, string Parent, IReadOnlyList<uint> Arcs, string Macro, MibType? Type = null, string? Access = null, string? Units = null, string? Description = null,
    IReadOnlyList<string>? Index = null, string? Augments = null, bool SequenceOf = false);

/// <param name="Imports">Je Modul die Namen, die von dort kommen.</param>
public sealed record MibModule(string Name, string Text, IReadOnlyDictionary<string, IReadOnlyList<string>> Imports, IReadOnlyList<MibSymbol> Symbols, IReadOnlyDictionary<string, MibType> Types);

/// <summary>Die Datei ist keine lesbare MIB. Der Text ist für die Oberfläche.</summary>
public sealed class MibException(string message) : Exception(message);

/// <summary>
/// Liest MIB-Dateien nach SMIv1 und SMIv2 (ab 0.70.4). Es wird nur Text zerlegt, nichts daraus ausgeführt. Hersteller halten sich oft nicht genau
/// an die Regeln, deshalb übergeht er, was er nicht versteht, und liest beim nächsten Symbol weiter.
/// </summary>
public static class MibParser
{
    public const int MaxBytes = 5 * 1024 * 1024, MaxSymbols = 50_000, MaxModules = 50;
    private const int MaxDescription = 2000, MaxName = 128;

    /// <summary>Namen, die zur Sprache gehören. Sie kommen aus IMPORTS, haben aber keine Nummer.</summary>
    public static readonly IReadOnlySet<string> Macros = new HashSet<string>(StringComparer.Ordinal)
    {
        "OBJECT-TYPE", "MODULE-IDENTITY", "OBJECT-IDENTITY", "NOTIFICATION-TYPE", "TRAP-TYPE", "OBJECT-GROUP", "NOTIFICATION-GROUP", "MODULE-COMPLIANCE", "AGENT-CAPABILITIES", "TEXTUAL-CONVENTION",
    };

    private enum Token { Name, Number, Text, Sign }
    private readonly record struct Part(Token Kind, string Value, int Start, int End);

    /// <summary>UTF-8, sonst Windows-1252. Nullzeichen lehnt die Datenbank ab.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (ArgumentException) { text = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes); }
        return text.TrimStart('\uFEFF').Replace("\0", "");
    }

    /// <summary>Alle Module einer Datei. Meist ist es genau eines.</summary>
    public static IReadOnlyList<MibModule> Parse(string text, CancellationToken ct = default)
    {
        var parts = Split(text, ct);
        List<MibModule> modules = [];
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i] is not { Kind: Token.Name, Value: "DEFINITIONS" }) continue;
            // Vor DEFINITIONS steht der Name, manchmal noch mit einer Nummer in geschweiften Klammern.
            var name = i - 1;
            if (name >= 0 && parts[name].Value == "}") { while (name >= 0 && parts[name].Value != "{") name--; name--; }
            if (name < 0 || parts[name].Kind != Token.Name) continue;
            var begin = i;
            while (begin < parts.Count && parts[begin].Value != "BEGIN") begin++;
            if (begin == parts.Count) break;
            if (modules.Count == MaxModules) throw new MibException($"Die Datei enthält mehr als {MaxModules} Module.");
            var reader = new Reader(parts, begin + 1, ct);
            var (imports, symbols, types) = reader.Read();
            var end = Math.Min(reader.Position, parts.Count - 1);
            modules.Add(new(Clip(parts[name].Value, MaxName), text[parts[name].Start..parts[end].End], imports, symbols, types));
            i = end;
        }
        if (modules.Count == 0) throw new MibException("Das ist keine MIB-Datei: Der Anfang „… DEFINITIONS ::= BEGIN“ fehlt.");
        return modules;
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private static List<Part> Split(string text, CancellationToken ct)
    {
        List<Part> parts = [];
        var i = 0;
        while (i < text.Length)
        {
            if ((parts.Count & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            var (c, start) = (text[i], i);
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                // Nach den Regeln endet ein Kommentar auch beim nächsten „--“. Trennlinien aus vielen Strichen verstünde man damit aber falsch.
                while (i < text.Length && text[i] is not ('\n' or '\r')) i++;
                continue;
            }
            if (c == '"')
            {
                var close = text.IndexOf('"', i + 1);
                if (close < 0) throw new MibException($"Zeile {Line(text, start)}: Ein Text beginnt mit \" und hört nicht mehr auf.");
                parts.Add(new(Token.Text, text[(i + 1)..close], start, i = close + 1));
            }
            else if (c == '\'')
            {
                var close = text.IndexOf('\'', i + 1);
                i = close < 0 ? i + 1 : Math.Min(close + 2, text.Length);
                parts.Add(new(Token.Sign, "'", start, i));
            }
            else if (char.IsAsciiDigit(c) || c == '-' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                // „3com“ ist nach den Regeln kein Name, kommt aber vor.
                if (i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '_')) { i = NameEnd(text, i); parts.Add(new(Token.Name, text[start..i], start, i)); }
                else parts.Add(new(Token.Number, text[start..i], start, i));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                i = NameEnd(text, i);
                parts.Add(new(Token.Name, text[start..i], start, i));
            }
            else
            {
                i += c == ':' && text.AsSpan(i).StartsWith("::=") ? 3 : c == '.' && text.AsSpan(i).StartsWith("..") ? 2 : 1;
                parts.Add(new(Token.Sign, text[start..i], start, i));
            }
        }
        return parts;
    }

    private static int NameEnd(string text, int i)
    {
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '-' && !(i + 1 < text.Length && text[i + 1] == '-'))) i++;
        return i;
    }

    private static int Line(string text, int at) => text.AsSpan(0, at).Count('\n') + 1;

    private sealed class Reader(List<Part> parts, int position, CancellationToken ct)
    {
        public int Position { get; private set; } = position;
        private bool More => Position < parts.Count;
        private string Now => More ? parts[Position].Value : "";
        private bool IsName => More && parts[Position].Kind == Token.Name;
        private bool Is(string value) => More && parts[Position].Kind != Token.Text && parts[Position].Value == value;
        private string Peek(int ahead) => Position + ahead < parts.Count && parts[Position + ahead].Kind != Token.Text ? parts[Position + ahead].Value : "";
        private bool Take(string value) { if (!Is(value)) return false; Position++; return true; }

        public (IReadOnlyDictionary<string, IReadOnlyList<string>>, IReadOnlyList<MibSymbol>, IReadOnlyDictionary<string, MibType>) Read()
        {
            Dictionary<string, IReadOnlyList<string>> imports = new(StringComparer.Ordinal);
            List<MibSymbol> symbols = [];
            Dictionary<string, MibType> types = new(StringComparer.Ordinal);
            while (More && !Is("END"))
            {
                ct.ThrowIfCancellationRequested();
                if (symbols.Count + types.Count > MaxSymbols) throw new MibException($"Die Datei enthält mehr als {Numbers.De(MaxSymbols)} Symbole.");
                var before = Position;
                if (Take("IMPORTS")) Imports(imports);
                else if (Take("EXPORTS")) Skip(";");
                else if (!IsName) Position++;
                else if (Peek(1) == "MACRO") { while (More && !Is("BEGIN")) Position++; while (More && !Is("END")) Position++; Position++; }
                else if (Peek(1) == "::=")
                {
                    var name = Now;
                    Position += 2;
                    types[Clip(name, MaxName)] = TypeOrConvention();
                }
                else if (Peek(1) == "OBJECT" && Peek(2) == "IDENTIFIER" && Peek(3) == "::=")
                {
                    var name = Now;
                    Position += 4;
                    if (Number() is { } at) symbols.Add(new(Clip(name, MaxName), at.Parent, at.Arcs, ""));
                }
                else if (Macros.Contains(Peek(1))) { if (Macro() is { } symbol) symbols.Add(symbol); }
                else Position++;
                if (Position <= before) Position = before + 1;
            }
            return (imports, symbols, types);
        }

        private void Skip(string until) { while (More && !Is(until)) Position++; Position++; }

        private void Imports(Dictionary<string, IReadOnlyList<string>> imports)
        {
            List<string> names = [];
            while (More && !Is(";") && !Is("END"))
            {
                if (Is("FROM") && Position + 1 < parts.Count)
                {
                    Position++;
                    var module = Clip(Now, MaxName);
                    imports[module] = imports.TryGetValue(module, out var known) ? [.. known, .. names] : [.. names];
                    names.Clear();
                    // Hinter dem Modul kann noch seine Nummer stehen: FROM RFC1155-SMI { 1 3 6 }
                    if (Peek(1) == "{") Skip("}"); else Position++;
                    continue;
                }
                if (IsName) names.Add(Clip(Now, MaxName));
                Position++;
            }
            Position++;
        }

        private MibType TypeOrConvention()
        {
            if (!Take("TEXTUAL-CONVENTION")) return Type();
            string? hint = null;
            while (More && !Is("SYNTAX"))
            {
                // Fehlt SYNTAX, darf der Rest der Datei nicht mit verschwinden.
                if (IsName && (Peek(1) == "::=" || Macros.Contains(Peek(1)))) return new("");
                if (Take("DISPLAY-HINT") && More && parts[Position].Kind == Token.Text) hint = Clip(Now, 100);
                Position++;
            }
            Position++;
            return Type() with { Hint = hint };
        }

        private MibType Type()
        {
            // [APPLICATION 1] IMPLICIT gibt es nur in den Grundmodulen.
            if (Is("[")) Skip("]");
            Take("IMPLICIT");
            if (Is("SEQUENCE") || Is("CHOICE"))
            {
                Position++;
                if (Take("OF")) { var row = Now; Position++; return new(Clip(row, MaxName), Range: "SEQUENCE OF"); }
                if (Is("{")) Braces();
                return new("SEQUENCE");
            }
            if (!IsName) return new("");
            var name = Clip(Now, MaxName);
            Position++;
            if (name == "OCTET" && Take("STRING")) name = "OCTET STRING";
            else if (name == "OBJECT" && Take("IDENTIFIER")) name = "OBJECT IDENTIFIER";
            else if (Is(".") && Position + 1 < parts.Count) { Position++; name = Clip(Now, MaxName); Position++; }
            Dictionary<long, string>? names = null;
            string? range = null;
            if (Is("{"))
            {
                var end = Braces();
                names = [];
                for (var i = end.From; i + 3 < end.To; i++)
                    if (parts[i].Kind == Token.Name && parts[i + 1].Value == "(" && parts[i + 2].Kind == Token.Number && parts[i + 3].Value == ")" && names.Count < 1000
                        && long.TryParse(parts[i + 2].Value, CultureInfo.InvariantCulture, out var n)) names.TryAdd(n, Clip(parts[i].Value, 64));
                if (names.Count == 0) names = null;
            }
            if (Is("("))
            {
                var (from, depth) = (Position, 0);
                do { if (Is("(")) depth++; else if (Is(")")) depth--; Position++; } while (More && depth > 0);
                var text = string.Concat(parts.Skip(from + 1).Take(Position - from - 2).Select(p => p.Value switch { ".." => " bis ", "|" => ", ", "SIZE" => "Länge ", "(" or ")" => "", _ => p.Value }));
                range = Clip(text.Trim(), 100);
            }
            return new(name, names, range);
        }

        /// <summary>Überspringt { … } und nennt, was dazwischen steht.</summary>
        private (int From, int To) Braces()
        {
            var (from, depth) = (Position, 0);
            do { if (Is("{")) depth++; else if (Is("}")) depth--; Position++; } while (More && depth > 0);
            return (from, Position);
        }

        private List<string> Names()
        {
            if (!Is("{")) return [];
            var (from, to) = Braces();
            List<string> names = [];
            for (var i = from; i < to; i++) if (parts[i].Kind == Token.Name && parts[i].Value != "IMPLIED" && names.Count < 50) names.Add((i > 0 && parts[i - 1].Value == "IMPLIED" ? "IMPLIED " : "") + Clip(parts[i].Value, MaxName));
            return names;
        }

        private MibSymbol? Macro()
        {
            var (name, macro) = (Clip(Now, MaxName), Peek(1));
            Position += 2;
            MibType? type = null;
            string? access = null, units = null, description = null, augments = null, enterprise = null;
            List<string>? index = null;
            var sequence = false;
            while (More && !Is("::=") && !Is("END"))
            {
                if (parts[Position].Kind == Token.Text) { Position++; continue; }
                switch (Now)
                {
                    case "SYNTAX" when type is null && macro == "OBJECT-TYPE":
                        Position++;
                        type = Type();
                        sequence = type.Range == "SEQUENCE OF";
                        break;
                    case "ACCESS" or "MAX-ACCESS" when access is null: Position++; access = Clip(Now, 32); Position++; break;
                    case "UNITS": Position++; units = More && parts[Position].Kind == Token.Text ? Clip(Now.Trim(), 64) : null; Position++; break;
                    case "DESCRIPTION" when description is null:
                        Position++;
                        if (More && parts[Position].Kind == Token.Text) { description = Clip(string.Join(' ', Now.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), MaxDescription); Position++; }
                        break;
                    case "INDEX": Position++; index = Names(); break;
                    case "AUGMENTS": Position++; augments = Names().FirstOrDefault(); break;
                    case "ENTERPRISE": Position++; enterprise = Is("{") ? Names().FirstOrDefault() : Clip(Now, MaxName); if (IsName) Position++; break;
                    case "{": Braces(); break;
                    default:
                        // Das nächste Symbol fängt an, ohne dass dieses eine Nummer hatte.
                        if (IsName && Macros.Contains(Peek(1))) return null;
                        Position++;
                        break;
                }
            }
            if (!Take("::=")) return null;
            // SMIv1: Die Nummer einer Meldung zählt unter dem Hersteller, dazwischen steht eine 0.
            if (macro == "TRAP-TYPE")
            {
                if (!uint.TryParse(Now, out var n) || enterprise is null) return null;
                Position++;
                return new(name, enterprise, [0, n], macro, Description: description);
            }
            return Number() is { } at ? new(name, at.Parent, at.Arcs, macro, type, access, units, description, index, augments, sequence) : null;
        }

        /// <summary>{ parent 1 }, { parent name(3) 4 }, { 1 3 6 } oder { iso org(3) dod(6) }.</summary>
        private (string Parent, IReadOnlyList<uint> Arcs)? Number()
        {
            if (!Is("{")) return null;
            var (from, to) = Braces();
            var parent = "";
            List<uint> arcs = [];
            for (var i = from + 1; i < to - 1; i++)
            {
                var p = parts[i];
                if (p.Kind == Token.Number) { if (!uint.TryParse(p.Value, CultureInfo.InvariantCulture, out var n) || arcs.Count > 100) return null; arcs.Add(n); }
                else if (p.Kind == Token.Name && i + 2 < to && parts[i + 1].Value == "(" && uint.TryParse(parts[i + 2].Value, CultureInfo.InvariantCulture, out var n)) { arcs.Add(n); i += 3; }
                else if (p.Kind == Token.Name && arcs.Count == 0) parent = Clip(p.Value, MaxName);
            }
            return parent.Length == 0 && arcs.Count == 0 ? null : (parent, arcs);
        }
    }
}
