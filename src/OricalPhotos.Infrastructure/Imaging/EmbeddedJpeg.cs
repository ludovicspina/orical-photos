namespace OricalPhotos.Infrastructure.Imaging;

/// <summary>
/// Plus grand JPEG embarqué d'un RAW (aperçu constructeur). Pas un dématriçage.
/// </summary>
internal static class EmbeddedJpeg
{
    private const int MinimumBytes = 256;
    private const int MaximumBytes = 20 * 1024 * 1024;
    private const long MaximumFileBytes = 96L * 1024 * 1024;

    public static byte[]? ExtractLargest(string path)
    {
        var length = new FileInfo(path).Length;
        if (length < MinimumBytes || length > MaximumFileBytes)
            return null;

        var data = File.ReadAllBytes(path);
        byte[]? best = null;
        for (var i = 0; i < data.Length - 3; i++)
        {
            if (data[i] != 0xFF || data[i + 1] != 0xD8 || data[i + 2] != 0xFF)
                continue;

            var end = FindEnd(data, i);
            if (end <= i)
                continue;

            var size = end - i;
            if (size >= MinimumBytes && size <= MaximumBytes && (best is null || size > best.Length))
            {
                best = new byte[size];
                Buffer.BlockCopy(data, i, best, 0, size);
            }

            i = Math.Max(i, end - 1);
        }

        return best;
    }

    private static int FindEnd(byte[] data, int start)
    {
        var i = start + 2;
        while (i + 1 < data.Length)
        {
            if (data[i] != 0xFF)
            {
                i++;
                continue;
            }

            while (i < data.Length && data[i] == 0xFF)
                i++;
            if (i >= data.Length)
                return -1;

            var marker = data[i++];
            if (marker == 0xD9)
                return i;
            if (marker == 0x00 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (marker == 0xDA)
            {
                while (i + 1 < data.Length)
                {
                    if (data[i] != 0xFF)
                    {
                        i++;
                        continue;
                    }

                    var next = data[i + 1];
                    if (next == 0x00 || next is >= 0xD0 and <= 0xD7)
                    {
                        i += 2;
                        continue;
                    }

                    if (next == 0xD9)
                        return i + 2;
                    break;
                }

                continue;
            }

            if (i + 1 >= data.Length)
                return -1;
            var segment = (data[i] << 8) | data[i + 1];
            if (segment < 2)
                return -1;
            i += segment;
        }

        return -1;
    }
}
