using System;
using System.Collections.Generic;
using System.Text;

namespace HaulDeck.Services
{
    /// <summary>
    /// A small QR code maker (byte mode, error correction level M, versions 1–6: up to 106
    /// bytes, plenty for "http://address:port/?code=1234"). Written from the QR standard's
    /// rules; tested against a real QR reader while it was made.
    /// </summary>
    public static class QrCode
    {
        // ---------- Galois field GF(256) for Reed-Solomon ----------
        private static readonly int[] Exp = new int[512];
        private static readonly int[] LogT = new int[256];

        static QrCode()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                Exp[i] = x; LogT[x] = i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11d;
            }
            for (int i = 255; i < 512; i++) Exp[i] = Exp[i - 255];
        }

        private static int Mul(int a, int b) => a == 0 || b == 0 ? 0 : Exp[LogT[a] + LogT[b]];

        private static int[] Generator(int n)
        {
            var g = new List<int> { 1 };
            for (int i = 0; i < n; i++)
            {
                var ng = new int[g.Count + 1];
                for (int j = 0; j < g.Count; j++)
                {
                    ng[j] ^= Mul(g[j], 1);
                    ng[j + 1] ^= Mul(g[j], Exp[i]);
                }
                g = new List<int>(ng);
            }
            return g.ToArray();
        }

        private static int[] ErrorCorrection(int[] data, int n)
        {
            var g = Generator(n);
            var res = new int[data.Length + n];
            Array.Copy(data, res, data.Length);
            for (int i = 0; i < data.Length; i++)
            {
                int c = res[i];
                if (c == 0) continue;
                for (int j = 1; j < g.Length; j++) res[i + j] ^= Mul(g[j], c);
            }
            var ec = new int[n];
            Array.Copy(res, data.Length, ec, 0, n);
            return ec;
        }

        // version -> (data codewords, error correction codewords per block, blocks), level M
        private static readonly (int Total, int Ec, int Blocks)[] Table =
        {
            (0, 0, 0), (16, 10, 1), (28, 16, 1), (44, 26, 1), (64, 18, 2), (86, 24, 2), (108, 16, 4),
        };

        private static readonly int[][] Align =
        {
            new int[0], new int[0], new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
        };

        /// <summary>The QR code as a square grid: true = dark module. Leave a 4-module light border around it.</summary>
        public static bool[,] Encode(string text)
        {
            var data = Encoding.UTF8.GetBytes(text);
            int v = 1;
            while (v <= 6 && data.Length + 2 > Table[v].Total) v++;
            if (v > 6) throw new ArgumentException("Text too long for a QR code here.");
            var (total, ecn, blocks) = Table[v];

            // ---- bit stream: mode (byte = 0100), length, data, terminator, padding ----
            var bits = new List<int>();
            void Put(int val, int n) { for (int i = 0; i < n; i++) bits.Add((val >> (n - 1 - i)) & 1); }
            Put(4, 4);
            Put(data.Length, 8);
            foreach (var b in data) Put(b, 8);
            Put(0, Math.Min(4, total * 8 - bits.Count));
            while (bits.Count % 8 != 0) bits.Add(0);
            var cw = new List<int>();
            for (int i = 0; i < bits.Count; i += 8)
            {
                int b = 0;
                for (int k = 0; k < 8; k++) b = (b << 1) | bits[i + k];
                cw.Add(b);
            }
            int[] pad = { 0xEC, 0x11 };
            for (int k = 0; cw.Count < total; k++) cw.Add(pad[k % 2]);

            // ---- blocks + error correction, interleaved ----
            int bs = total / blocks;   // every version here has equal-size blocks
            var dblocks = new int[blocks][];
            var eblocks = new int[blocks][];
            for (int i = 0; i < blocks; i++)
            {
                dblocks[i] = cw.GetRange(i * bs, bs).ToArray();
                eblocks[i] = ErrorCorrection(dblocks[i], ecn);
            }
            var final = new List<int>();
            for (int i = 0; i < bs; i++) foreach (var b in dblocks) final.Add(b[i]);
            for (int i = 0; i < ecn; i++) foreach (var b in eblocks) final.Add(b[i]);

            // ---- fixed patterns ----
            int size = 17 + 4 * v;
            var m = new int[size, size];
            for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) m[r, c] = -1;   // -1 = not set yet

            void Finder(int r0, int c0)
            {
                for (int dr = -1; dr <= 7; dr++)
                    for (int dc = -1; dc <= 7; dc++)
                    {
                        int rr = r0 + dr, cc = c0 + dc;
                        if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue;
                        bool on = dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6 &&
                                  (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
                        m[rr, cc] = on ? 1 : 0;
                    }
            }
            Finder(0, 0); Finder(0, size - 7); Finder(size - 7, 0);
            for (int i = 8; i < size - 8; i++) m[6, i] = m[i, 6] = i % 2 == 0 ? 1 : 0;
            foreach (var r in Align[v])
                foreach (var c in Align[v])
                {
                    if (m[r, c] != -1) continue;
                    for (int dr = -2; dr <= 2; dr++)
                        for (int dc = -2; dc <= 2; dc++)
                            m[r + dr, c + dc] = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1 ? 1 : 0;
                }
            m[size - 8, 8] = 1;   // the "dark module"

            var reserved = new bool[size, size];
            for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) reserved[r, c] = m[r, c] != -1;
            for (int i = 0; i < 9; i++) reserved[8, i] = reserved[i, 8] = true;
            for (int i = 0; i < 8; i++) { reserved[8, size - 1 - i] = true; reserved[size - 1 - i, 8] = true; }

            // ---- data, in the zig-zag order ----
            var dbits = new List<int>();
            foreach (var b in final) for (int i = 0; i < 8; i++) dbits.Add((b >> (7 - i)) & 1);
            int idx = 0; bool up = true;
            for (int col = size - 1; col > 0; col -= 2)
            {
                if (col == 6) col--;
                for (int i = 0; i < size; i++)
                {
                    int r = up ? size - 1 - i : i;
                    for (int k = 0; k < 2; k++)
                    {
                        int cc = col - k;
                        if (reserved[r, cc]) continue;
                        m[r, cc] = idx < dbits.Count ? dbits[idx] : 0;
                        idx++;
                    }
                }
                up = !up;
            }

            // ---- pick the mask that reads best ----
            int best = 0, bestScore = int.MaxValue;
            int[,] bestGrid = null;
            for (int mask = 0; mask < 8; mask++)
            {
                var g = Apply(m, reserved, size, mask);
                var p = Penalty(g, size);
                if (p < bestScore) { bestScore = p; best = mask; bestGrid = g; }
            }

            var result = new bool[size, size];
            for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) result[r, c] = bestGrid[r, c] == 1;
            return result;
        }

        private static bool MaskBit(int mask, int r, int c) => mask switch
        {
            0 => (r + c) % 2 == 0,
            1 => r % 2 == 0,
            2 => c % 3 == 0,
            3 => (r + c) % 3 == 0,
            4 => (r / 2 + c / 3) % 2 == 0,
            5 => (r * c) % 2 + (r * c) % 3 == 0,
            6 => ((r * c) % 2 + (r * c) % 3) % 2 == 0,
            _ => ((r + c) % 2 + (r * c) % 3) % 2 == 0,
        };

        private static int FormatBits(int mask)
        {
            int d = (0b00 << 3) | mask;   // level M = 00
            int rem = d << 10;
            for (int i = 14; i >= 10; i--)
                if (((rem >> i) & 1) != 0) rem ^= 0x537 << (i - 10);
            return ((d << 10) | rem) ^ 0x5412;
        }

        private static readonly (int R, int C)[] FormatPos =
        {
            (8, 0), (8, 1), (8, 2), (8, 3), (8, 4), (8, 5), (8, 7), (8, 8), (7, 8), (5, 8), (4, 8), (3, 8), (2, 8), (1, 8), (0, 8),
        };

        private static int[,] Apply(int[,] m, bool[,] reserved, int size, int mask)
        {
            var x = (int[,])m.Clone();
            for (int r = 0; r < size; r++)
                for (int c = 0; c < size; c++)
                    if (!reserved[r, c] && MaskBit(mask, r, c)) x[r, c] ^= 1;
            int f = FormatBits(mask);
            var fb = new int[15];
            for (int i = 0; i < 15; i++) fb[i] = (f >> (14 - i)) & 1;
            for (int i = 0; i < 15; i++) x[FormatPos[i].R, FormatPos[i].C] = fb[i];
            for (int i = 0; i < 7; i++) x[size - 1 - i, 8] = fb[i];
            for (int i = 0; i < 8; i++) x[8, size - 8 + i] = fb[7 + i];
            return x;
        }

        private static int Penalty(int[,] x, int size)
        {
            int p = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int a = 0; a < size; a++)
                {
                    int run = 1;
                    var line = new StringBuilder(size);
                    for (int b = 0; b < size; b++)
                    {
                        int cur = pass == 0 ? x[a, b] : x[b, a];
                        line.Append(cur);
                        if (b == 0) continue;
                        int prev = pass == 0 ? x[a, b - 1] : x[b - 1, a];
                        if (cur == prev)
                        {
                            run++;
                            if (run == 5) p += 3;
                            else if (run > 5) p += 1;
                        }
                        else run = 1;
                    }
                    var s = line.ToString();
                    p += 40 * (Count(s, "10111010000") + Count(s, "00001011101"));
                }
            }
            for (int r = 0; r < size - 1; r++)
                for (int c = 0; c < size - 1; c++)
                    if (x[r, c] == x[r, c + 1] && x[r, c] == x[r + 1, c] && x[r, c] == x[r + 1, c + 1]) p += 3;
            int dark = 0;
            for (int r = 0; r < size; r++) for (int c = 0; c < size; c++) dark += x[r, c];
            p += 10 * (Math.Abs(dark * 20 - size * size * 10) / (size * size));
            return p;
        }

        private static int Count(string s, string pattern)
        {
            int n = 0, i = 0;
            while ((i = s.IndexOf(pattern, i, StringComparison.Ordinal)) >= 0) { n++; i++; }
            return n;
        }
    }
}
