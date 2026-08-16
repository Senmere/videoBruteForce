using System;
using System.Text;

namespace videoBruteForce.Utils
{
    /// <summary>
    /// 高速数值转换工具。预先构建 0..255 → "000".."255" 和 0..65535 → "00000".."65535" 的 ASCII 字节查找表，
    /// 避免运行期重复 ToString / Encoding 调用，最大程度降低 GC 压力。
    /// </summary>
    public static class FastMath
    {
        public static readonly byte[][] DigitBytes = new byte[256][];
        public static readonly string[] DigitStrings = new string[256];
        public static readonly byte[][] DigitBytes5 = new byte[65536][];

        static FastMath()
        {
            for (int i = 0; i < 256; i++)
            {
                string s = i.ToString("000");
                DigitStrings[i] = s;
                DigitBytes[i] = Encoding.ASCII.GetBytes(s);
            }
            for (int i = 0; i < 65536; i++)
            {
                DigitBytes5[i] = Encoding.ASCII.GetBytes(i.ToString("00000"));
            }
        }

        /// <summary>返回 0..255 的 3 位 ASCII 字节表示（长度始终为 3）。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static ReadOnlySpan<byte> To3DigitBytes(int v)
        {
            return DigitBytes[v & 0xFF];
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static string To3DigitString(int v) => DigitStrings[v & 0xFF];

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static ReadOnlySpan<byte> To5DigitBytes(int v)
        {
            return DigitBytes5[v & 0xFFFF];
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static int Parse5Digit(ReadOnlySpan<byte> s)
        {
            return (s[0] - (byte)'0') * 10000 + (s[1] - (byte)'0') * 1000 +
                   (s[2] - (byte)'0') * 100 + (s[3] - (byte)'0') * 10 + (s[4] - (byte)'0');
        }

        /// <summary>从 3 个 ASCII 数字字符解析出 byte。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static int Parse3Digit(ReadOnlySpan<byte> s)
        {
            return (s[0] - (byte)'0') * 100 + (s[1] - (byte)'0') * 10 + (s[2] - (byte)'0');
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static int Parse3DigitChar(ReadOnlySpan<char> s)
        {
            return (s[0] - '0') * 100 + (s[1] - '0') * 10 + (s[2] - '0');
        }

        /// <summary>RLE 行程编码：相同字节连续出现 ≥4 时使用 "重复次数+值" 折叠。返回写入字节数。</summary>
        public static int RleEncode(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            int n = src.Length;
            int w = 0;
            int i = 0;
            while (i < n)
            {
                byte val = src[i];
                int run = 1;
                while (i + run < n && src[i + run] == val && run < 999)
                    run++;
                if (run >= 4)
                {
                    string rs = run.ToString("000");
                    dst[w++] = (byte)rs[0];
                    dst[w++] = (byte)rs[1];
                    dst[w++] = (byte)rs[2];
                    var vb = DigitBytes[val];
                    dst[w++] = vb[0];
                    dst[w++] = vb[1];
                    dst[w++] = vb[2];
                }
                else
                {
                    for (int k = 0; k < run; k++)
                    {
                        var vb = DigitBytes[val];
                        dst[w++] = vb[0];
                        dst[w++] = vb[1];
                        dst[w++] = vb[2];
                    }
                }
                i += run;
            }
            return w;
        }

        /// <summary>CRC-16/CCITT 校验和。</summary>
        public static ushort Crc16(ReadOnlySpan<byte> data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= (ushort)(data[i] << 8);
                for (int b = 0; b < 8; b++)
                    crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
            return crc;
        }
    }
}
