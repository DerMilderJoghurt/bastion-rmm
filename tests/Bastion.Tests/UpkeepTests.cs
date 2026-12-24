using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server;
using Bastion.Server.Tls;
using Bastion.Server.Updates;
using Bastion.Server.Upkeep;
using Bastion.Server.Upkeep.Updater;

namespace Bastion.Tests;

/// <summary>Sicherung, Einspielen und Update von Bastion selbst (ab 0.75.0), so weit es ohne Datenbank und Docker geht.</summary>
public class UpkeepTests
{
    private const string Password = "Beispiel-Kennwort-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly BackupManifest Manifest = new("0.75.0", Now, ["1_A", "2_B"], [new("agents", ["id"])], 1, 3, 1, 1, 1);

    /// <summary>Eine kleine Sicherung mit einer Datei, die über mehrere verschlüsselte Stücke reicht.</summary>
    private static async Task<(byte[] File, BackupHeader Header)> SampleAsync(string name = "file/branding/logo.png", int size = 3 * BackupFile.ChunkSize)
    {
        using var file = new MemoryStream();
        // Wenige Runden, sonst dauert jeder Test eine Sekunde.
        var header = BackupFile.NewHeader("0.75.0", Now, BackupReasons.Manual) with { Iterations = 1000 };
        await using (var content = BackupFile.Write(file, header, BackupFile.KeyOf(Password, header)))
        {
            var entries = new EntryWriter(content);
            await entries.AddAsync("manifest.json", new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Manifest, JsonSerializerOptions.Web)), null, default);
            await entries.AddAsync(name, new MemoryStream(Noise(size)), null, default);
            entries.Finish();
        }
        return (file.ToArray(), header);
    }

    /// <summary>Lässt sich nicht zusammenpacken, sonst wäre die Probe nur ein Stück lang.</summary>
    private static byte[] Noise(int size) { var bytes = new byte[size]; new Random(7).NextBytes(bytes); return bytes; }

    private static BackupManifest Verify(byte[] file, string password = Password, params string[] known)
    {
        using var stream = new MemoryStream(file);
        var header = BackupFile.ReadHeader(stream);
        stream.Position = 0;
        return BackupContent.Verify(stream, BackupFile.KeyOf(password, header), known.Length > 0 ? known : ["1_A", "2_B", "3_C"], null, default);
    }

    [Fact]
    public async Task Backup_reads_back()
    {
        var (file, _) = await SampleAsync();
        Assert.Equal("0.75.0", BackupFile.ReadHeader(new MemoryStream(file)).Version);
        Assert.Equal(["1_A", "2_B"], Verify(file).Migrations);
        Assert.DoesNotContain("branding/logo.png", Encoding.Latin1.GetString(file));
    }

    [Fact]
    public async Task Backup_needs_its_password()
    {
        var (file, _) = await SampleAsync(size: 100);
        Assert.Equal("Das Kennwort stimmt nicht.", Assert.Throws<BackupException>(() => Verify(file, "Beispiel-Kennwort-2")).Message);
    }

    [Fact]
    public async Task Damaged_backups_never_pass()
    {
        var (file, _) = await SampleAsync();
        // Abgeschnitten: mitten in einem Stück, genau vor dem letzten und ganz kurz.
        foreach (var length in new[] { file.Length - 1, file.Length / 2, file.Length - 200, 200 }) Assert.Throws<BackupException>(() => Verify(file[..length]));
        // Ein einziges gekipptes Bit, auch im lesbaren Kopf.
        foreach (var at in new[] { 60, file.Length / 3, file.Length - 5 })
        {
            var broken = file.ToArray();
            broken[at] ^= 1;
            Assert.Throws<BackupException>(() => Verify(broken));
        }
        // Etwas angehängt.
        Assert.Throws<BackupException>(() => Verify([.. file, 1, 2, 3]));
    }

    [Fact]
    public async Task Parts_of_a_backup_cannot_be_swapped()
    {
        var (file, _) = await SampleAsync();
        // Die ersten beiden vollen Stücke tauschen: Jedes für sich ist echt, nur die Reihenfolge nicht.
        var part = 4 + BackupFile.ChunkSize + 16;
        var start = 16 + 4 + BitConverter.ToInt32(file, 16);
        Assert.Equal(BackupFile.ChunkSize, BitConverter.ToInt32(file, start));
        var moved = file.ToArray();
        file.AsSpan(start, part).CopyTo(moved.AsSpan(start + part));
        file.AsSpan(start + part, part).CopyTo(moved.AsSpan(start));
        Assert.Throws<BackupException>(() => Verify(moved));
    }

    [Fact]
    public void Other_files_are_no_backup()
    {
        Assert.Equal("Das ist keine Sicherung von Bastion.", Assert.Throws<BackupException>(() => BackupFile.ReadHeader(new MemoryStream(Noise(5000)))).Message);
        Assert.Throws<BackupException>(() => BackupFile.ReadHeader(new MemoryStream([])));
    }

    [Fact]
    public async Task Newer_backups_are_refused()
    {
        var (file, _) = await SampleAsync(size: 10);
        Assert.StartsWith("Die Sicherung stammt aus Bastion 0.75.0", Assert.Throws<BackupException>(() => Verify(file, Password, "1_A")).Message);
    }

    [Theory]
    [InlineData("../passwd"), InlineData("a/../../b"), InlineData("/etc/passwd"), InlineData("a//b"), InlineData("a\\b"), InlineData(""), InlineData("backups/x"), InlineData("restore/pending.json"), InlineData("updater/swap.json"), InlineData("a/\0")]
    public async Task Files_never_leave_their_folder(string name)
    {
        Assert.Throws<BackupException>(() => BackupContent.Target("/data", name));
        var (file, _) = await SampleAsync("file/" + name, 10);
        Assert.Throws<BackupException>(() => Verify(file));
    }

    [Fact]
    public void Files_keep_their_place() => Assert.Equal(Path.Combine("/data", "keys", "backups", "a.xml"), BackupContent.Target("/data", "keys/backups/a.xml"));

    [Theory]
    [InlineData(false), InlineData(true)]
    public void Files_are_swapped_even_after_a_crash(bool interrupted)
    {
        var root = Directory.CreateTempSubdirectory("bastion-swap-").FullName;
        try
        {
            var folders = new UpkeepFolders(new TlsOptions { DataDirectory = root });
            void Put(string folder, string name, string text) { var path = Path.Combine(folder, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
            Put(root, "keys/old.xml", "alt"); Put(root, "ca.pem", "alt"); Put(root, "backups/x.bastion-backup", "bleibt");
            Put(folders.NewFiles, "keys/new.xml", "neu"); Put(folders.NewFiles, "ca.pem", "neu");
            if (interrupted)
            {
                // Beim ersten Mal war schon alles Alte weg und eine neue Datei da, dann fiel der Strom aus.
                Put(folders.OldFiles, "keys/old.xml", "alt");
                Directory.Delete(Path.Combine(root, "keys"), true);
                File.Move(Path.Combine(folders.NewFiles, "ca.pem"), Path.Combine(root, "ca.pem"), true);
                File.WriteAllText(folders.Swapped, "");
            }
            StartupRestore.Swap(folders);
            StartupRestore.Swap(folders);
            Assert.Equal("neu", File.ReadAllText(Path.Combine(root, "ca.pem")));
            Assert.Equal(["new.xml"], Directory.GetFiles(Path.Combine(root, "keys")).Select(Path.GetFileName));
            Assert.True(File.Exists(Path.Combine(root, "backups/x.bastion-backup")));
            Assert.Empty(Directory.GetFileSystemEntries(folders.Restore));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void New_container_is_like_the_old_one()
    {
        var old = JsonNode.Parse("""
            { "Id": "abcdef0123456789", "Config": { "Image": "bastion:alt", "Hostname": "abcdef012345", "User": "1654", "Cmd": ["alt"], "Env": ["PATH=/bin", "DOTNET=alt", "ConnectionStrings__Default=x"],
                "Labels": { "org.opencontainers.image.version": "0.74.0", "com.docker.compose.project": "bastion", "com.docker.compose.image": "sha256:alt", "eigenes": "ja" } },
              "HostConfig": { "NetworkMode": "bastion_default", "Binds": ["/srv/certs:/certs:ro"], "RestartPolicy": { "Name": "unless-stopped" }, "GroupAdd": ["999"] },
              "Mounts": [{ "Type": "volume", "Name": "daten", "Destination": "/data" }, { "Type": "bind", "Source": "/srv/certs", "Destination": "/certs" }],
              "NetworkSettings": { "Networks": { "lan": { "IPAMConfig": { "IPv4Address": "192.0.2.10" }, "Aliases": ["rmm"], "IPAddress": "192.0.2.10" }, "bastion_default": { "Aliases": ["server", "abcdef012345"], "NetworkID": "n" } } } }
            """)!;
        var image = JsonNode.Parse("""{ "User": "1654", "Cmd": ["alt"], "Env": ["PATH=/bin", "DOTNET=alt"], "Labels": { "org.opencontainers.image.version": "0.74.0" } }""");
        var (create, more) = ContainerCopy.Of(old, image, "bastion:neu", "sha256:neu");

        Assert.Equal("bastion:neu", create["Image"]!.ToString());
        Assert.Null(create["Cmd"]);
        Assert.Null(create["User"]);
        Assert.Null(create["Hostname"]);
        Assert.Equal(["ConnectionStrings__Default=x"], create["Env"]!.AsArray().Select(e => e!.ToString()));
        Assert.Equal(["com.docker.compose.image=sha256:neu", "com.docker.compose.project=bastion", "eigenes=ja"], create["Labels"]!.AsObject().Select(l => $"{l.Key}={l.Value}").Order(StringComparer.Ordinal));
        Assert.Equal(["/srv/certs:/certs:ro", "daten:/data"], create["HostConfig"]!["Binds"]!.AsArray().Select(b => b!.ToString()));
        Assert.Equal("999", create["HostConfig"]!["GroupAdd"]![0]!.ToString());
        var first = Assert.Single(create["NetworkingConfig"]!["EndpointsConfig"]!.AsObject());
        Assert.Equal("bastion_default", first.Key);
        Assert.Equal(["server"], first.Value!["Aliases"]!.AsArray().Select(a => a!.ToString()));
        var second = Assert.Single(more);
        Assert.Equal(("lan", "192.0.2.10"), (second.Network, second.Endpoint["IPAMConfig"]!["IPv4Address"]!.ToString()));
        Assert.Null(second.Endpoint["IPAddress"]);
    }

    [Theory]
    [InlineData("ghcr.io/beispiel/bastion:latest", "ghcr.io/beispiel/bastion", "latest"), InlineData("localhost:5000/bastion", "localhost:5000/bastion", null)]
    [InlineData("localhost:5000/bastion:1", "localhost:5000/bastion", "1"), InlineData("bastion@sha256:abc", "bastion", null), InlineData("bastion:1@sha256:abc", "bastion", "1")]
    public void Image_names(string image, string repository, string? tag) => Assert.Equal((repository, tag), UpdateService.Split(image));

    [Theory]
    [InlineData("0.75.0", true), InlineData("1.2.3", true), InlineData("latest", false), InlineData("1.2", false), InlineData("1.2.3/../x", false), InlineData("1.2.3\n", false), InlineData("", false), InlineData(null, false)]
    public void Only_versions_are_installed(string? version, bool ok) => Assert.Equal(ok, UpdaterFiles.IsVersion(version));

    [Fact]
    public void Never_back_to_an_older_version()
    {
        Assert.False(UpdateService.IsNewer(AppInfo.Version));
        Assert.False(UpdateService.IsNewer("0.1.0"));
        Assert.True(UpdateService.IsNewer("999.0.0"));
    }

    [Fact]
    public void Newest_release_counts_by_number_not_by_order()
    {
        AgentSource.GitHubRelease R(string tag, bool draft = false, bool pre = false) => new(tag, draft, pre, []);
        Assert.Equal("0.100.0", UpdateChecks.Newest([R("v0.9.0"), R("agent-v2.0.0"), R("v0.100.0"), R("v0.99.9"), R("v3.0.0", draft: true), R("v2.0.0", pre: true)]));
        Assert.Null(UpdateChecks.Newest([R("agent-v2.0.0")]));
    }

    [Fact]
    public void Postgres_stays_on_its_major_version()
    {
        var json = JsonNode.Parse("""[{ "major": "18", "latestMinor": "2", "eolDate": "2030-11-14" }, { "major": "17", "latestMinor": "8", "eolDate": "2029-11-08" }]""");
        Assert.Equal(("17.8", new DateOnly(2029, 11, 8)), UpdateChecks.Postgres(json, "17.4"));
        Assert.Null(UpdateChecks.Postgres(json, "12.1"));
        Assert.Null(UpdateChecks.Postgres(null, "17.4"));
    }
}
