using Bastion.Server.Pages.Sites;

namespace Bastion.Tests;

public class OutagePageTests
{
    /// <summary>PostgreSQL nimmt in Abfragen nur UTC an, mit einer anderen Verschiebung kam statt des Ausfallberichts eine Fehlerseite.</summary>
    [Theory]
    [InlineData("Europe/Berlin", 2026, 1, 15, "2026-01-14T23:00:00Z")]
    [InlineData("Europe/Berlin", 2026, 7, 15, "2026-07-14T22:00:00Z")]
    [InlineData("UTC", 2026, 7, 15, "2026-07-15T00:00:00Z")]
    public void Tagesbeginn_ist_UTC(string zone, int year, int month, int day, string expected)
    {
        var start = OutagesModel.Midnight(new DateOnly(year, month, day), TimeZoneInfo.FindSystemTimeZoneById(zone));
        Assert.Equal(TimeSpan.Zero, start.Offset);
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), start);
    }
}
