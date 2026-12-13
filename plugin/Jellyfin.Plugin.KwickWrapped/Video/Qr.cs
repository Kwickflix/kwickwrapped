using System.Text;

namespace Jellyfin.Plugin.KwickWrapped.Video;

/// <summary>
/// Makes a QR code for an address (the page with the cards), for the last slide of the TV video.
/// Written here so the plugin needs nothing added to Jellyfin. It makes the ordinary kind of
/// code every phone camera reads: bytes, medium error correction, sizes 1 to 10 (an address of
/// up to 213 letters). It is checked on the test bench against codes made by the Python
/// "qrcode" library the tool uses: the same address gives the same squares.
/// </summary>
public static class Qr
{
    // Medium error correction, sizes 1 to 10: error-correction words per block, then the blocks
    // as pairs of (how many, data words in each).
    private static readonly int[] EcWords = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    private static readonly int[][] Blocks =
    {
        Array.Empty<int>(),
        new[] { 1, 16 }, new[] { 1, 28 }, new[] { 1, 44 }, new[] { 2, 32 }, new[] { 2, 43 },
        new[] { 4, 27 }, new[] { 4, 31 }, new[] { 2, 38, 2, 39 }, new[] { 3, 36, 2, 37 }, new[] { 4, 43, 1, 44 }
    };

