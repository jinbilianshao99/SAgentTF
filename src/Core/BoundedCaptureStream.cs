using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace EAgentX.Core
{
    /// <summary>
    /// Bounded process-output capture. Keeps the first and most recent bytes while
    /// continuing to drain the child pipe, so a noisy process cannot grow memory
    /// without limit or deadlock because its stdout/stderr pipe is full.
    /// </summary>
    internal sealed class BoundedCaptureStream : Stream
    {
        private readonly byte[] Head;
        private readonly byte[] Tail;
        private int HeadCount;
        private int TailCount;
        private int TailWrite;
        private long Total;

        public BoundedCaptureStream(int headBytes, int tailBytes)
        {
            if (headBytes < 0) throw new ArgumentOutOfRangeException("headBytes");
            if (tailBytes < 0) throw new ArgumentOutOfRangeException("tailBytes");
            Head = new byte[headBytes];
            Tail = new byte[tailBytes];
        }

        public bool Truncated
        {
            get { return Total > (long)HeadCount + TailCount; }
        }

        public long TotalBytes { get { return Total; } }

        public long OmittedBytes
        {
            get { return Math.Max(0L, Total - HeadCount - TailCount); }
        }

        public byte[] GetHeadBytes()
        {
            byte[] result = new byte[HeadCount];
            if (HeadCount > 0) Buffer.BlockCopy(Head, 0, result, 0, HeadCount);
            return result;
        }

        public byte[] GetTailBytes()
        {
            byte[] result = new byte[TailCount];
            if (TailCount > 0)
            {
                int start = (TailCount == Tail.Length && Tail.Length > 0) ? TailWrite : 0;
                int first = Math.Min(TailCount, Tail.Length - start);
                Buffer.BlockCopy(Tail, start, result, 0, first);
                if (first < TailCount) Buffer.BlockCopy(Tail, 0, result, first, TailCount - first);
            }
            return result;
        }

        public byte[] ToArray()
        {
            byte[] head = GetHeadBytes();
            byte[] tail = GetTailBytes();
            byte[] result = new byte[head.Length + tail.Length];
            if (head.Length > 0) Buffer.BlockCopy(head, 0, result, 0, head.Length);
            if (tail.Length > 0) Buffer.BlockCopy(tail, 0, result, head.Length, tail.Length);
            return result;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
            if (count == 0) return;
            if (Total <= long.MaxValue - count) Total += count;
            else Total = long.MaxValue;

            int consumed = 0;
            if (HeadCount < Head.Length)
            {
                int copy = Math.Min(count, Head.Length - HeadCount);
                Buffer.BlockCopy(buffer, offset, Head, HeadCount, copy);
                HeadCount += copy;
                consumed += copy;
            }
            int remaining = count - consumed;
            if (remaining <= 0 || Tail.Length == 0) return;

            if (remaining >= Tail.Length)
            {
                Buffer.BlockCopy(buffer, offset + consumed + remaining - Tail.Length, Tail, 0, Tail.Length);
                TailCount = Tail.Length;
                TailWrite = 0;
                return;
            }

            int firstPart = Math.Min(remaining, Tail.Length - TailWrite);
            Buffer.BlockCopy(buffer, offset + consumed, Tail, TailWrite, firstPart);
            int secondPart = remaining - firstPart;
            if (secondPart > 0) Buffer.BlockCopy(buffer, offset + consumed + firstPart, Tail, 0, secondPart);
            TailWrite = (TailWrite + remaining) % Tail.Length;
            TailCount = Math.Min(Tail.Length, TailCount + remaining);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer, offset, count);
            return Task.FromResult(0);
        }

        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { return Total; } }
        public override long Position { get { return Total; } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
    }
}
