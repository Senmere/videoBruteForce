using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;

namespace videoBruteForce.Utils
{
    /// <summary>
    /// 流式处理与内存优化辅助：提供 ArrayPool 借还、Span/ Memory 互转、
    /// 大缓冲区零拷贝读取，以及断点续传所需的进度文件操作。
    /// </summary>
    public static class StreamOptimizer
    {
        public const int DefaultBufferSize = 1 << 16; // 64 KiB

        public static byte[] RentBuffer(int minSize) => ArrayPool<byte>.Shared.Rent(minSize);

        public static void ReturnBuffer(byte[] buf)
        {
            if (buf != null) ArrayPool<byte>.Shared.Return(buf);
        }

        public static Memory<byte> AsMemory(byte[] buf, int length) => new Memory<byte>(buf, 0, length);

        public static Span<byte> AsSpan(byte[] buf, int length) => new Span<byte>(buf, 0, length);

        /// <summary>从流中精确读取 length 字节，不足返回 false。</summary>
        public static bool TryReadExact(this Stream stream, Span<byte> dst)
        {
            int total = 0;
            while (total < dst.Length)
            {
                int r = stream.Read(dst.Slice(total));
                if (r <= 0) return false;
                total += r;
            }
            return true;
        }

        public static async System.Threading.Tasks.Task<bool> TryReadExactAsync(
            this Stream stream, Memory<byte> dst, System.Threading.CancellationToken ct = default)
        {
            int total = 0;
            while (total < dst.Length)
            {
                int r = await stream.ReadAsync(dst.Slice(total), ct);
                if (r <= 0) return false;
                total += r;
            }
            return true;
        }

        /// <summary>通过 MemoryMarshal 将 byte[] 视为 span 进行向量式拷贝。</summary>
        public static void BulkCopy(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            src.CopyTo(dst);
        }

        /// <summary>断点续传进度文件：仅含一行数字 (当前已完成帧索引)。</summary>
        public static int ReadProgress(string progressFile)
        {
            if (!File.Exists(progressFile)) return 0;
            var text = File.ReadAllText(progressFile).Trim();
            return int.TryParse(text, out int v) ? v : 0;
        }

        public static void WriteProgress(string progressFile, int frameIndex)
        {
            File.WriteAllText(progressFile, frameIndex.ToString());
        }
    }
}
