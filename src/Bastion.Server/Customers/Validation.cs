namespace Bastion.Server.Customers;

public static class Validation
{
    /// <summary>Trimmt Eingaben und kürzt sie auf die Spaltenlänge.</summary>
    public static string Clean(string? value, int max)
    {
        // Steuerzeichen außer Zeilenumbruch und Tab entfernen.
        var v = value ?? "";
        if (v.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            v = new string(v.Where(c => !char.IsControl(c) || c is '\n' or '\r' or '\t').ToArray());
        v = v.Trim();
        return v.Length <= max ? v : v[..max];
    }
}
