using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AuthorityPilot
{
    internal sealed class PilotSession : IDisposable
    {
        internal const int Spawn = 1441915, Kill = 1441916, Shoot = 1441898, WaitRelive = 1441920;
        internal const int WeaponChange = 1441906, RoundStart = 1441919, RoundKills = 1441941;
        internal const int FightEnd = 1441951, FightResult = 1245214;
        internal const int ReloadStarted = 1441935, ReloadStopped = 1441946;
        internal const int Primary = 11, Secondary = 12;
        internal const int MotionFrame = 1443003;
        internal const int AmmoState = 1443013;
        private const int ViewReady = 1443005, TimedViewShot = 1443006;
        private const int LoginResult = 1179650, CreateRoleResult = 1179653;
        private const int CreateRoomResult = 1245186, JoinRoomResult = 1245188, RoomAddress = 1245189;
        private const int LobbyHeartbeat = 2031617, EquipGroup = 786433;
        private static readonly HttpClient Bootstrap = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false
        })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly PilotWire lobby = new PilotWire(), room = new PilotWire();
        private string account;
        private TaskCompletionSource<(int Type, WireReader Body)> roomRequest;
        private volatile bool roomFinished;
        public int RoleId { get; private set; }
        public int RoomId { get; private set; }
        public Loadout[] Loadouts { get; private set; } = Array.Empty<Loadout>();
        public int LoadoutIndex { get; set; }
        public int StartingWeaponSlot { get; set; } = Primary;
        private volatile bool viewReady;
        private volatile PilotDatagrams datagrams;
        private int udpFrames;
        public bool ViewReadyForShots => viewReady;
        public int UdpFrames => Volatile.Read(ref udpFrames);
        public double UdpRoundTripMs => datagrams?.RoundTripMs ?? -1;
        public bool UsesBattleUdp => datagrams?.Active == true;
        public event Action RoomOpened;
        public event Action<int, WireReader> RoomPacket;
        public event Action<byte> ShotReceipt;
        public event Action<string> Closed;
        private int disposed;

        internal readonly struct Loadout
        {
            public readonly int PrimaryItem, SecondaryItem;

            public Loadout(int primary, int secondary)
            {
                PrimaryItem = primary;
                SecondaryItem = secondary;
            }

            public int ItemAt(int slot) => slot == Primary ? PrimaryItem : SecondaryItem;

            public static Loadout Read(WireReader body, int count)
            {
                int primary = 0, secondary = 0;
                for (int index = 0; index < count; index++)
                {
                    int pos = body.Int(), item = body.Int();
                    if (pos == Primary) primary = item;
                    if (pos == Secondary) secondary = item;
                }
                return new Loadout(primary, secondary);
            }
        }

        public async Task Login(string host, int bootstrapPort, string name, string password)
        {
            account = name;
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(12));
            var token = handshake.Token;
            var uri = new UriBuilder("http", host, bootstrapPort, "/android4/serverlist").Uri;
            using var response = await Bootstrap.GetAsync(uri, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var line = (await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Split('+');
            if (line.Length < 2 || !int.TryParse(line[0], out int port) || port < 1 || port > 65535)
                throw new InvalidDataException("Invalid lobby address from bootstrap");
            await lobby.Connect(line[1], port, token).ConfigureAwait(false);
            await lobby.Send(1179651, token, p =>
            {
                p.Octets(Encoding.UTF8.GetBytes(password));
                p.Octets(Encoding.UTF8.GetBytes(account));
                p.Octets(Array.Empty<byte>());
                p.Int(0);
                p.Utf16("");
                p.Utf16("1.8.1");
            }).ConfigureAwait(false);
            var login = await ReadUntil(LoginResult, token).ConfigureAwait(false);
            int result = login.Int();
            if (result == 5)
            {
                await lobby.Send(1179652, token, p =>
                {
                    p.Utf16(name);
                    p.Int(0); p.Int(101); p.Int(201); p.Int(0);
                }).ConfigureAwait(false);
                int created = (await ReadUntil(CreateRoleResult, token).ConfigureAwait(false)).Int();
                if (created != 0)
                    throw new InvalidOperationException($"Role creation failed ({created})");
                login = await ReadUntil(LoginResult, token).ConfigureAwait(false);
                result = login.Int();
            }
            if (result != 0)
                throw new InvalidOperationException($"Login failed ({result})");
            RoleId = login.Int();
            var group = await ReadUntil(EquipGroup, token).ConfigureAwait(false);
            int active = group.Int();
            var loadouts = new Loadout[group.Count(5)];
            for (int index = 0; index < loadouts.Length; index++)
            {
                loadouts[index] = Loadout.Read(group, group.Count(8));
                group.Int(); // star rating follows the slot map
            }
            LoadoutIndex = active >= 0 && active < loadouts.Length ? active : 0;
            Loadouts = loadouts;
            _ = FollowLobby();
        }

        public async Task EnterLobbyRoom(int joinId)
        {
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            waiting.CancelAfter(TimeSpan.FromSeconds(10));
            var request = new TaskCompletionSource<(int Type, WireReader Body)>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref roomRequest, request, null) != null)
                throw new InvalidOperationException("Room request in progress");
            using var cancellation = waiting.Token.Register(() => request.TrySetCanceled());
            try
            {
                if (joinId > 0)
                    await lobby.Send(1245187, waiting.Token, p => { p.Int(joinId); p.Utf16(""); }).ConfigureAwait(false);
                else
                    await lobby.Send(1245185, waiting.Token, p => p.Int(0)).ConfigureAwait(false);
                var reply = await request.Task.ConfigureAwait(false);
                if (reply.Type != (joinId > 0 ? JoinRoomResult : CreateRoomResult))
                    throw new InvalidDataException("Unexpected lobby reply");
                int id = reply.Body.Int();
                if (reply.Type == JoinRoomResult)
                {
                    int result = reply.Body.Int();
                    if (result != 0)
                        throw new InvalidOperationException($"Join room failed ({result})");
                }
                if (id <= 0)
                    throw new InvalidOperationException("The server did not assign a room");
                RoomId = id;
            }
            finally
            {
                Interlocked.CompareExchange(ref roomRequest, null, request);
            }
        }

        public Task Ready() => lobby.Send(1245194, stop.Token, p => { p.Int(1); p.Int(RoomId); });
        public Task Leave() => lobby.Send(1245203, stop.Token, p => p.Int(RoomId));

        private async Task<WireReader> ReadUntil(int expected, CancellationToken token)
        {
            while (true)
            {
                var message = await lobby.Receive(token).ConfigureAwait(false);
                if (message.Type == expected)
                    return message.Body;
                if (message.Type == LobbyHeartbeat)
                    await lobby.Send(LobbyHeartbeat, token).ConfigureAwait(false);
            }
        }

        private async Task FollowLobby()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var message = await lobby.Receive(stop.Token).ConfigureAwait(false);
                    switch (message.Type)
                    {
                        case LobbyHeartbeat:
                            await lobby.Send(LobbyHeartbeat, stop.Token).ConfigureAwait(false);
                            break;
                        case CreateRoomResult:
                        case JoinRoomResult:
                            Volatile.Read(ref roomRequest)?.TrySetResult(message);
                            break;
                        case RoomAddress:
                            await OpenRoom(message.Body).ConfigureAwait(false);
                            break;
                        case FightResult:
                            RoomPacket?.Invoke(message.Type, message.Body);
                            break;
                    }
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        private async Task OpenRoom(WireReader address)
        {
            if (address.Int() != RoomId)
                throw new InvalidDataException("Unexpected room assignment");
            string host = address.Utf16();
            int port = address.Int();
            byte[] token = address.Octets();
            if (address.Int() != 1 || token.Length != 16)
                throw new InvalidDataException("The pilot supports the default Bloodstrike room");
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            connect.CancelAfter(TimeSpan.FromSeconds(10));
            await room.Connect(host, port, connect.Token).ConfigureAwait(false);
            await room.Send(1441893, connect.Token, p =>
            {
                p.Octets(token);
                p.Utf16(account);
                p.Int(RoleId);
            }).ConfigureAwait(false);
            _ = FollowRoom(host, port);
        }

        private async Task FollowRoom(string host, int port)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var message = await room.Receive(stop.Token).ConfigureAwait(false);
                    switch (message.Type)
                    {
                        case 1441894:
                            if (message.Body.Int() != 0)
                                throw new InvalidOperationException("Room rejected the lobby token");
                            await room.Send(1443001, stop.Token, p => p.Int(1)).ConfigureAwait(false);
                            await room.Send(1443001, stop.Token, p => p.Int(2)).ConfigureAwait(false);
                            await room.Send(1443001, stop.Token, p => p.Int(5)).ConfigureAwait(false);
                            await room.Send(1443001, stop.Token, p => p.Int(3)).ConfigureAwait(false);
                            RoomOpened?.Invoke();
                            break;
                        case ViewReady:
                            viewReady = true;
                            break;
                        case PilotDatagrams.Offer:
                            if (viewReady && datagrams == null)
                                _ = FollowDatagrams(host, port, message.Body.Octets());
                            break;
                        case 1441912:
                            await ChooseEquipment().ConfigureAwait(false);
                            break;
                        case 720900:
                            await room.Send(1441911, stop.Token).ConfigureAwait(false);
                            break;
                        case Spawn:
                            if (message.Body.PeekInt() == RoleId)
                                await SelectWeapon(StartingWeaponSlot).ConfigureAwait(false);
                            RoomPacket?.Invoke(message.Type, message.Body);
                            break;
                        case FightEnd:
                            roomFinished = true;
                            RoomPacket?.Invoke(message.Type, message.Body);
                            return;
                        case MotionFrame:
                        case Kill:
                        case Shoot:
                        case WaitRelive:
                        case WeaponChange:
                        case RoundStart:
                        case RoundKills:
                        case ReloadStarted:
                        case ReloadStopped:
                        case AmmoState:
                            RoomPacket?.Invoke(message.Type, message.Body);
                            break;
                    }
                }
            }
            catch (Exception exception)
            {
                Fail(exception);
            }
        }

        public Task ChooseEquipment() => room.Send(1441913, stop.Token, p =>
        {
            p.Int(LoadoutIndex); p.Int(0); p.Compact(0);
        });

        public Task SelectWeapon(int slot) => room.Send(WeaponChange, stop.Token, p =>
        {
            p.Int(RoleId); p.Int(slot); p.Int(-1);
        });

        public async Task Move(int life, int sequence, float strafe, float forward,
            float yaw, float pitch, byte flags, long seen, int shotSequence, long seenNext = -1, int blend = 0)
        {
            Action<WireWriter> move = p =>
            {
                p.Int(life); p.Int(sequence);
                p.Float(strafe); p.Float(forward); p.Float(yaw); p.Float(pitch); p.WriteByte(flags);
            };
            bool viewShot = viewReady && seenNext >= seen;
            int shotType = viewShot ? TimedViewShot : 1443004;
            Action<WireWriter> shot = null;
            if (seen >= 0)
            {
                shot = p =>
                {
                    p.Int(life); p.Int(shotSequence); p.Int(sequence); p.Long(seen);
                    if (viewShot)
                    {
                        p.Long(seenNext); p.Int(blend);
                    }
                };
            }
            var udp = datagrams;
            if (udp != null && await udp.TryMove(life, sequence, move, shotSequence, shotType, shot).ConfigureAwait(false))
                return;
            await room.Send(1443002, stop.Token, move).ConfigureAwait(false);
            if (shot != null)
                await room.Send(shotType, stop.Token, shot).ConfigureAwait(false);
        }

        private async Task FollowDatagrams(string host, int port, byte[] ticket)
        {
            try
            {
                using var udp = new PilotDatagrams(host, port, ticket);
                datagrams = udp;
                udp.Snapshot += body =>
                {
                    Interlocked.Increment(ref udpFrames);
                    RoomPacket?.Invoke(MotionFrame, body);
                };
                udp.ShotReceipt += receipt => ShotReceipt?.Invoke(receipt);
                await udp.Run(stop.Token).ConfigureAwait(false);
            }
            catch (System.Net.Sockets.SocketException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidDataException) { }
            finally
            {
                datagrams = null;
                if (!stop.IsCancellationRequested && !roomFinished)
                {
                    try { await room.Send(1443001, stop.Token, p => p.Int(4)).ConfigureAwait(false); }
                    catch (Exception exception) { Fail(exception); }
                }
            }
        }

        public Task Reload() => room.Send(1441934, stop.Token, p => p.Int(RoleId));
        public Task Relive() => room.Send(1441923, stop.Token);

        private void Fail(Exception exception)
        {
            if (!stop.IsCancellationRequested)
                Closed?.Invoke(exception.Message);
            Dispose();
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            stop.Cancel();
            datagrams?.Dispose();
            room.Dispose();
            lobby.Dispose();
        }
    }
}
