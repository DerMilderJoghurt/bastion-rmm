using System.Globalization;
using System.Text;

namespace Bastion.Server.Snmp;

/// <summary>Liest eine SNMP-Meldung (Trap) der Version 1 oder 2c (ab 0.110.0). Die Community darin wird übersprungen und steht nirgends.</summary>
/// <param name="Oid">Art der Meldung, bei Version 1 so umgerechnet, wie es der Standard vorsieht (RFC 3584).</param>
public sealed record SnmpTrapPacket(string Oid, IReadOnlyDictionary<string, string> Values)
{
    private const string TrapOid = "1.3.6.1.6.3.1.1.4.1.0", Standard = "1.3.6.1.6.3.1.1.5.";
    private const int MostValues = 200, LongestText = 2000;

    /// <returns>null = keine lesbare Meldung. Version 3 gehört dazu, ihre Schlüssel kennt der Empfänger nicht.</returns>
    public static SnmpTrapPacket? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            var message = new Reader(data).Inside(0x30);
            var version = message.Integer();
            if (version is not (0 or 1)) return null;
            message.Take(0x04); // Community
            var pdu = new Reader(message.Next(out var tag));
            if (version == 0 && tag == 0xA4)
            {
                var enterprise = Oids(pdu.Take(0x06));
                pdu.Next(out _); // Adresse des Absenders
                var (generic, specific) = (pdu.Integer(), pdu.Integer());
                pdu.Next(out _); // Laufzeit
                return new(generic is >= 0 and < 6 ? Standard + (generic + 1).ToString(CultureInfo.InvariantCulture) : $"{enterprise}.0.{specific}", Variables(pdu.Inside(0x30)));
            }
            if (version != 1 || tag is not (0xA7 or 0xA6)) return null;
            pdu.Next(out _); pdu.Next(out _); pdu.Next(out _); // Nummer und Fehlerfelder
            var values = Variables(pdu.Inside(0x30));
            return values.TryGetValue(TrapOid, out var oid) ? new(oid, values) : null;
        }
        catch (FormatException) { return null; }
    }

    private static Dictionary<string, string> Variables(Reader list)
    {
        Dictionary<string, string> values = [];
        while (!list.End && values.Count < MostValues)
        {
            var pair = list.Inside(0x30);
            var oid = Oids(pair.Take(0x06));
            var value = pair.Next(out var tag);
            values[oid] = Text(tag, value);
        }
        return values;
    }

    private static string Text(byte tag, ReadOnlySpan<byte> value) => tag switch
    {
        0x02 => Signed(value).ToString(CultureInfo.InvariantCulture),
        0x41 or 0x42 or 0x43 or 0x46 => Unsigned(value).ToString(CultureInfo.InvariantCulture),
        0x06 => Oids(value),
        0x40 when value.Length == 4 => string.Join('.', value.ToArray()),
        0x05 => "",
        _ => Words(value),
    };

    /// <summary>Text, sonst Hex. Nullzeichen am Ende gehören nicht dazu.</summary>
    private static string Words(ReadOnlySpan<byte> value)
    {
        var bytes = value.TrimEnd((byte)0);
        // Beim Kürzen kann ein Zeichen halb übrig bleiben, das ist dann kein Zeichen für rohe Bytes.
        var cut = bytes.Length > LongestText;
        if (cut) bytes = bytes[..LongestText];
        var text = Encoding.UTF8.GetString(bytes);
        return text.Any(c => c == '\uFFFD' && !cut || char.IsControl(c) && c is not ('\t' or '\r' or '\n')) ? Convert.ToHexString(bytes) : text;
    }

    private static long Signed(ReadOnlySpan<byte> value)
    {
        if (value.Length is 0 or > 9) throw new FormatException();
        long n = value[0] >= 0x80 ? -1 : 0;
        foreach (var b in value) n = n << 8 | b;
        return n;
    }
    private static ulong Unsigned(ReadOnlySpan<byte> value)
    {
        if (value.Length is 0 or > 9) throw new FormatException();
        ulong n = 0;
        foreach (var b in value) n = n << 8 | b;
        return n;
    }

    private static string Oids(ReadOnlySpan<byte> value)
    {
        if (value.Length is 0 or > 256) throw new FormatException();
        StringBuilder text = new();
        ulong n = 0;
        foreach (var b in value)
        {
            n = n << 7 | (uint)(b & 0x7F);
            if (b >= 0x80) continue;
            if (text.Length == 0) { var first = Math.Min(n / 40, 2); text.Append(CultureInfo.InvariantCulture, $"{first}.{n - first * 40}"); }
            else text.Append(CultureInfo.InvariantCulture, $".{n}");
            n = 0;
        }
        return text.ToString();
    }

    /// <summary>Felder nach BER. Alles Unstimmige endet als <see cref="FormatException"/>.</summary>
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _rest = data;
        public readonly bool End => _rest.IsEmpty;

        public ReadOnlySpan<byte> Next(out byte tag)
        {
            if (_rest.Length < 2) throw new FormatException();
            tag = _rest[0];
            var (length, start) = ((int)_rest[1], 2);
            if (length >= 0x80)
            {
                var digits = length & 0x7F;
                if (digits is 0 or > 3 || _rest.Length < 2 + digits) throw new FormatException();
                length = 0;
                for (; start < 2 + digits; start++) length = length << 8 | _rest[start];
            }
            if (_rest.Length - start < length) throw new FormatException();
            var value = _rest.Slice(start, length);
            _rest = _rest[(start + length)..];
            return value;
        }
        public ReadOnlySpan<byte> Take(byte wanted)
        {
            var value = Next(out var tag);
            return tag == wanted ? value : throw new FormatException();
        }
        public Reader Inside(byte wanted) => new(Take(wanted));
        public long Integer() => Signed(Take(0x02));
    }
}
