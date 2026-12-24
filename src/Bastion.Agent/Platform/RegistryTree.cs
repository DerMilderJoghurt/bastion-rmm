using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>Ein Schlüssel der Registrierung mit allem darunter, unverändert als Bytes bzw. Text (für Sicherungen, ab 0.79.0).</summary>
public sealed record RegistryTree(string Name, List<RegistryTree.Entry> Values, List<RegistryTree> Keys)
{
    public sealed record Entry(string Name, RegistryValueKind Kind, string? Text, string[]? Lines, byte[]? Bytes, long Number);

    [SupportedOSPlatform("windows")]
    public static RegistryTree Read(RegistryKey key, string name, int max = 20_000)
    {
        var left = max;
        return Walk(key, name);

        RegistryTree Walk(RegistryKey k, string n)
        {
            if (--left < 0) throw new InvalidOperationException("Der Schlüssel ist zu groß für eine Sicherung.");
            var values = k.GetValueNames().Select(v => Take(k, v)).ToList();
            var keys = new List<RegistryTree>();
            foreach (var sub in k.GetSubKeyNames())
            {
                using var child = k.OpenSubKey(sub) ?? throw new InvalidOperationException($"„{sub}“ lässt sich nicht lesen.");
                keys.Add(Walk(child, sub));
            }
            return new(n, values, keys);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Entry Take(RegistryKey key, string name)
    {
        var kind = key.GetValueKind(name);
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value switch
        {
            string s => new(name, kind, s, null, null, 0),
            string[] l => new(name, kind, null, l, null, 0),
            byte[] b => new(name, kind, null, null, b, 0),
            int i => new(name, kind, null, null, null, i),
            long q => new(name, kind, null, null, null, q),
            _ => new(name, RegistryValueKind.None, null, null, [], 0),
        };
    }

    /// <summary>Schreibt alles in einen vorhandenen Schlüssel. Was dort schon steht und hier fehlt, bleibt.</summary>
    [SupportedOSPlatform("windows")]
    public void Write(RegistryKey target)
    {
        foreach (var v in Values)
        {
            object value = v.Kind switch
            {
                RegistryValueKind.String or RegistryValueKind.ExpandString => v.Text ?? "",
                RegistryValueKind.MultiString => v.Lines ?? [],
                RegistryValueKind.DWord => unchecked((int)v.Number),
                RegistryValueKind.QWord => v.Number,
                _ => v.Bytes ?? [],
            };
            target.SetValue(v.Name, value, v.Kind is RegistryValueKind.Unknown ? RegistryValueKind.Binary : v.Kind);
        }
        foreach (var k in Keys)
        {
            using var child = target.CreateSubKey(k.Name);
            k.Write(child);
        }
    }
}
