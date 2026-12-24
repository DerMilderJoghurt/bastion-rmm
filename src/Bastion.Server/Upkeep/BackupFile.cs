using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bastion.Server.Upkeep;

/// <summary>Mit einem Text für die Oberfläche.</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>Der lesbare Kopf einer Sicherung. Mehr als das verrät die Datei ohne Kennwort nicht.</summary>
public sealed record BackupHeader(int Format, string App, string Version, DateTimeOffset CreatedUtc, string Reason, byte[] Salt, int Iterations);

/// <summary>
/// Datei einer Sicherung von Bastion (ab 0.75.0): Kennung, lesbarer Kopf, danach Stücke mit AES-256-GCM. Der Schlüssel entsteht mit PBKDF2 aus dem Kennwort
/// und einem Salz, das es nur einmal gibt. Deshalb genügt als Nonce die Nummer des Stücks. Der Kopf, die Nummer und die Angabe „letztes Stück“ sind in jedes
/// Stück eingerechnet: Vertauschte, fehlende oder abgeschnittene Teile fallen auf.
/// </summary>
public static class BackupFile
{
    public const string Extension = ".bastion-backup", AppName = "Bastion RMM";
    public const int Format = 1, Iterations = 600_000;
    internal const int ChunkSize = 1024 * 1024;
    private const int MaxHeader = 16 * 1024, MaxIterations = 10_000_000, TagSize = 16;
    private static ReadOnlySpan<byte> Magic => "BASTIONBACKUP1\r\n"u8;

    public static byte[] KeyOf(string password, BackupHeader header) => Rfc2898DeriveBytes.Pbkdf2(password.Normalize(NormalizationForm.FormC), header.Salt, header.Iterations, HashAlgorithmName.SHA256, 32);

    public static BackupHeader NewHeader(string version, DateTimeOffset now, string reason) => new(Format, AppName, version, now, reason, RandomNumberGenerator.GetBytes(16), Iterations);

