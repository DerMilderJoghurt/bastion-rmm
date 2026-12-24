namespace Bastion.Server.Sensors;

/// <summary>Programmdatei eines Sensors für ein System.</summary>
/// <param name="System">Zum Beispiel „Windows x64“.</param>
public sealed record SensorFile(string Version, string System, long Size, DateTimeOffset PublishedUtc);

/// <param name="Id">Technischer Name.</param>
/// <param name="State">available, planned oder withdrawn.</param>
/// <param name="IntervalSeconds">So oft misst der Sensor, solange nichts anderes eingestellt ist.</param>
/// <param name="Tags">Schilder, zum Beispiel „Samba“.</param>
public sealed record Sensor(string Id, string Name, string Category, string State, int IntervalSeconds, string Description, IReadOnlyList<string> Tags, IReadOnlyList<SensorFile> Files);

/// <summary>
/// Sensoren, aus denen später die Überwachung besteht (ab 0.70.4). Die Seite dafür gibt es schon, der Katalog bleibt leer, bis der erste Sensor
/// fertig ist. Laden und ausführen kann der Agent noch keinen.
/// </summary>
public static class SensorCatalog
{
    public static IReadOnlyList<Sensor> All { get; } = [];
}
