using System.Text;

namespace Bastion.Shared.Contracts;

/// <summary>Zerlegt Namen im Verzeichnis wie „CN=Muster\, Finn,OU=Büro,DC=firma,DC=example“.</summary>
public static class DistinguishedName
{
    /// <summary>Der Ordner darüber, leer = Wurzel.</summary>
    public static string Parent(string dn)
    {
        for (var i = 0; i < dn.Length; i++)
        {
            if (dn[i] == '\\') i++;
            else if (dn[i] == ',') return dn[(i + 1)..];
        }
        return "";
    }

    public static List<string> Split(string dn)
    {
        var parts = new List<string>();
        for (var from = 0; from < dn.Length;)
        {
            var at = from;
            while (at < dn.Length && dn[at] != ',') at += dn[at] == '\\' ? 2 : 1;
            at = Math.Min(at, dn.Length);
            parts.Add(dn[from..at]);
            from = at + 1;
        }
        return parts;
    }

    /// <summary>Wert eines Teils ohne „CN=“ und ohne Maskierung: „CN=Muster\, Finn“ → „Muster, Finn“.</summary>
    public static string Value(string part)
    {
        var text = part[(part.IndexOf('=') + 1)..];
        if (!text.Contains('\\')) return text;
        var bytes = new List<byte>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 >= text.Length) { bytes.AddRange(Encoding.UTF8.GetBytes(text, i, char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1)); if (char.IsHighSurrogate(text[i])) i++; continue; }
            if (i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2])) { bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16)); i += 2; }
            else bytes.AddRange(Encoding.UTF8.GetBytes(text, ++i, 1));
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>Maskiert einen Namen für „CN=…“. Gegenstück zu <see cref="Value"/>.</summary>
    public static string Escape(string name)
    {
        var text = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (",+\"\\<>;=".Contains(c) || c == '#' && i == 0 || c == ' ' && (i == 0 || i == name.Length - 1)) text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }

    /// <summary>„OU=Büro,OU=Firma,DC=firma,DC=example“ → „firma.example/Firma/Büro“.</summary>
    public static string Path(string dn)
    {
        var parts = Split(dn);
        var domain = string.Join('.', parts.Where(p => p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)).Select(Value));
        return string.Join('/', parts.Where(p => !p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase)).Select(Value).Append(domain).Reverse().Where(p => p.Length > 0));
    }
}
