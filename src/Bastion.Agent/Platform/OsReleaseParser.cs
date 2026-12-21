namespace Bastion.Agent.Platform;

/// <summary>Liest das Format von /etc/os-release (SCHLÜSSEL=Wert, Werte optional in Anführungszeichen).</summary>
internal static class OsReleaseParser
{
    public static Dictionary<string, string> Parse(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
                continue;
            var idx = line.IndexOf('=');
            if (idx <= 0)
                continue;
            result[line[..idx]] = line[(idx + 1)..].Trim().Trim('"');
        }
        return result;
    }
}
