using System.Buffers.Binary;

namespace Nami.Services;

/// <summary>
/// Sub-millisecond header probe for local video files so a new player window can be created directly
/// at the video's exact target dimensions before XAML / SwapChainPanel / libmpv even initialize.
/// Falls back silently (returns false) for streams or exotic containers.
/// </summary>
internal static class MediaProbe
{
    public static bool TryGetVideoSize(string? path, out int width, out int height)
    {
        width = height = 0;
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal)) return false;
        try
        {
            if (!File.Exists(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            return ext switch
            {
                ".mp4" or ".m4v" or ".mov" or ".3gp" => TryReadIsoBmff(fs, out width, out height),
                ".mkv" or ".webm" => TryReadMatroska(fs, out width, out height),
                ".avi" => TryReadAvi(fs, out width, out height),
                _ => false,
            } && width > 0 && height > 0;
        }
        catch
        {
            width = height = 0;
            return false;
        }
    }

    // ---- ISO BMFF (MP4 / MOV / M4V) ----------------------------------------------------

    private static bool TryReadIsoBmff(FileStream fs, out int width, out int height)
    {
        width = height = 0;
        long len = fs.Length;
        Span<byte> hdr = stackalloc byte[16];
        long pos = 0;
        while (pos + 8 <= len)
        {
            fs.Position = pos;
            if (fs.Read(hdr[..8]) < 8) return false;
            long boxSize = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
            uint boxType = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(4, 4));
            int hdrSize = 8;
            if (boxSize == 1)
            {
                if (pos + 16 > len || fs.Read(hdr.Slice(8, 8)) < 8) return false;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(hdr.Slice(8, 8));
                hdrSize = 16;
            }
            else if (boxSize == 0)
            {
                boxSize = len - pos;
            }
            if (boxSize < hdrSize || pos + boxSize > len) return false;

            if (boxType == 0x6D6F6F76) // 'moov'
            {
                long moovPayload = boxSize - hdrSize;
                if (moovPayload is <= 0 or > 32 * 1024 * 1024) return false;
                byte[] moov = new byte[moovPayload];
                fs.ReadExactly(moov);
                return ParseMoov(moov, out width, out height);
            }
            pos += boxSize;
        }
        return false;
    }

    private static bool ParseMoov(ReadOnlySpan<byte> moov, out int width, out int height)
    {
        width = height = 0;
        int i = 0;
        while (TryNextBox(moov, ref i, out uint type, out var body))
        {
            if (type == 0x7472616B && ParseTrak(body, out int w, out int h) && w > 0 && h > 0) // 'trak'
            {
                width = w;
                height = h;
                return true;
            }
        }
        return false;
    }

    private static bool ParseTrak(ReadOnlySpan<byte> trak, out int width, out int height)
    {
        width = height = 0;
        bool isVideo = false;
        int tkhdW = 0, tkhdH = 0;
        bool swapAxes = false;
        int paspH = 1, paspV = 1;

        int i = 0;
        while (TryNextBox(trak, ref i, out uint type, out var body))
        {
            if (type == 0x746B6864 && body.Length >= 84) // 'tkhd'
            {
                byte ver = body[0];
                int matOff = ver == 1 ? 52 : 40;
                int dimOff = ver == 1 ? 88 : 76;
                if (body.Length >= dimOff + 8)
                {
                    int a = BinaryPrimitives.ReadInt32BigEndian(body.Slice(matOff, 4));
                    int b = BinaryPrimitives.ReadInt32BigEndian(body.Slice(matOff + 4, 4));
                    int c = BinaryPrimitives.ReadInt32BigEndian(body.Slice(matOff + 12, 4));
                    int d = BinaryPrimitives.ReadInt32BigEndian(body.Slice(matOff + 16, 4));
                    swapAxes = a == 0 && d == 0 && b != 0 && c != 0;
                    tkhdW = (int)Math.Round(BinaryPrimitives.ReadUInt32BigEndian(body.Slice(dimOff, 4)) / 65536.0);
                    tkhdH = (int)Math.Round(BinaryPrimitives.ReadUInt32BigEndian(body.Slice(dimOff + 4, 4)) / 65536.0);
                }
            }
            else if (type == 0x6D646961) // 'mdia'
            {
                ParseMdia(body, ref isVideo, ref paspH, ref paspV);
            }
        }

        if (!isVideo || tkhdW <= 0 || tkhdH <= 0) return false;
        int dw = paspH > 0 && paspV > 0 && paspH != paspV ? (int)Math.Round((double)tkhdW * paspH / paspV) : tkhdW;
        int dh = tkhdH;
        if (swapAxes) (dw, dh) = (dh, dw);
        width = dw;
        height = dh;
        return true;
    }

    private static void ParseMdia(ReadOnlySpan<byte> mdia, ref bool isVideo, ref int paspH, ref int paspV)
    {
        int i = 0;
        while (TryNextBox(mdia, ref i, out uint type, out var body))
        {
            if (type == 0x68646C72 && body.Length >= 12) // 'hdlr'
            {
                if (BinaryPrimitives.ReadUInt32BigEndian(body.Slice(8, 4)) == 0x76696465) // 'vide'
                    isVideo = true;
            }
            else if (type == 0x6D696E66) // 'minf'
            {
                int j = 0;
                while (TryNextBox(body, ref j, out uint mt, out var mb))
                {
                    if (mt != 0x7374626C) continue; // 'stbl'
                    int k = 0;
                    while (TryNextBox(mb, ref k, out uint st, out var sb))
                    {
                        if (st == 0x73747364 && sb.Length >= 16) // 'stsd'
                            FindPaspInSampleEntry(sb[8..], ref paspH, ref paspV);
                    }
                }
            }
        }
    }

    private static void FindPaspInSampleEntry(ReadOnlySpan<byte> entries, ref int paspH, ref int paspV)
    {
        int i = 0;
        if (!TryNextBox(entries, ref i, out _, out var sample) || sample.Length < 78) return;
        // VisualSampleEntry has 78 bytes of fixed fields before child boxes ('avcC', 'pasp', 'colr'...)
        int j = 78;
        while (TryNextBox(sample, ref j, out uint t, out var b))
        {
            if (t == 0x70617370 && b.Length >= 8) // 'pasp'
            {
                int h = (int)BinaryPrimitives.ReadUInt32BigEndian(b[..4]);
                int v = (int)BinaryPrimitives.ReadUInt32BigEndian(b.Slice(4, 4));
                if (h > 0 && v > 0) { paspH = h; paspV = v; }
                return;
            }
        }
    }

    private static bool TryNextBox(ReadOnlySpan<byte> data, ref int offset, out uint type, out ReadOnlySpan<byte> body)
    {
        type = 0;
        body = default;
        if (offset + 8 > data.Length) return false;
        long size = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
        type = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset + 4, 4));
        int hdr = 8;
        if (size == 1)
        {
            if (offset + 16 > data.Length) return false;
            size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset + 8, 8));
            hdr = 16;
        }
        else if (size == 0)
        {
            size = data.Length - offset;
        }
        if (size < hdr || offset + size > data.Length) return false;
        body = data.Slice(offset + hdr, (int)(size - hdr));
        offset += (int)size;
        return true;
    }

    // ---- Matroska / WebM ---------------------------------------------------------------

    private static bool TryReadMatroska(FileStream fs, out int width, out int height)
    {
        width = height = 0;
        int n = (int)Math.Min(131072, fs.Length);
        if (n < 32) return false;
        byte[] buf = new byte[n];
        fs.ReadExactly(buf);
        if (BinaryPrimitives.ReadUInt32BigEndian(buf) != 0x1A45DFA3) return false; // EBML header

        // Scan for Tracks element (0x1654AE6B) within the initial header region
        ReadOnlySpan<byte> span = buf;
        for (int i = 4; i + 12 < span.Length; i++)
        {
            if (span[i] == 0x16 && span[i + 1] == 0x54 && span[i + 2] == 0xAE && span[i + 3] == 0x6B)
            {
                int p = i + 4;
                if (!TryReadEbmlSize(span, ref p, out long tracksLen)) continue;
                int end = (int)Math.Min(span.Length, p + tracksLen);
                if (ParseMkvTracks(span[p..end], out width, out height)) return true;
            }
        }
        return false;
    }

    private static bool ParseMkvTracks(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        int p = 0;
        while (p < data.Length && TryReadEbmlId(data, ref p, out uint id) && TryReadEbmlSize(data, ref p, out long len))
        {
            int childEnd = (int)Math.Min(data.Length, p + Math.Max(0, len));
            if (id == 0xAE) // TrackEntry
            {
                if (ParseMkvTrackEntry(data[p..childEnd], out width, out height)) return true;
            }
            p = childEnd;
        }
        return false;
    }

    private static bool ParseMkvTrackEntry(ReadOnlySpan<byte> entry, out int width, out int height)
    {
        width = height = 0;
        int pixW = 0, pixH = 0, dispW = 0, dispH = 0, dispUnit = 0;
        int p = 0;
        while (p < entry.Length && TryReadEbmlId(entry, ref p, out uint id) && TryReadEbmlSize(entry, ref p, out long len))
        {
            int childEnd = (int)Math.Min(entry.Length, p + Math.Max(0, len));
            if (id == 0xE0) // Video settings
            {
                int vp = p;
                while (vp < childEnd && TryReadEbmlId(entry, ref vp, out uint vid) && TryReadEbmlSize(entry, ref vp, out long vlen))
                {
                    int vend = (int)Math.Min(childEnd, vp + Math.Max(0, vlen));
                    int val = ReadEbmlUInt(entry[vp..vend]);
                    switch (vid)
                    {
                        case 0xB0: pixW = val; break;
                        case 0xBA: pixH = val; break;
                        case 0x54B0: dispW = val; break;
                        case 0x54BA: dispH = val; break;
                        case 0x54B2: dispUnit = val; break; // 0 = pixels
                    }
                    vp = vend;
                }
            }
            p = childEnd;
        }
        if (pixW <= 0 || pixH <= 0) return false;
        width = dispUnit == 0 && dispW > 0 && dispH > 0 ? dispW : pixW;
        height = dispUnit == 0 && dispW > 0 && dispH > 0 ? dispH : pixH;
        return true;
    }

    private static bool TryReadEbmlId(ReadOnlySpan<byte> s, ref int p, out uint id)
    {
        id = 0;
        if (p >= s.Length) return false;
        byte b = s[p];
        int n = b >= 0x80 ? 1 : b >= 0x40 ? 2 : b >= 0x20 ? 3 : b >= 0x10 ? 4 : 0;
        if (n == 0 || p + n > s.Length) return false;
        for (int i = 0; i < n; i++) id = (id << 8) | s[p + i];
        p += n;
        return true;
    }

    private static bool TryReadEbmlSize(ReadOnlySpan<byte> s, ref int p, out long size)
    {
        size = 0;
        if (p >= s.Length) return false;
        byte b = s[p];
        int n = 0;
        byte mask = 0x80;
        for (int i = 1; i <= 8; i++, mask >>= 1)
        {
            if ((b & mask) != 0) { n = i; break; }
        }
        if (n == 0 || p + n > s.Length) return false;
        long v = b & (mask - 1);
        for (int i = 1; i < n; i++) v = (v << 8) | s[p + i];
        p += n;
        size = v == (1L << (7 * n)) - 1 ? s.Length - p : v;
        return true;
    }

    private static int ReadEbmlUInt(ReadOnlySpan<byte> s)
    {
        long v = 0;
        for (int i = 0; i < Math.Min(4, s.Length); i++) v = (v << 8) | s[i];
        return (int)v;
    }

    // ---- AVI ---------------------------------------------------------------------------

    private static bool TryReadAvi(FileStream fs, out int width, out int height)
    {
        width = height = 0;
        Span<byte> buf = stackalloc byte[88];
        if (fs.Read(buf) < 88) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(buf[..4]) != 0x52494646 || BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(8, 4)) != 0x41564920)
            return false; // "RIFF" ... "AVI "
        // Locate 'avih' chunk inside 'hdrl'
        for (int i = 12; i + 48 <= buf.Length; i += 4)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(i, 4)) == 0x61766968) // 'avih'
            {
                width = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(i + 40, 4));
                height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(i + 44, 4)));
                return width > 0 && height > 0;
            }
        }
        return false;
    }
}