    /// <summary>Beim Schließen gehört das letzte Stück dazu; ohne <see cref="Stream.Dispose()"/> ist die Datei unvollständig und als solche erkennbar.</summary>
    public static Stream Write(Stream file, BackupHeader header, byte[] key)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header, JsonSerializerOptions.Web);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, json.Length);
        file.Write(Magic); file.Write(length); file.Write(json);
        return new GZipStream(new Encrypting(file, key, SHA256.HashData(json)), CompressionLevel.Optimal);
    }

    /// <exception cref="BackupException">Keine Sicherung von Bastion oder eine aus einer neueren Version mit anderem Aufbau.</exception>
    public static BackupHeader ReadHeader(Stream file) => ReadHeader(file, out _);

    private static BackupHeader ReadHeader(Stream file, out byte[] hash)
    {
        try
        {
            Span<byte> start = stackalloc byte[Magic.Length + 4];
            file.ReadExactly(start);
            var length = BinaryPrimitives.ReadInt32LittleEndian(start[Magic.Length..]);
            if (!start[..Magic.Length].SequenceEqual(Magic) || length is < 2 or > MaxHeader) throw new BackupException("Das ist keine Sicherung von Bastion.");
            var json = new byte[length];
            file.ReadExactly(json);
            var header = JsonSerializer.Deserialize<BackupHeader>(json, JsonSerializerOptions.Web);
            if (header is not { Salt.Length: >= 8 } || header.Iterations is < 1 or > MaxIterations) throw new BackupException("Der Kopf der Sicherung ist beschädigt.");
            if (header.Format != Format) throw new BackupException($"Diese Sicherung stammt aus Bastion {header.Version} und hat einen Aufbau, den diese Version nicht kennt.");
            hash = SHA256.HashData(json);
            return header;
        }
        catch (Exception ex) when (ex is EndOfStreamException or JsonException) { throw new BackupException("Das ist keine Sicherung von Bastion."); }
    }

    /// <summary>Öffnet den Inhalt. Ein falsches Kennwort fällt beim ersten Stück auf.</summary>
    public static Stream Read(Stream file, byte[] key)
    {
        ReadHeader(file, out var hash);
        return new Unpacking(new Decrypting(file, key, hash));
    }

    /// <summary>GZip hört am Ende seiner Daten auf zu lesen. Ob danach wirklich das letzte Stück kommt, zeigt erst das Weiterlesen.</summary>
    private sealed class Unpacking(Decrypting content) : OneWay(write: false)
    {
        private readonly GZipStream _zip = new(content, CompressionMode.Decompress);
        public override int Read(Span<byte> buffer)
        {
            var n = _zip.Read(buffer);
            if (n == 0 && buffer.Length > 0) content.CopyTo(Null);
            return n;
        }
        protected override void Dispose(bool disposing) { if (disposing) _zip.Dispose(); base.Dispose(disposing); }
    }

    private static void Fill(Span<byte> nonce, Span<byte> data, byte[] hash, long number, bool last)
    {
        nonce.Clear();
        BinaryPrimitives.WriteInt64LittleEndian(nonce[4..], number);
        hash.CopyTo(data);
        BinaryPrimitives.WriteInt64LittleEndian(data[hash.Length..], number);
        data[^1] = last ? (byte)1 : (byte)0;
    }

    /// <summary>Länge (oberstes Bit = letztes Stück), Inhalt, Prüfwert.</summary>
    private sealed class Encrypting(Stream file, byte[] key, byte[] hash) : OneWay(write: true)
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private readonly byte[] _plain = new byte[ChunkSize], _cipher = new byte[ChunkSize + TagSize];
        private int _used;
        private long _number;
        private bool _closed;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (buffer.Length > 0)
            {
                if (_used == ChunkSize) Flush(last: false);
                var n = Math.Min(buffer.Length, ChunkSize - _used);
                buffer[..n].CopyTo(_plain.AsSpan(_used));
                buffer = buffer[n..];
                _used += n;
            }
        }

        private void Flush(bool last)
        {
            Span<byte> nonce = stackalloc byte[12], data = stackalloc byte[41], length = stackalloc byte[4];
            Fill(nonce, data, hash, _number++, last);
            _aes.Encrypt(nonce, _plain.AsSpan(0, _used), _cipher.AsSpan(0, _used), _cipher.AsSpan(_used, TagSize), data);
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)_used | (last ? 0x8000_0000u : 0));
            file.Write(length);
            file.Write(_cipher, 0, _used + TagSize);
            _used = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed) { _closed = true; Flush(last: true); file.Flush(); _aes.Dispose(); CryptographicOperations.ZeroMemory(_plain); }
            base.Dispose(disposing);
        }
    }

    private sealed class Decrypting(Stream file, byte[] key, byte[] hash) : OneWay(write: false)
    {
        private readonly AesGcm _aes = new(key, TagSize);
        private readonly byte[] _plain = new byte[ChunkSize], _cipher = new byte[ChunkSize + TagSize];
        private int _at, _used;
        private long _number;
        private bool _last;

        public override int Read(Span<byte> buffer)
        {
            while (_at == _used) if (!Next()) return 0;
            var n = Math.Min(buffer.Length, _used - _at);
            _plain.AsSpan(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }

        private bool Next()
        {
            if (_last) return false;
            Span<byte> nonce = stackalloc byte[12], data = stackalloc byte[41], head = stackalloc byte[4];
            try
            {
                file.ReadExactly(head);
                var value = BinaryPrimitives.ReadUInt32LittleEndian(head);
                var (length, last) = ((int)(value & 0x7fff_ffff), (value & 0x8000_0000) != 0);
                if (length > ChunkSize) throw new BackupException("Die Sicherung ist beschädigt.");
                file.ReadExactly(_cipher, 0, length + TagSize);
                Fill(nonce, data, hash, _number, last);
                _aes.Decrypt(nonce, _cipher.AsSpan(0, length), _cipher.AsSpan(length, TagSize), _plain.AsSpan(0, length), data);
                (_at, _used, _last) = (0, length, last);
                _number++;
                if (last && file.ReadByte() >= 0) throw new BackupException("Die Sicherung ist beschädigt.");
                return true;
            }
            catch (EndOfStreamException) { throw new BackupException("Die Sicherung ist unvollständig, ihr Ende fehlt."); }
            catch (AuthenticationTagMismatchException) { throw new BackupException(_number == 0 ? "Das Kennwort stimmt nicht." : "Die Sicherung ist beschädigt."); }
        }

        protected override void Dispose(bool disposing) { if (disposing) _aes.Dispose(); base.Dispose(disposing); }
    }

    private abstract class OneWay(bool write) : Stream
    {
        public override bool CanRead => !write;
        public override bool CanWrite => write;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Einträge im Inhalt einer Sicherung: Name, dann Stücke mit Länge, eine 0 beendet den Eintrag, ein leerer Name den Inhalt. So passt auch, was erst beim Lesen seine Länge zeigt.</summary>
internal sealed class EntryWriter(Stream stream)
{
    private readonly byte[] _buffer = new byte[128 * 1024];

    public async Task<long> AddAsync(string name, Stream content, Action<long>? moved, CancellationToken ct)
    {
        Name(name);
        long total = 0;
        for (int n; (n = await content.ReadAsync(_buffer, ct)) > 0;)
        {
            Number(n);
            stream.Write(_buffer, 0, n);
            total += n;
            moved?.Invoke(n);
        }
        Number(0);
        return total;
    }

    public void Finish() => Name("");
    private void Name(string name) { var bytes = Encoding.UTF8.GetBytes(name); Number(bytes.Length); stream.Write(bytes); }
    private void Number(int n) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, n); stream.Write(b); }
}

internal sealed class EntryReader(Stream stream)
{
    private const int MaxName = 4096, MaxBlock = 1024 * 1024;
    private Content? _open;

    /// <summary>Der nächste Eintrag; null am Ende. Was vom vorigen nicht gelesen wurde, wird übersprungen (und dabei geprüft).</summary>
    public (string Name, Stream Content)? Next()
    {
        _open?.CopyTo(Stream.Null);
        _open = null;
        var length = Number(MaxName);
        if (length == 0)
        {
            // Bis zum Schluss lesen: Erst dann ist sicher, dass die Datei vollständig ist.
            stream.CopyTo(Stream.Null);
            return null;
        }
        var bytes = new byte[length];
        Exactly(bytes);
        _open = new Content(this);
        return (Encoding.UTF8.GetString(bytes), _open);
    }

    private int Number(int max)
    {
        Span<byte> b = stackalloc byte[4];
        Exactly(b);
        return BinaryPrimitives.ReadInt32LittleEndian(b) is var n && n >= 0 && n <= max ? n : throw new BackupException("Die Sicherung ist beschädigt.");
    }

    private void Exactly(Span<byte> buffer)
    {
        try { stream.ReadExactly(buffer); }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException) { throw new BackupException("Die Sicherung ist unvollständig, ihr Ende fehlt."); }
    }

    private sealed class Content(EntryReader owner) : Stream
    {
        private int _left;
        private bool _done;

        public override int Read(Span<byte> buffer)
        {
            if (_done || buffer.Length == 0) return 0;
            if (_left == 0 && (_left = owner.Number(MaxBlock)) == 0) { _done = true; return 0; }
            var n = Math.Min(buffer.Length, _left);
            owner.Exactly(buffer[..n]);
            _left -= n;
            return n;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