    private static readonly int[][] Aligns =
    {
        Array.Empty<int>(), Array.Empty<int>(),
        new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
        new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 }
    };

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];

    static Qr()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            Exp[i] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if (x >= 256)
            {
                x ^= 0x11D;
            }
        }

        for (var i = 255; i < 512; i++)
        {
            Exp[i] = Exp[i - 255];
        }
    }

    /// <summary>The squares of the code (true = dark), or null when the address is too long for one.</summary>
    public static bool[,]? Make(string? text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (bytes.Length == 0)
        {
            return null;
        }

        var version = 0;
        for (var v = 1; v <= 10; v++)
        {
            if (4 + (v < 10 ? 8 : 16) + (8 * bytes.Length) <= DataWords(v) * 8)
            {
                version = v;
                break;
            }
        }

        if (version == 0)
        {
            return null;
        }

        var words = Codewords(bytes, version);
        var size = 17 + (4 * version);
        var plan = new bool?[size, size];
        Finder(plan, size, 0, 0);
        Finder(plan, size, size - 7, 0);
        Finder(plan, size, 0, size - 7);
        Alignment(plan, version);
        Timing(plan, size);

        var best = 0;
        var least = 0;
        for (var mask = 0; mask < 8; mask++)
        {
            // Scored with the format squares left light, the way the Python library scores them.
            var trial = Fill(plan, size, version, words, mask, true);
            var lost = Penalty(trial, size);
            if (mask == 0 || lost < least)
            {
                least = lost;
                best = mask;
            }
        }

        return Fill(plan, size, version, words, best, false);
    }

    private static int DataWords(int version)
    {
        var total = 0;
        var b = Blocks[version];
        for (var i = 0; i < b.Length; i += 2)
        {
            total += b[i] * b[i + 1];
        }

        return total;
    }

    private static byte[] Codewords(byte[] bytes, int version)
    {
        var limit = DataWords(version) * 8;
        var bits = new List<bool>(limit);
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) == 1);
            }
        }

        Put(0b0100, 4);
        Put(bytes.Length, version < 10 ? 8 : 16);
        foreach (var b in bytes)
        {
            Put(b, 8);
        }

        for (var i = Math.Min(limit - bits.Count, 4); i > 0; i--)
        {
            bits.Add(false);
        }

        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var fill = (limit - bits.Count) / 8;
        for (var i = 0; i < fill; i++)
        {
            Put(i % 2 == 0 ? 0xEC : 0x11, 8);
        }

        var data = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                data[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        // Cut into blocks, work out each block's error-correction words, then deal them out in turn.
        var ec = EcWords[version];
        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        var at = 0;
        var layout = Blocks[version];
        for (var i = 0; i < layout.Length; i += 2)
        {
            for (var n = 0; n < layout[i]; n++)
            {
                var block = data.AsSpan(at, layout[i + 1]).ToArray();
                at += layout[i + 1];
                dataBlocks.Add(block);
                ecBlocks.Add(Remainder(block, ec));
            }
        }

        var all = new List<byte>(data.Length + (ec * dataBlocks.Count));
        var longest = dataBlocks.Max(b => b.Length);
        for (var i = 0; i < longest; i++)
        {
            foreach (var block in dataBlocks)
            {
                if (i < block.Length)
                {
                    all.Add(block[i]);
                }
            }
        }

        for (var i = 0; i < ec; i++)
        {
            foreach (var block in ecBlocks)
            {
                all.Add(block[i]);
            }
        }

        return all.ToArray();
    }

    private static byte Mul(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    /// <summary>The Reed-Solomon error-correction words for one block.</summary>
    private static byte[] Remainder(byte[] data, int count)
    {
        // The generator: (x + a^0)(x + a^1)...(x + a^(count-1)), highest power first.
        var gen = new byte[count + 1];
        gen[0] = 1;
        var degree = 0;
        for (var i = 0; i < count; i++)
        {
            degree++;
            for (var j = degree; j > 0; j--)
            {
                gen[j] = (byte)(gen[j] ^ Mul(gen[j - 1], Exp[i]));
            }
        }

        var rem = new byte[count];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, count - 1);
            rem[count - 1] = 0;
            for (var j = 0; j < count; j++)
            {
                rem[j] ^= Mul(gen[j + 1], factor);
            }
        }

        return rem;
    }

    private static void Finder(bool?[,] m, int size, int row, int col)
    {
        for (var r = -1; r <= 7; r++)
        {
            if (row + r < 0 || row + r >= size)
            {
                continue;
            }

            for (var c = -1; c <= 7; c++)
            {
                if (col + c < 0 || col + c >= size)
                {
                    continue;
                }

                m[row + r, col + c] = (r is >= 0 and <= 6 && c is 0 or 6)
                    || (c is >= 0 and <= 6 && r is 0 or 6)
                    || (r is >= 2 and <= 4 && c is >= 2 and <= 4);
            }
        }
    }

    private static void Alignment(bool?[,] m, int version)
    {
        var pos = Aligns[version];
        foreach (var row in pos)
        {
            foreach (var col in pos)
            {
                if (m[row, col] is not null)
                {
                    continue;
                }

                for (var r = -2; r <= 2; r++)
                {
                    for (var c = -2; c <= 2; c++)
                    {
                        m[row + r, col + c] = r is -2 or 2 || c is -2 or 2 || (r == 0 && c == 0);
                    }
                }
            }
        }
    }

    private static void Timing(bool?[,] m, int size)
    {
        for (var i = 8; i < size - 8; i++)
        {
            m[i, 6] ??= i % 2 == 0;
            m[6, i] ??= i % 2 == 0;
        }
    }

    private static bool MaskAt(int mask, int i, int j)
    {
        return mask switch
        {
            0 => (i + j) % 2 == 0,
            1 => i % 2 == 0,
            2 => j % 3 == 0,
            3 => (i + j) % 3 == 0,
            4 => ((i / 2) + (j / 3)) % 2 == 0,
            5 => ((i * j) % 2) + ((i * j) % 3) == 0,
            6 => (((i * j) % 2) + ((i * j) % 3)) % 2 == 0,
            _ => (((i * j) % 3) + ((i + j) % 2)) % 2 == 0
        };
    }

    private static bool[,] Fill(bool?[,] plan, int size, int version, byte[] words, int mask, bool test)
    {
        var m = (bool?[,])plan.Clone();

        // The format squares: medium error correction (00) and the mask, with their check bits.
        var format = FormatBits(mask);
        for (var i = 0; i < 15; i++)
        {
            var on = !test && ((format >> i) & 1) == 1;
            if (i < 6)
            {
                m[i, 8] = on;
            }
            else if (i < 8)
            {
                m[i + 1, 8] = on;
            }
            else
            {
                m[size - 15 + i, 8] = on;
            }

            if (i < 8)
            {
                m[8, size - i - 1] = on;
            }
            else if (i < 9)
            {
                m[8, 15 - i] = on;
            }
            else
            {
                m[8, 15 - i - 1] = on;
            }
        }

        m[size - 8, 8] = !test;

        if (version >= 7)
        {
            var bits = VersionBits(version);
            for (var i = 0; i < 18; i++)
            {
                var on = !test && ((bits >> i) & 1) == 1;
                m[i / 3, (i % 3) + size - 8 - 3] = on;
                m[(i % 3) + size - 8 - 3, i / 3] = on;
            }
        }

        // The data, in the zig-zag from the bottom right corner, with the mask laid over it.
        var inc = -1;
        var row = size - 1;
        var bit = 7;
        var at = 0;
        for (var start = size - 1; start > 0; start -= 2)
        {
            // Left of the timing column the pairs sit one square further left.
            var col = start <= 6 ? start - 1 : start;
            while (true)
            {
                for (var k = 0; k < 2; k++)
                {
                    var c = col - k;
                    if (m[row, c] is null)
                    {
                        var dark = at < words.Length && ((words[at] >> bit) & 1) == 1;
                        if (MaskAt(mask, row, c))
                        {
                            dark = !dark;
                        }

                        m[row, c] = dark;
                        bit--;
                        if (bit == -1)
                        {
                            at++;
                            bit = 7;
                        }
                    }
                }

                row += inc;
                if (row < 0 || row >= size)
                {
                    row -= inc;
                    inc = -inc;
                    break;
                }
            }
        }

        var done = new bool[size, size];
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                done[r, c] = m[r, c] == true;
            }
        }

        return done;
    }

    private static int FormatBits(int mask)
    {
        var data = mask;                // medium error correction is 00, then the three mask bits
        var d = data << 10;
        while (Digits(d) - Digits(0x537) >= 0)
        {
            d ^= 0x537 << (Digits(d) - Digits(0x537));
        }

        return ((data << 10) | d) ^ 0x5412;
    }

    private static int VersionBits(int version)
    {
        var d = version << 12;
        while (Digits(d) - Digits(0x1F25) >= 0)
        {
            d ^= 0x1F25 << (Digits(d) - Digits(0x1F25));
        }

        return (version << 12) | d;
    }

    private static int Digits(int value)
    {
        var n = 0;
        while (value != 0)
        {
            n++;
            value >>= 1;
        }

        return n;
    }

    /// <summary>How hard a code would be to read: the lower the better. The standard four rules.</summary>
    private static int Penalty(bool[,] m, int size)
    {
        var lost = 0;

        // 1. Five or more of the same colour in a row or a column.
        for (var a = 0; a < size; a++)
        {
            for (var dir = 0; dir < 2; dir++)
            {
                var previous = dir == 0 ? m[a, 0] : m[0, a];
                var length = 0;
                for (var b = 0; b < size; b++)
                {
                    var now = dir == 0 ? m[a, b] : m[b, a];
                    if (now == previous)
                    {
                        length++;
                    }
                    else
                    {
                        if (length >= 5)
                        {
                            lost += length - 2;
                        }

                        length = 1;
                        previous = now;
                    }
                }

                if (length >= 5)
                {
                    lost += length - 2;
                }
            }
        }

        // 2. Two-by-two blocks of one colour.
        for (var r = 0; r < size - 1; r++)
        {
            for (var c = 0; c < size - 1; c++)
            {
                var v = m[r, c];
                if (m[r, c + 1] == v && m[r + 1, c] == v && m[r + 1, c + 1] == v)
                {
                    lost += 3;
                }
            }
        }

        // 3. The finder's own pattern (dark light dark-dark-dark light dark) beside four light squares.
        bool[] one = { true, false, true, true, true, false, true, false, false, false, false };
        bool[] two = { false, false, false, false, true, false, true, true, true, false, true };
        for (var a = 0; a < size; a++)
        {
            for (var b = 0; b < size - 10; b++)
            {
                for (var dir = 0; dir < 2; dir++)
                {
                    bool isOne = true, isTwo = true;
                    for (var k = 0; k < 11 && (isOne || isTwo); k++)
                    {
                        var v = dir == 0 ? m[a, b + k] : m[b + k, a];
                        isOne &= v == one[k];
                        isTwo &= v == two[k];
                    }

                    if (isOne || isTwo)
                    {
                        lost += 40;
                    }
                }
            }
        }

        // 4. Too far from half dark, half light.
        var dark = 0;
        foreach (var v in m)
        {
            if (v)
            {
                dark++;
            }
        }

        var percent = (double)dark / (size * size);
        lost += (int)(Math.Abs((percent * 100) - 50) / 5) * 10;
        return lost;
    }
}
