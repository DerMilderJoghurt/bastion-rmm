namespace Bastion.Server.Vulnerabilities;

/// <summary>Entpackt bzip2 beim Lesen. Ubuntu bietet seine OVAL-Listen nur so an, .NET kennt das Format nicht.</summary>
internal sealed class BZip2Reader(Stream source) : Stream
{
    private readonly byte[] _input = new byte[64 * 1024];
    private int _inputAt, _inputEnd, _bitCount;
    private ulong _bits;

    private int _blockSize;
    private uint[] _tt = [];
    private int _left, _runLeft, _repeat, _last = -1;
    private uint _pos;
    private bool _done;

    private int NextByte()
    {
        if (_inputAt == _inputEnd)
        {
            _inputEnd = source.Read(_input, 0, _input.Length);
            _inputAt = 0;
            if (_inputEnd == 0) return -1;
        }
        return _input[_inputAt++];
    }

    private uint Bits(int count)
    {
        while (_bitCount < count)
        {
            var b = NextByte();
            if (b < 0) throw new InvalidDataException("bzip2: Datei unvollständig");
            _bits = _bits << 8 | (uint)b;
            _bitCount += 8;
        }
        _bitCount -= count;
        return (uint)(_bits >> _bitCount & (1UL << count) - 1);
    }

    private bool Header(bool first)
    {
        _bitCount -= _bitCount % 8;
        if (!first && _bitCount == 0)
        {
            var peek = NextByte();
            if (peek < 0) return false;
            _inputAt--;
        }
        if (Bits(8) != 'B' || Bits(8) != 'Z' || Bits(8) != 'h') throw new InvalidDataException("Keine bzip2-Datei");
        var level = (int)Bits(8) - '0';
        if (level is < 1 or > 9) throw new InvalidDataException("bzip2: unbekannte Blockgröße");
        _blockSize = level * 100_000;
        if (_tt.Length < _blockSize) _tt = new uint[_blockSize];
        return true;
    }

    private bool Block()
    {
        if (_blockSize == 0) Header(first: true);
        while (true)
        {
            var magic = (ulong)Bits(24) << 24 | Bits(24);
            if (magic == 0x314159265359) break;
            if (magic != 0x177245385090) throw new InvalidDataException("bzip2: Block beschädigt");
            Bits(32);
            if (!Header(first: false)) return false;
        }
        Bits(32);
        if (Bits(1) != 0) throw new InvalidDataException("bzip2: veraltetes Format");
        var origin = Bits(24);

        var symbols = new byte[256];
        var used = 0;
        var groups = Bits(16);
        for (var i = 0; i < 16; i++)
        {
            if ((groups >> 15 - i & 1) == 0) continue;
            var part = Bits(16);
            for (var j = 0; j < 16; j++) if ((part >> 15 - j & 1) != 0) symbols[used++] = (byte)(i * 16 + j);
        }
        if (used == 0) throw new InvalidDataException("bzip2: leerer Block");
        var alphabet = used + 2;

        var tables = (int)Bits(3);
        var selectors = new byte[Bits(15)];
        if (tables is < 2 or > 6 || selectors.Length == 0) throw new InvalidDataException("bzip2: Tabellen beschädigt");
        var order = new byte[tables];
        for (var i = 0; i < tables; i++) order[i] = (byte)i;
        for (var i = 0; i < selectors.Length; i++)
        {
            var at = 0;
            while (Bits(1) == 1) if (++at >= tables) throw new InvalidDataException("bzip2: Auswahl beschädigt");
            var value = order[at];
            for (; at > 0; at--) order[at] = order[at - 1];
            order[0] = selectors[i] = value;
        }

        var codes = new Huffman[tables];
        for (var t = 0; t < tables; t++)
        {
            var lengths = new byte[alphabet];
            var length = (int)Bits(5);
            for (var i = 0; i < alphabet; i++)
            {
                while (true)
                {
                    if (length is < 1 or > 20) throw new InvalidDataException("bzip2: Codelänge beschädigt");
                    if (Bits(1) == 0) break;
                    length += Bits(1) == 0 ? 1 : -1;
                }
                lengths[i] = (byte)length;
            }
            codes[t] = new Huffman(lengths);
        }

        var counts = new int[257];
        int count = 0, group = -1, inGroup = 0, run = 0, weight = 1;
        while (true)
        {
            if (inGroup == 0)
            {
                if (++group >= selectors.Length) throw new InvalidDataException("bzip2: Block beschädigt");
                inGroup = 50;
            }
            inGroup--;
            var code = codes[selectors[group]];
            var length = code.Min;
            var value = (int)Bits(length);
            while (value > code.Limit[length])
            {
                if (++length > 20) throw new InvalidDataException("bzip2: Code beschädigt");
                value = value << 1 | (int)Bits(1);
            }
            var index = value - code.Base[length];
            if ((uint)index >= alphabet) throw new InvalidDataException("bzip2: Code beschädigt");
            var symbol = code.Symbols[index];
            if (symbol <= 1)
            {
                run += weight << symbol;
                weight <<= 1;
                if (run > _blockSize) throw new InvalidDataException("bzip2: Block zu groß");
                continue;
            }
            if (run > 0)
            {
                if (count + run > _blockSize) throw new InvalidDataException("bzip2: Block zu groß");
                counts[symbols[0] + 1] += run;
                Array.Fill(_tt, symbols[0], count, run);
                count += run;
                (run, weight) = (0, 1);
            }
            if (symbol == used + 1) break;
            if (count >= _blockSize) throw new InvalidDataException("bzip2: Block zu groß");
            var b = symbols[symbol - 1];
            Buffer.BlockCopy(symbols, 0, symbols, 1, symbol - 1);
            symbols[0] = b;
            counts[b + 1]++;
            _tt[count++] = b;
        }
        if (origin >= count) throw new InvalidDataException("bzip2: Block beschädigt");
        for (var i = 1; i <= 256; i++) counts[i] += counts[i - 1];
        for (var i = 0; i < count; i++)
        {
            var b = (byte)_tt[i];
            _tt[counts[b]++] |= (uint)i << 8;
        }
        _pos = _tt[origin] >> 8;
        (_left, _repeat, _last) = (count, 0, -1);
        return true;
    }

    private sealed class Huffman
    {
        public readonly int[] Limit = new int[22], Base = new int[22], Symbols;
        public readonly int Min;

        public Huffman(byte[] lengths)
        {
            Symbols = new int[lengths.Length];
            Min = lengths.Min();
            int at = 0, code = 0;
            for (var length = 1; length <= 20; length++)
            {
                Base[length] = code - at;
                for (var i = 0; i < lengths.Length; i++) if (lengths[i] == length) { Symbols[at++] = i; code++; }
                Limit[length] = code - 1;
                code <<= 1;
            }
            Limit[21] = int.MaxValue;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var written = 0;
        while (written < count)
        {
            if (_runLeft > 0)
            {
                var n = Math.Min(_runLeft, count - written);
                Array.Fill(buffer, (byte)_last, offset + written, n);
                written += n;
                if ((_runLeft -= n) == 0) (_repeat, _last) = (0, -1);
                continue;
            }
            if (_left == 0)
            {
                if (_done || !Block()) { _done = true; break; }
                continue;
            }
            var entry = _tt[_pos];
            _pos = entry >> 8;
            _left--;
            var value = (byte)entry;
            if (_repeat == 4) { _runLeft = value; if (value == 0) (_repeat, _last) = (0, -1); continue; }
            _repeat = value == _last ? _repeat + 1 : 1;
            _last = value;
            buffer[offset + written++] = value;
        }
        return written;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
