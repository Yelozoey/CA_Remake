using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using AuthorityPilot;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Object;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession : MonoBehaviour
    {
        private const string Loopback = "127.0.0.1";
        private static readonly Vector3[] Spawns =
        {
            new(22.47f, .20f, 9.78f), new(-16.57f, .20f, -8.36f)
        };
        [SerializeField] private NetworkManager network;
        [SerializeField] private NetworkObject playerPrefab;
        [SerializeField] private PilotGame battleViewPrefab;
        [SerializeField] private TextAsset originalProbes;
        [SerializeField] private Material originalProbeArms;
        private readonly Dictionary<NetworkConnection, int> occupied = new();
        private readonly Dictionary<NetworkConnection, BloodstrikePlayer> actors = new();
        private readonly int[] score = new int[2];
        private uint endTick;
        private Scene map;
        private PilotGame view;
        private BloodstrikeProtocol protocol;
        private ushort port = 27025;
        private string serverAddress = Loopback;
        private string bindAddress = Loopback;
        private string status = "载入血战回廊";
        private bool server, starting, ready;
        private bool touchVerification, touchMoveObserved, touchTurnObserved, touchFireObserved;
        private float lastTouchYaw;
        internal static BloodstrikeSession Instance { get; private set; }
        internal string Probe { get; private set; }
        internal BloodstrikeLegacyProbes LegacyProbes { get; private set; }
        internal bool ImmediateWeaponFeedback => view != null && view.ImmediateWeaponFeedback;

        partial void ConfigureStress(string[] args);
        partial void StartStress(BloodstrikePlayer player);
        partial void ObserveAuthority(bool active);
        partial void StressAim(float yaw, float pitch, ref bool handled);
        partial void ConfigureBenchmark(string[] args, Transport transport);
        partial void StartBenchmark(BloodstrikePlayer player);
        partial void BenchmarkInput(ref MoveInput input);
        partial void ConfigureWorkshop(string[] args);
        partial void StartWorkshop(BloodstrikePlayer player);
        partial void PrepareWorkshop(ref bool handled);
        partial void WorkshopAim(float yaw, float pitch, ref bool handled);
        partial void WorkshopInput(ref MoveInput input);
        partial void WorkshopCombat(BloodstrikePlayer.CombatFrame previous, BloodstrikePlayer.CombatFrame current);
        partial void DrawWorkshop();

        private async void Start()
        {
            Instance = this;
            Application.runInBackground = true;
            try
            {
                var args = LaunchArguments();
                server = args.Contains("-fishServer");
                // Network I/O is frame-driven. Gameplay still advances at exactly 30 Hz.
                Application.targetFrameRate = Application.platform == RuntimePlatform.WindowsPlayer || !server ? 120 : 60;
                // Optional Windows test profile. Leave the original quality preset alone by default.
                if (!server && !Application.isBatchMode && Application.platform == RuntimePlatform.WindowsPlayer &&
                    args.Contains("-fishHighRefresh")) QualitySettings.vSyncCount = 0;
                if (battleViewPrefab == null)
                    throw new InvalidOperationException("FishNet 入口缺少战斗视图预制体。");
                int portFlag = Array.IndexOf(args, "-fishPort");
                if (portFlag >= 0 && (portFlag + 1 == args.Length ||
                        !ushort.TryParse(args[portFlag + 1], out port) || port == 0))
                    throw new ArgumentException("UDP 端口须在 1 到 65535 之间。");
                serverAddress = ReadAddress(args, "-fishAddress", Application.isMobilePlatform ? "10.0.2.2" : Loopback);
                bindAddress = ReadAddress(args, "-fishBind", Loopback);
                int probeFlag = Array.IndexOf(args, "-fishProbe");
                if (probeFlag >= 0)
                {
                    if (!Debug.isDebugBuild || probeFlag + 1 == args.Length ||
                        !IsProbeRole(args[probeFlag + 1]))
                        throw new ArgumentException("无效的验收角色。");
                    Probe = args[probeFlag + 1];
                    float probeTimeout = args.Contains("-fishFullRoundVerify") ? 220f : Probe == "round-disconnect" ? 110f : 35f;
                    Invoke(nameof(ProbeTimeout), probeTimeout);
                }
                var loading = SceneManager.LoadSceneAsync(1, LoadSceneMode.Additive);
                while (!loading.isDone) await System.Threading.Tasks.Task.Yield();
                map = SceneManager.GetSceneByBuildIndex(1);
                SceneManager.SetActiveScene(map);
                PilotWindowsVisuals windowsVisuals = null;
                foreach (var root in map.GetRootGameObjects())
                {
                    if (root.TryGetComponent<PilotWindowsVisuals>(out var profile)) windowsVisuals = profile;
                    foreach (var camera in root.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
                    foreach (var listener in root.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
                    var lightmap = root.GetComponent<PilotLegacyLightmap>();
                    if (lightmap != null) lightmap.Apply();
                }
                if (!server && !Application.isBatchMode)
                    LegacyProbes = new BloodstrikeLegacyProbes(originalProbes, windowsVisuals);
                ready = true;
                status = $"UDP {serverAddress}:{port}";
                network.TimeManager.SetTickRate(BloodstrikeProtocol.TickRate);
                // FishNet reapplies its own process caps on connect, after Application.targetFrameRate.
                if (Application.platform == RuntimePlatform.WindowsPlayer)
                {
                    network.ServerManager.SetFrameRate(120);
                    network.ClientManager.SetFrameRate(120);
                }
                if (network.ServerManager.GetAuthenticator() != null)
                    throw new InvalidOperationException("已有其他房间握手组件，无法确认协议版本。");
                protocol = network.gameObject.AddComponent<BloodstrikeProtocol>();
                network.ServerManager.SetAuthenticator(protocol);
                if (!protocol.Initialized) throw new InvalidOperationException("房间版本检查未初始化。");
#if UNITY_EDITOR || DEBUG
                if (!server && Application.isBatchMode && bindAddress == Loopback && serverAddress == Loopback &&
                    args.Contains("-fishProtocolMismatch"))
                    protocol.ClientRevision = BloodstrikeProtocol.Revision - 1;
#endif
                ConfigureWeakSample(args);
                ConfigureRound(args);
                network.SceneManager.OnClientLoadedStartScenes += SpawnPlayer;
                network.ServerManager.OnRemoteConnectionState += OnRemoteConnection;
                network.ServerManager.OnServerConnectionState += OnServerState;
                network.ClientManager.OnClientConnectionState += OnClientState;
                ConfigureCombatProbe(args);
                touchVerification = Debug.isDebugBuild && Application.isMobilePlatform && args.Contains("-fishTouchVerify");
                var transport = network.TransportManager.Transport;
                ConfigureRoundOutageProbe(args, transport);
                ConfigureDemo(args, transport);
                ConfigureBenchmark(args, transport);
                ConfigureStress(args);
                ConfigureWorkshop(args);
                transport.SetServerBindAddress(bindAddress, IPAddressType.IPv4);
                transport.SetMaximumClients(2);
                if (server)
                {
                    if (!network.ServerManager.StartConnection(port))
                        throw new InvalidOperationException("无法启动本机 UDP 服务端。");
                }
                else if (args.Contains("-fishClient") || Probe != null)
                    Join();
            }
            catch (Exception error) { Fail(error.Message); }
        }

        private void Join()
        {
            if (!IsIpv4(serverAddress))
            {
                status = "请输入有效的 IPv4 地址";
                return;
            }
            starting = true;
            status = "正在连接服务端";
            if (!network.ClientManager.StartConnection(serverAddress, port))
                Fail("UDP 连接启动失败。");
        }

        private void OnServerState(ServerConnectionStateArgs state)
        {
            if (state.ConnectionState == LocalConnectionState.Started)
            {
                StartWeakSocketSimulation();
                Debug.Log($"[CA FishNet] server UDP ready address={bindAddress}:{port} tickRate={network.TimeManager.TickRate} frameCap={Application.targetFrameRate}");
            }
        }

        private void OnClientState(ClientConnectionStateArgs state)
        {
            if (state.ConnectionState == LocalConnectionState.Started)
            {
                StartWeakSocketSimulation();
                Debug.Log($"[CA FishNet] UDP client started address={serverAddress}:{port}");
            }
            if (state.ConnectionState != LocalConnectionState.Stopped) return;
            network.TimeManager.OnUpdate -= SampleLocalFrame;
            if (Demo && demoLayer != null) { Application.Quit(); return; }
            if (view != null) Destroy(view.gameObject);
            view = null;
            Cursor.lockState = CursorLockMode.None;
            starting = false;
            if (protocol != null && protocol.Rejected)
            {
                status = "协议不匹配，请使用同一版客户端和服务端。";
                if (Application.isBatchMode) { Debug.Log("[CA Protocol] incompatible session closed"); Application.Quit(2); }
                return;
            }
            status = "已离开本机房间";
            if (RejoinAfterDisconnectProbe()) return;
            if (roundProbeReturning)
            {
                Pass($"round PASS role={Probe} returned-to-lobby");
            }
            else if (Probe != null) Fail("验收客户端提前断开。");
        }

        private void SpawnPlayer(NetworkConnection conn, bool asServer)
        {
            if (!asServer || occupied.ContainsKey(conn)) return;
            if (Phase == BloodstrikeRoundPhase.Finished)
            {
                conn.Disconnect(false);
                return;
            }
            int slot = occupied.Values.Contains(0) ? 1 : 0;
            if (occupied.Values.Contains(slot)) return;
            occupied.Add(conn, slot);
            var player = Instantiate(playerPrefab, Spawns[slot], Quaternion.Euler(0, slot == 0 ? 270 : 90, 0));
            var motor = player.GetComponent<BloodstrikePlayer>();
            motor.Team = slot;
            actors.Add(conn, motor);
            network.ServerManager.Spawn(player, conn, map);
            network.SceneManager.AddOwnerToDefaultScene(player);
            Debug.Log($"[CA FishNet] server spawn client={conn.ClientId} slot={slot} position={Spawns[slot]} count={occupied.Count}");
            StartRoundIfReady();
            PrepareCombatProbe();
        }

        private void OnRemoteConnection(NetworkConnection conn, RemoteConnectionStateArgs state)
        {
            if (state.ConnectionState != RemoteConnectionState.Stopped) return;
            occupied.Remove(conn);
            actors.Remove(conn);
            RemovePlayerFromRound();
        }

        internal void AttachView(BloodstrikePlayer player)
        {
            if (Demo || TrackCorrection) demoOwner = player;
            if (Application.isBatchMode) return;
            view = Instantiate(battleViewPrefab);
            SceneManager.MoveGameObjectToScene(view.gameObject, SceneManager.GetSceneByBuildIndex(0));
            view.StartDirectMovementReview(map, player.Motor, player.transform.eulerAngles.y,
                () => network.ClientManager.StopConnection(), liveInput: Probe == null);
            view.UseLegacyLighting(LegacyProbes, originalProbeArms);
            if (Demo && demoLayer != null)
            {
                echo = view.BattleCamera.gameObject.AddComponent<BloodstrikeEchoView>();
                echo.Bind(this);
            }
            bool windowsInput = Probe == null && Application.platform == RuntimePlatform.WindowsPlayer;
            view.EnableDirectBattle(player.SelectGun, player.Reload, windowsInput ? player.ReadWindowsFire : null);
            if (Application.platform == RuntimePlatform.WindowsPlayer)
                network.TimeManager.OnUpdate += SampleLocalFrame;
            StartBenchmark(player);
            StartStress(player);
            StartWorkshop(player);
        }

        private void SampleLocalFrame()
        {
            if (view != null) view.SampleDirectFrame();
        }

        private void OnDestroy()
        {
            if (network != null && network.TimeManager != null)
                network.TimeManager.OnUpdate -= SampleLocalFrame;
            if (Instance == this) Instance = null;
        }

        internal void PreviewLocalWeapon(int slot) => view.PreviewDirectWeapon(slot);
        internal void PresentLocalFire() => view.PresentLocalDirectFire();

        internal MoveInput ReadInput(float yaw)
        {
            var input = view != null ? view.ReadDirectMovementInput() : new MoveInput(0, Vector2.zero, yaw, 0);
            BenchmarkInput(ref input);
            WorkshopInput(ref input);
            if (!touchVerification) return input;
            float turn = Mathf.DeltaAngle(lastTouchYaw, input.Yaw);
            lastTouchYaw = input.Yaw;
            if (input.Axis.sqrMagnitude <= .09f) return input;
            if (!touchMoveObserved)
            {
                touchMoveObserved = true;
                Debug.Log($"[CA Touch] move={input.Axis}");
            }
            if (!touchTurnObserved && view != null && view.HasMoveAndLookTouches && Mathf.Abs(turn) >= .5f)
            {
                touchTurnObserved = true;
                Debug.Log($"[CA Touch] dual move={input.Axis} turn={turn:F2}");
            }
            return input;
        }

        internal bool ReadFire(out float yaw, out float pitch)
        {
            yaw = pitch = 0f;
            bool pressed = view != null && view.ReadDirectFire(out yaw, out pitch);
            if (pressed && touchVerification && !touchFireObserved)
            {
                touchFireObserved = true;
                Debug.Log("[CA Touch] fire input");
            }
            return pressed;
        }

        internal int RemainingSeconds
        {
            get
            {
                if (Phase == BloodstrikeRoundPhase.Finished) return finishedSeconds;
                if (endTick == 0) return -1;
                return Mathf.CeilToInt(Math.Max(0L, (long)endTick - network.TimeManager.LocalTick) /
                    (float)network.TimeManager.TickRate);
            }
        }

        internal int Score(int side) => score[side];

        internal BloodstrikePlayer OtherPlayer(BloodstrikePlayer player)
        {
            foreach (var other in actors.Values)
                if (other != player) return other;
            return null;
        }

        internal BloodstrikePlayer ClientOpponent(BloodstrikePlayer player)
        {
            foreach (var obj in network.ClientManager.Objects.Spawned.Values)
            {
                var other = obj.GetComponent<BloodstrikePlayer>();
                if (other != null && other != player) return other;
            }
            return null;
        }

        internal void PresentCombat(BloodstrikePlayer.CombatFrame previous, BloodstrikePlayer.CombatFrame current, int previewSlot)
        {
            if (current.Generation == 0) return;
            if (touchVerification && current.ShotSerial != previous.ShotSerial)
                Debug.Log($"[CA Touch] server ammo={current.Clip}/{current.Reserve}");
            if (view != null)
            {
                ObserveAuthority(true);
                view.SetDirectBattleState(current.Generation, current.Team == 0 ? 101 : 201, current.Slot, previewSlot,
                    current.Clip, current.Reserve, current.Hp, current.Team0, current.Team1, current.Seconds,
                    current.Phase == BloodstrikeRoundPhase.Finished, current.Winner, current.Team);
                if (current.Generation == previous.Generation && current.ShotSerial != previous.ShotSerial)
                    view.ConfirmDirectFire(current.LastShot == (byte)BloodstrikePlayer.ShotResult.Hit);
                if (current.Reloading && !previous.Reloading)
                    view.PresentDirectReload();
                ObserveAuthority(false);
            }
            WorkshopCombat(previous, current);
            ObserveCombatProbe(previous, current);
            ObserveRewindProbe(previous, current);
            ObserveRoundProbe(previous, current);
        }

        private void OnGUI()
        {
            DrawWorkshop();
            if (Demo && view != null && demoOwner != null) DrawNetDemo();
            if (server || view != null || Application.isBatchMode) return;
            GUILayout.BeginArea(new Rect(24, 24, 330, 135), GUI.skin.box);
            GUILayout.Label("Bloodstrike / FishNet");
            if (!starting && Application.isMobilePlatform)
                serverAddress = GUILayout.TextField(serverAddress, 15).Trim();
            GUILayout.Label(status);
            GUI.enabled = ready && !starting;
            if (GUILayout.Button("Join local server")) Join();
            GUI.enabled = true;
            GUILayout.EndArea();
        }

        private static string ReadAddress(string[] args, string option, string fallback)
        {
            int flag = Array.IndexOf(args, option);
            if (flag < 0) return fallback;
            if (flag + 1 < args.Length && IsIpv4(args[flag + 1])) return args[flag + 1];
            throw new ArgumentException($"{option} 需要有效的 IPv4 地址。");
        }

        private static bool IsIpv4(string text) =>
            IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork;

        private static string[] LaunchArguments()
        {
            var args = Environment.GetCommandLineArgs();
#if UNITY_ANDROID && !UNITY_EDITOR
            var activity = UnityEngine.Android.AndroidApplication.currentActivity;
            using var intent = activity?.Call<AndroidJavaObject>("getIntent");
            if (intent == null) return args;
            var options = new List<string>(args);
            string address = intent.Call<string>("getStringExtra", "fishAddress");
            if (!string.IsNullOrEmpty(address)) { options.Add("-fishAddress"); options.Add(address); }
            int portExtra = intent.Call<int>("getIntExtra", "fishPort", 0);
            if (portExtra > 0) { options.Add("-fishPort"); options.Add(portExtra.ToString()); }
            if (intent.Call<bool>("getBooleanExtra", "fishClient", false)) options.Add("-fishClient");
            if (intent.Call<bool>("getBooleanExtra", "fishTouchVerify", false)) options.Add("-fishTouchVerify");
            string probeExtra = intent.Call<string>("getStringExtra", "fishProbe");
            if (Debug.isDebugBuild && !string.IsNullOrEmpty(probeExtra)) { options.Add("-fishProbe"); options.Add(probeExtra); }
            return options.ToArray();
#else
            return args;
#endif
        }

        internal void Fail(string reason)
        {
            starting = false;
            status = reason;
            Debug.LogError($"[CA FishNet] {reason}");
            if (Application.isBatchMode || Probe != null) Application.Quit(2);
        }

        private void ProbeTimeout() => Fail($"验收超时（{Probe}）。");

        internal void Pass(string evidence)
        {
            Probe = null;
            CancelInvoke(nameof(ProbeTimeout));
            Debug.Log($"[CA FishNet] {evidence}");
            Application.Quit(0);
        }
    }
}
