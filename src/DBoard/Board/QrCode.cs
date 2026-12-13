using System.Text;

namespace DBoard;

/// <summary>
/// A QR code maker for links and short texts shown in class (no library, no network): UTF-8 bytes,
/// error correction level M, the smallest version 1-40 that fits, the mask with the lowest penalty.
/// Follows ISO/IEC 18004; checked against a QR decoder.
/// </summary>
internal static class QrCode
{
    private static readonly int[] EccPerBlock = [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28];
    private static readonly int[] Blocks = [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49];

    /// <summary>The longest text (in UTF-8 bytes) that fits.</summary>
    public const int MaxBytes = 2331;

    /// <summary>The modules (true = dark), or null when the text is too long.</summary>
    public static bool[,]? Encode(string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        int version = 0, countBits = 8;
        for (int v = 1; v <= 40; v++)
        {
            countBits = v >= 10 ? 16 : 8;
            if (4 + countBits + 8 * data.Length <= DataCodewords(v) * 8) { version = v; break; }
        }
        if (version == 0) return null;

        var bits = new List<bool>();
        void Append(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Append(4, 4);
        Append(data.Length, countBits);
        foreach (byte b in data) Append(b, 8);
        int capacity = DataCodewords(version) * 8;
        Append(0, Math.Min(4, capacity - bits.Count));
        Append(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Append(pad, 8);
        var words = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) words[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        byte[] codewords = Interleave(version, words);
        return Draw(version, codewords);
    }

    private static int RawModules(int v)
    {
        int result = (16 * v + 128) * v + 64;
        if (v >= 2)
        {
            int n = v / 7 + 2;
            result -= (25 * n - 10) * n - 55;
            if (v >= 7) result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int v) => RawModules(v) / 8 - EccPerBlock[v] * Blocks[v];

    /// <summary>Splits the data into blocks, adds Reed-Solomon error correction, and interleaves them.</summary>
    private static byte[] Interleave(int version, byte[] words)
    {
        int blocks = Blocks[version], ecc = EccPerBlock[version], raw = RawModules(version) / 8;
        int shortBlocks = blocks - raw % blocks, shortLength = raw / blocks;
        byte[] divisor = Divisor(ecc);
        var all = new List<byte[]>();
        for (int i = 0, k = 0; i < blocks; i++)
        {
            int length = shortLength - ecc + (i < shortBlocks ? 0 : 1);
            var data = words.AsSpan(k, length).ToArray();
            k += length;
            byte[] remainder = Remainder(data, divisor);
            var block = new byte[shortLength + 1];
            data.CopyTo(block, 0);
            remainder.CopyTo(block, block.Length - ecc);
            all.Add(block);
        }
        var result = new List<byte>(raw);
        for (int i = 0; i < all[0].Length; i++)
            for (int j = 0; j < all.Count; j++)
                if (i != shortLength - ecc || j >= shortBlocks) result.Add(all[j][i]);
        return [.. result];
    }

    private static byte Multiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 2);
        }
        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    private static bool[,] Draw(int version, byte[] codewords)
    {
        int size = version * 4 + 17;
        var modules = new bool[size, size]; // [y, x]
        var function = new bool[size, size];
        void Set(int x, int y, bool dark) { modules[y, x] = dark; function[y, x] = true; }

        for (int i = 0; i < size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        void Finder(int cx, int cy)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int d = Math.Max(Math.Abs(dx), Math.Abs(dy)), x = cx + dx, y = cy + dy;
                    if (x >= 0 && x < size && y >= 0 && y < size) Set(x, y, d != 2 && d != 4);
                }
        }
        Finder(3, 3); Finder(size - 4, 3); Finder(3, size - 4);

        int[] align = AlignmentPositions(version);
        int n = align.Length;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        Set(align[i] + dx, align[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }

        void Format(int mask)
        {
            int value = mask; // level M = 0
            int rem = value;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int b = ((value << 10) | rem) ^ 0x5412;
            bool Bit(int i) => ((b >> i) & 1) != 0;
            for (int i = 0; i < 6; i++) Set(8, i, Bit(i));
            Set(8, 7, Bit(6)); Set(8, 8, Bit(7)); Set(7, 8, Bit(8));
            for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
            for (int i = 0; i < 8; i++) Set(size - 1 - i, 8, Bit(i));
            for (int i = 8; i < 15; i++) Set(8, size - 15 + i, Bit(i));
            Set(8, size - 8, true);
        }
        Format(0);

        if (version >= 7)
        {
            int rem = version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int b = (version << 12) | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((b >> i) & 1) != 0;
                int a = size - 11 + i % 3, c = i / 3;
                Set(a, c, bit); Set(c, a, bit);
            }
        }

        // Codewords in the zigzag, two columns at a time from the right, skipping the timing column.
        int bitIndex = 0, total = codewords.Length * 8;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!function[y, x] && bitIndex < total)
                    {
                        modules[y, x] = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                }
        }

        void Mask(int m)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    if (function[y, x]) continue;
                    bool invert = m switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                    };
                    if (invert) modules[y, x] = !modules[y, x];
                }
        }
        int best = 0, bestPenalty = int.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            Mask(m);
            Format(m);
            int penalty = Penalty(modules, size);
            if (penalty < bestPenalty) { best = m; bestPenalty = penalty; }
            Mask(m);
        }
        Mask(best);
        Format(best);
        return modules;
    }

    private static int[] AlignmentPositions(int version)
    {
        if (version == 1) return [];
        int n = version / 7 + 2;
        int step = (version * 8 + n * 3 + 5) / (n * 4 - 4) * 2;
        var result = new int[n];
        result[0] = 6;
        for (int i = n - 1, pos = version * 4 + 17 - 7; i >= 1; i--, pos -= step) result[i] = pos;
        return result;
    }

    private static int Penalty(bool[,] m, int size)
    {
        int result = 0;
        var history = new int[7];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int a = 0; a < size; a++)
            {
                int run = 0;
                bool color = false;
                Array.Clear(history);
                for (int b = 0; b < size; b++)
                {
                    bool c = pass == 0 ? m[a, b] : m[b, a];
                    if (c == color)
                    {
                        run++;
                        if (run == 5) result += 3;
                        else if (run > 5) result++;
                    }
                    else
                    {
                        AddHistory(run, history, size);
                        if (!color) result += CountPatterns(history) * 40;
                        color = c;
                        run = 1;
                    }
                }
                if (color) { AddHistory(run, history, size); run = 0; }
                run += size;
                AddHistory(run, history, size);
                result += CountPatterns(history) * 40;
            }
        }
        for (int y = 0; y < size - 1; y++)
            for (int x = 0; x < size - 1; x++)
            {
                bool c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1]) result += 3;
            }
        int dark = 0;
        foreach (bool c in m) if (c) dark++;
        int all = size * size;
        int k = (Math.Abs(dark * 20 - all * 10) + all - 1) / all - 1;
        return result + k * 10;
    }

    private static void AddHistory(int run, int[] history, int size)
    {
        if (history[0] == 0) run += size;
        Array.Copy(history, 0, history, 1, history.Length - 1);
        history[0] = run;
    }

    private static int CountPatterns(int[] h)
    {
        int n = h[1];
        bool core = n > 0 && h[2] == n && h[3] == n * 3 && h[4] == n && h[5] == n;
        return (core && h[0] >= n * 4 && h[6] >= n ? 1 : 0) + (core && h[6] >= n * 4 && h[0] >= n ? 1 : 0);
    }
}
