using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AuthorityPilot
{
    internal sealed class WireWriter : MemoryStream
    {
        private readonly byte[] scratch = new byte[4];
        public void Int(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(scratch, value);
            Write(scratch, 0, 4);
        }
        public void Long(long value)
        {
            Int((int)(value >> 32));
            Int((int)value);
        }
        public void Float(float value) => Int(BitConverter.SingleToInt32Bits(value));
        public void Compact(int value)
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (value < 0x40)
                WriteByte((byte)value);
            else if (value < 0x4000)
            {
                WriteByte((byte)(0x80 | (value >> 8)));
                WriteByte((byte)value);
            }
            else if (value < 0x20000000)
                Int(unchecked((int)0xc0000000) | value);
            else
            {
                WriteByte(0xe0);
                Int(value);
            }
        }
        public void Octets(byte[] value)
        {
            Compact(value.Length);
            Write(value, 0, value.Length);
        }
        public void Utf16(string value) => Octets(Encoding.Unicode.GetBytes(value));
    }

    internal sealed class WireReader
    {
        private readonly byte[] data;
        private int offset;
        public WireReader(byte[] data) => this.data = data;
        public int Remaining => data.Length - offset;
        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Remaining)
                throw new InvalidDataException("Truncated game message");
            var part = data.AsSpan(offset, count);
            offset += count;
            return part;
        }
        public byte Byte() => Take(1)[0];
        public short Short() => BinaryPrimitives.ReadInt16BigEndian(Take(2));
        public int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
        public int PeekInt()
        {
            if (Remaining < 4)
                throw new InvalidDataException("Truncated game message");
            return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset, 4));
        }
        public long Long() => BinaryPrimitives.ReadInt64BigEndian(Take(8));
        public float Float() => BitConverter.Int32BitsToSingle(Int());
        public int Compact()
        {
            int head = Byte();
            int count = CompactTailLength(head);
            return DecodeCompact(head, Take(count));
        }
        public byte[] Octets() => Take(Compact()).ToArray();
        public string Utf16() => Encoding.Unicode.GetString(Octets());
        public void Skip(int count) => Take(count);
        public int Count(int itemBytes)
        {
            int count = Compact();
            if (count > Remaining / itemBytes)
                throw new InvalidDataException("Invalid list length");
            return count;
        }

        internal static int CompactTailLength(int head)
        {
            switch (head & 0xe0)
            {
                case 0x80:
                case 0xa0: return 1;
                case 0xc0: return 3;
                case 0xe0: return 4;
                default: return 0;
            }
        }
        internal static int DecodeCompact(int head, ReadOnlySpan<byte> tail)
        {
            int value = tail.Length switch
            {
                0 => head,
                1 => ((head & 0x7f) << 8) | tail[0],
                3 => ((head & 0x3f) << 24) | (tail[0] << 16) | (tail[1] << 8) | tail[2],
                _ => BinaryPrimitives.ReadInt32BigEndian(tail)
            };
            if (value < 0)
                throw new InvalidDataException("Compact integer exceeds the protocol limit");
            return value;
        }
    }

    internal sealed class PilotWire : IDisposable
    {
        private const int MaxBody = 1024 * 1024;
        private readonly TcpClient socket = new TcpClient { NoDelay = true };
        private readonly SemaphoreSlim writeLock = new SemaphoreSlim(1);
        private readonly byte[] header = new byte[4];
        private NetworkStream stream;

        public async Task Connect(string host, int port, CancellationToken stop)
        {
            using (stop.Register(socket.Close))
                await socket.ConnectAsync(host, port).ConfigureAwait(false);
            stream = socket.GetStream();
        }

        internal static void AppendFrame(WireWriter frame, int type, Action<WireWriter> body = null)
        {
            using var payload = new WireWriter();
            body?.Invoke(payload);
            frame.Compact(type);
            frame.Compact((int)payload.Length);
            payload.WriteTo(frame);
        }

        public async Task Send(int type, CancellationToken stop, Action<WireWriter> body = null)
        {
            using var frame = new WireWriter();
            AppendFrame(frame, type, body);
            await writeLock.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(frame.GetBuffer(), 0, (int)frame.Length, stop).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }

        public async Task<(int Type, WireReader Body)> Receive(CancellationToken stop)
        {
            int type = await ReadHeader(stop).ConfigureAwait(false);
            int count = await ReadHeader(stop).ConfigureAwait(false);
            if (count > MaxBody)
                throw new InvalidDataException("Game message exceeds the wire limit");
            var bytes = new byte[count];
            await ReadExactly(bytes, count, stop).ConfigureAwait(false);
            return (type, new WireReader(bytes));
        }

        private async Task<int> ReadHeader(CancellationToken stop)
        {
            await ReadExactly(header, 1, stop).ConfigureAwait(false);
            int head = header[0];
            int length = WireReader.CompactTailLength(head);
            await ReadExactly(header, length, stop).ConfigureAwait(false);
            return WireReader.DecodeCompact(head, header.AsSpan(0, length));
        }
        private async Task ReadExactly(byte[] bytes, int count, CancellationToken stop)
        {
            int offset = 0;
            while (offset < count)
            {
                int received = await stream.ReadAsync(bytes, offset, count - offset, stop).ConfigureAwait(false);
                if (received == 0)
                    throw new EndOfStreamException("Server closed the connection");
                offset += received;
            }
        }

        public void Dispose() => socket.Close();
    }
}
