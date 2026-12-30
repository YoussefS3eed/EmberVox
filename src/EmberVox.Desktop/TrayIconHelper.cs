using System.Buffers.Binary;
using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Platform;

namespace EmberVox.Desktop;

internal static class TrayIconHelper
{
    public static WindowIcon CreateEmberWindowIcon()
    {
        try
        {
            var uri = new Uri("avares://EmberVox.Desktop/Assets/embervox.ico");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                return new WindowIcon(stream);
            }
        }
        catch { /* fall back to generated icon */ }

        try
        {
            var localPath = Path.Combine(AppContext.BaseDirectory, "Assets", "embervox.ico");
            if (File.Exists(localPath))
                return new WindowIcon(localPath);
        }
        catch { /* fall back */ }

        var png = BuildEmberBadgePng(32);
        using var icoStream = new MemoryStream();
        using (var bw = new BinaryWriter(icoStream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)1);
            bw.Write((byte)32);
            bw.Write((byte)32);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)png.Length);
            bw.Write((uint)22);
            bw.Write(png);
        }

        icoStream.Position = 0;
        return new WindowIcon(icoStream);
    }

    private static byte[] BuildEmberBadgePng(int size)
    {
        var raw = new byte[size * (1 + size * 4)];
        float cx = (size - 1) / 2f;
        float cy = (size - 1) / 2f;

        for (int y = 0; y < size; y++)
        {
            int rowStart = y * (1 + size * 4);
            raw[rowStart] = 0;
            for (int x = 0; x < size; x++)
            {
                float dx = Math.Abs(x - cx) - 10f;
                float dy = Math.Abs(y - cy) - 10f;
                float distRound = MathF.Sqrt(MathF.Max(dx, 0) * MathF.Max(dx, 0) + MathF.Max(dy, 0) * MathF.Max(dy, 0))
                                  + Math.Min(MathF.Max(dx, dy), 0) - 5f;

                byte r = 0, g = 0, b = 0, a = 0;
                if (distRound <= 0.8f)
                {
                    float edgeAlpha = Math.Clamp(0.8f - distRound, 0f, 1f);
                    r = 23; g = 33; b = 43;
                    if (distRound > -1.4f) { r = 64; g = 132; b = 152; }
                    float dd = MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                    if (dd < 11f)
                    {
                        float glow = Math.Clamp(1f - dd / 11f, 0f, 1f);
                        float g2 = glow * glow * 0.6f;
                        r = (byte)Math.Clamp(r + (91 - r) * g2, 0, 255);
                        g = (byte)Math.Clamp(g + (208 - g) * g2, 0, 255);
                        b = (byte)Math.Clamp(b + (214 - b) * g2, 0, 255);
                    }
                    if (dd < 6.4f)
                    {
                        float core = Math.Clamp((6.4f - dd) / 1.4f, 0f, 1f);
                        r = (byte)(r + (114 - r) * core);
                        g = (byte)(g + (219 - g) * core);
                        b = (byte)(b + (224 - b) * core);
                    }
                    a = (byte)(edgeAlpha * 255);
                }

                int px = rowStart + 1 + x * 4;
                raw[px] = r; raw[px + 1] = g; raw[px + 2] = b; raw[px + 3] = a;
            }
        }

        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), size);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), size);
        ihdr[8] = 8; ihdr[9] = 6;
        WriteChunk(ms, "IHDR", ihdr);

        byte[] compressed;
        using (var cms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(cms, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(raw);
            compressed = cms.ToArray();
        }
        WriteChunk(ms, "IDAT", compressed);
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var lenBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        s.Write(lenBytes);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        if (data.Length > 0) s.Write(data);
        uint crc = ComputeCrc32(typeBytes, data);
        var crcBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        s.Write(crcBytes);
    }

    private static uint ComputeCrc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in type) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        return ~crc;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }
}
