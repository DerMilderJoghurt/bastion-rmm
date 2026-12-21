namespace Bastion.Agent.Remote.Video;

/// <summary>Kleine Helfer für H.264-Bitströme (Annex B mit Startcodes 00 00 01 / 00 00 00 01).</summary>
public static class H264
{
    public const int NalIdr = 5;
    public const int NalSps = 7;
    public const int NalPps = 8;

    private static readonly byte[] StartCode = [0, 0, 0, 1];

    /// <summary>NAL-Einheiten eines Annex-B-Stroms: Typ, Beginn (ohne Startcode) und Länge.</summary>
    public static List<(int Type, int Start, int Length)> Nals(ReadOnlySpan<byte> data)
    {
        var result = new List<(int, int, int)>();
        var start = -1;
        var i = 0;
        while (i + 2 < data.Length)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0) Add(result, data, start, TrimZeros(data, start, i));
                i += 3;
                start = i;
                continue;
            }
            i++;
        }
        if (start >= 0 && start < data.Length) Add(result, data, start, data.Length);
        return result;
    }

    private static int TrimZeros(ReadOnlySpan<byte> data, int start, int end)
    {
        while (end > start && data[end - 1] == 0) end--;
        return end;
    }

    private static void Add(List<(int, int, int)> list, ReadOnlySpan<byte> data, int start, int end)
    {
        if (end > start) list.Add((data[start] & 0x1F, start, end - start));
    }

    /// <summary>Wandelt NAL-Einheiten mit Längenpräfix (AVCC, wie in MP4/FLV) nach Annex B.</summary>
    public static byte[] FromAvcc(ReadOnlySpan<byte> data, int lengthSize)
    {
        using var output = new MemoryStream(data.Length + 16);
        var i = 0;
        while (i + lengthSize <= data.Length)
        {
            var len = 0;
            for (var k = 0; k < lengthSize; k++) len = (len << 8) | data[i + k];
            i += lengthSize;
            if (len <= 0 || i + len > data.Length) break;
            output.Write(StartCode);
            output.Write(data.Slice(i, len));
            i += len;
        }
        return output.ToArray();
    }

    /// <summary>SPS und PPS aus einem AVCDecoderConfigurationRecord (avcC) als Annex B, dazu die Längenpräfix-Größe.</summary>
    public static (byte[] ParameterSets, int LengthSize) FromAvcC(ReadOnlySpan<byte> record)
    {
        if (record.Length < 7) throw new InvalidDataException("avcC zu kurz.");
        var lengthSize = (record[4] & 0x03) + 1;
        using var output = new MemoryStream();
        var i = 5;
        for (var group = 0; group < 2 && i < record.Length; group++)
        {
            var count = group == 0 ? record[i] & 0x1F : record[i];
            i++;
            for (var n = 0; n < count && i + 2 <= record.Length; n++)
            {
                var len = (record[i] << 8) | record[i + 1];
                i += 2;
                if (i + len > record.Length) break;
                output.Write(StartCode);
                output.Write(record.Slice(i, len));
                i += len;
            }
        }
        return (output.ToArray(), lengthSize);
    }
}

/// <summary>
/// Sorgt dafür, dass jedes Schlüsselbild SPS und PPS enthält (der Browser braucht sie zum Einrichten des Decoders),
/// und erkennt Schlüsselbilder am Bitstrom.
/// </summary>
public sealed class H264Stream
{
    private byte[] _parameterSets = [];

    public void SetParameterSets(byte[] annexB)
    {
        if (annexB.Length > 0) _parameterSets = annexB;
    }

    public EncodedVideo Process(byte[] annexB)
    {
        var nals = H264.Nals(annexB);
        var key = nals.Exists(n => n.Type == H264.NalIdr);
        var hasSps = nals.Exists(n => n.Type == H264.NalSps);
        if (hasSps)
        {
            using var ps = new MemoryStream();
            foreach (var n in nals)
            {
                if (n.Type is not (H264.NalSps or H264.NalPps)) continue;
                ps.Write([0, 0, 0, 1]);
                ps.Write(annexB, n.Start, n.Length);
            }
            _parameterSets = ps.ToArray();
        }
        else if (key && _parameterSets.Length > 0)
        {
            var combined = new byte[_parameterSets.Length + annexB.Length];
            _parameterSets.CopyTo(combined, 0);
            annexB.CopyTo(combined, _parameterSets.Length);
            annexB = combined;
        }
        return new EncodedVideo(annexB, key);
    }
}
