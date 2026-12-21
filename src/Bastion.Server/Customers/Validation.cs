namespace Bastion.Server.Customers;

public static class Validation
{
    /// <summary>Trimmt Eingaben und kürzt sie auf die Spaltenlänge.</summary>
    public static string Clean(string? value, int max)
    {
        var v = (value ?? "").Trim();
        return v.Length <= max ? v : v[..max];
    }
}
