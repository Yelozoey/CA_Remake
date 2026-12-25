using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace AuthorityPilot
{
    internal sealed class PilotDatagrams : IDisposable
    {
        internal const int Offer = 1443007;
        private const int Register = 1443008, Ready = 1443009, ShotAck = 1443010;
        private const int RttProbe = 1443011, RttReply = 1443012;
        internal const byte ShotExpired = 1;
        internal const byte LocalShotTimeout = 3;
        private const double RetrySeconds = .18;
        private const int DatagramLimit = 1200;
        private readonly UdpClient socket = new UdpClient(AddressFamily.InterNetwork);
        private readonly object gate = new object();
        private readonly byte[] header = new byte[20], registration;
        private readonly Queue<(int sequence, byte[] frame)> recentMoves = new Queue<(int, byte[])>();
        private readonly SortedDictionary<int, PendingShot> pending = new SortedDictionary<int, PendingShot>();
        private int generation, closed;
        private long lastReceived;
        private int probeSequence;
        private long probeSent, rttReceived;
        private double roundTripMs;
        private volatile bool active;

        private sealed class PendingShot
        {
            public readonly int MoveSequence;
            public readonly long Created = Stopwatch.GetTimestamp();
            public readonly byte[] Movement, Shot;

            public PendingShot(int sequence, byte[] movement, byte[] shot)
            {
                MoveSequence = sequence;
                Movement = movement;
                Shot = shot;
            }
        }

        public event Action<WireReader> Snapshot;
        public event Action<byte> ShotReceipt;
        public bool Active => active;
        public double RoundTripMs
        {
            get
            {
                lock (gate)
                    return active && rttReceived != 0 && Age(rttReceived) < 2 ? roundTripMs : -1;
            }
        }

        public PilotDatagrams(string host, int port, byte[] ticket)
        {
            if (ticket.Length != 16)
                throw new InvalidDataException("Invalid battle UDP ticket");
            header[0] = (byte)'C'; header[1] = (byte)'F'; header[2] = (byte)'U'; header[3] = (byte)'1';
            Buffer.BlockCopy(ticket, 0, header, 4, ticket.Length);
            byte[] frame = Encode(Register, null);
            registration = new byte[header.Length + frame.Length];
            Buffer.BlockCopy(header, 0, registration, 0, header.Length);
            Buffer.BlockCopy(frame, 0, registration, header.Length, frame.Length);
            try
            {
                socket.Connect(host, port);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static byte[] Encode(int type, Action<WireWriter> body)
        {
            using var frame = new WireWriter();
            PilotWire.AppendFrame(frame, type, body);
            return frame.ToArray();
        }

        private static double Age(long timestamp) =>
            (Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency;

        public async Task Run(CancellationToken stop)
        {
            using var closeOnCancel = stop.Register(Dispose);
            long starting = Stopwatch.GetTimestamp();
            Task receiving = Receive();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    long received = Interlocked.Read(ref lastReceived);
                    if (Age(received == 0 ? starting : received) > 1.5)
                        break;
                    await socket.SendAsync(registration, registration.Length).ConfigureAwait(false);
                    if (active)
                        await SendRttProbe().ConfigureAwait(false);
                    if (await Task.WhenAny(receiving, Task.Delay(active ? 400 : 100, stop)).ConfigureAwait(false) == receiving)
                        break;
                }
            }
            finally
            {
                Dispose();
                try { await receiving.ConfigureAwait(false); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
        }

        private async Task SendRttProbe()
        {
            int sequence;
            lock (gate)
            {
                sequence = ++probeSequence;
                probeSent = Stopwatch.GetTimestamp();
            }
            using var packet = new WireWriter();
            packet.Write(header, 0, header.Length);
            PilotWire.AppendFrame(packet, RttProbe, p => p.Int(sequence));
            await socket.SendAsync(packet.GetBuffer(), (int)packet.Length).ConfigureAwait(false);
        }

        private async Task Receive()
        {
            while (Volatile.Read(ref closed) == 0)
            {
                UdpReceiveResult received = await socket.ReceiveAsync().ConfigureAwait(false);
                Consume(received.Buffer);
            }
        }

        private void Consume(byte[] data)
        {
            if (data.Length <= header.Length || data.Length > DatagramLimit ||
                !data.AsSpan(0, header.Length).SequenceEqual(header))
                return;
            try
            {
                var frame = new WireReader(data);
                frame.Skip(header.Length);
                int type = frame.Compact(), length = frame.Compact();
                if (frame.Remaining != length)
                    return;
                if (type == Ready && length == 0)
                {
                    active = true;
                    Interlocked.Exchange(ref lastReceived, Stopwatch.GetTimestamp());
                }
                else if (type == PilotSession.MotionFrame && length >= 13)
                {
                    active = true;
                    Interlocked.Exchange(ref lastReceived, Stopwatch.GetTimestamp());
                    Snapshot?.Invoke(frame);
                }
                else if (type == ShotAck && length == 9)
                {
                    Interlocked.Exchange(ref lastReceived, Stopwatch.GetTimestamp());
                    int life = frame.Int(), sequence = frame.Int();
                    byte result = frame.Byte();
                    bool notified;
                    lock (gate)
                        notified = life == generation && pending.Remove(sequence);
                    if (notified)
                        ShotReceipt?.Invoke(result);
                }
                else if (type == RttReply && length == 4)
                {
                    int sequence = frame.Int();
                    lock (gate)
                    {
                        if (probeSent == 0 || sequence != probeSequence)
                            return;
                        double sample = Age(probeSent) * 1000;
                        probeSent = 0;
                        roundTripMs = rttReceived == 0 ? sample : roundTripMs * .75 + sample * .25;
                        rttReceived = Stopwatch.GetTimestamp();
                    }
                }
            }
            catch (InvalidDataException)
            {
                // Each datagram is self-contained.
            }
        }

        public async Task<bool> TryMove(int life, int sequence, Action<WireWriter> move,
            int shotSequence, int shotType, Action<WireWriter> shot)
        {
            if (!active)
                return false;
            byte[] movement = Encode(1443002, move);
            byte[] data;
            int expired;
            lock (gate)
            {
                if (generation != life)
                {
                    generation = life;
                    recentMoves.Clear();
                    pending.Clear();
                }
                recentMoves.Enqueue((sequence, movement));
                if (recentMoves.Count > 3)
                    recentMoves.Dequeue();
                var toSend = new SortedDictionary<int, byte[]>();
                foreach (var item in recentMoves)
                    toSend[item.sequence] = item.frame;
                var expiredIds = new List<int>();
                foreach (var entry in pending)
                    if (Age(entry.Value.Created) > RetrySeconds)
                        expiredIds.Add(entry.Key);
                foreach (int id in expiredIds)
                    pending.Remove(id);
                expired = expiredIds.Count;
                if (shot != null)
                {
                    if (pending.Count < 4)
                        pending[shotSequence] = new PendingShot(sequence, movement, Encode(shotType, shot));
                    else
                        expired++;
                }
                foreach (var entry in pending.Values)
                    toSend[entry.MoveSequence] = entry.Movement;
                using var packet = new MemoryStream();
                packet.Write(header, 0, header.Length);
                foreach (byte[] framed in toSend.Values)
                    packet.Write(framed, 0, framed.Length);
                foreach (var entry in pending.Values)
                    packet.Write(entry.Shot, 0, entry.Shot.Length);
                data = packet.ToArray();
            }
            for (int i = 0; i < expired; i++)
                ShotReceipt?.Invoke(LocalShotTimeout);
            try
            {
                await socket.SendAsync(data, data.Length).ConfigureAwait(false);
                return true;
            }
            catch (SocketException) { return false; }
            catch (ObjectDisposedException) { return false; }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0)
                return;
            active = false;
            socket.Dispose();
        }
    }
}
