using System;
using System.Collections.Generic;
using AuthorityPilot;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Transporting;
using FishNet.Transporting.Tugboat;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer
    {
        private Vector3 demoAuthority;

        public struct DemoShot
        {
            public uint Serial, ServerTick, Request;
            public int Part, LivePart, HistoryPart;
            public uint LiveTick;
            public byte LiveMotion, PastMotion;
            public float LiveYaw, HistoryYaw;
            public Vector3 Origin, Direction, Live, History;
            public float LiveHeight, HistoryHeight, Age, Distance;
            public bool Rewound, LiveHit, HistoryValid, HistoryHit, LiveOnly;
            public byte Outcome;
            public int Health;
            public BloodstrikeShotView Stamp;
        }

        internal void ReportDemoShot(BloodstrikePlayer target, ShotResult result, bool rewound,
            BloodstrikePose pose, double age, BloodstrikeShotView stamp, Ray ray, float distance, uint tick, bool historyValid, bool liveOnly, uint request, int part)
        {
            int livePart = target.Regions.Trace(ray,distance).Part;
            int pastPart = historyValid ? target.Regions.Trace(ray,distance,stamp).Part : 0;
            ReceiveDemoShot(Owner, new DemoShot {
                LivePart = livePart, HistoryPart = pastPart,
                PastMotion = pose.Motion, LiveTick = target.Regions.SampleTick, LiveMotion = target.Regions.Motion,
                Serial = Combat.ShotSerial, ServerTick = tick, Request = request, Part = part, LiveYaw = target.facing, HistoryYaw = pose.Yaw, Stamp = stamp, Origin = ray.origin,
                Direction = ray.direction, Live = target.Motor.Position, LiveHeight = target.Motor.BodyHeight,
                HistoryValid = historyValid, LiveOnly = liveOnly,
                HistoryHit = pastPart != 0,
                History = pose.Feet, HistoryHeight = pose.Height, Rewound = rewound,
                Age = double.IsFinite(age) ? (float)(age * 1000) : -1,
                LiveHit = livePart != 0, Outcome = (byte)result,
                Distance = distance, Health = target.Combat.Hp
            });
        }

        [TargetRpc]
        private void ReceiveDemoShot(NetworkConnection conn, DemoShot shot) =>
            BloodstrikeSession.Instance.InspectShot(shot);

        [TargetRpc]
        internal void SendDemoLook(NetworkConnection conn, float yaw, float pitch) =>
            BloodstrikeSession.Instance.LookAtPatrol(yaw, pitch);

        [ServerRpc]
        internal void SetDemoNetwork(byte index)
        {
            var room = BloodstrikeSession.Instance;
            if (!room.Demo || Team != 0 || index > 3) return;
            room.ApplyDemoNetwork(index);
            ConfirmDemoNetwork(Owner, index);
        }

        [TargetRpc]
        private void ConfirmDemoNetwork(NetworkConnection conn, byte index) =>
            BloodstrikeSession.Instance.ApplyDemoNetwork(index);
    }

    public sealed partial class BloodstrikeSession
    {
        internal bool Demo { get; private set; }
        private BloodstrikePlayer demoOwner;
        private RoundOutageLayer demoLayer;
        private Vector3? patrolHome;
        private bool patrolForward;
        private byte preset;
        private float sampleAt, rxRate, txRate, cutUntil, resumeTime, introStart;
        private long rx, tx;
        private int page = 4, selected = -1;
        private bool visible = true, waitingForPose;
        private Vector3 authority;
        private float correction, peak, recovery;
        private uint authorityTick;
        private readonly List<BloodstrikePlayer.DemoShot> shots = new();
        private readonly float[] corrections = new float[96];
        private int samples;

        private void ConfigureDemo(string[] args, Transport transport)
        {
            if (Array.IndexOf(args, "-fishDemo") < 0) return;
            if (!Debug.isDebugBuild || Application.platform != RuntimePlatform.WindowsPlayer ||
                bindAddress != Loopback || serverAddress != Loopback || Probe != null || WeakSample ||
                transport is not Tugboat tugboat)
                throw new ArgumentException("演示仅支持 Windows 开发版回环。");
            Demo = true;
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            if (server)
            {
                combatProbeServer = rewindProbeServer = true;
                return;
            }
            Probe = Application.isBatchMode ? "rewind-target" : "rewind-shooter";
            if (Application.isBatchMode) return;
            demoLayer = new RoundOutageLayer();
            tugboat.SetPacketLayer(demoLayer);
            sampleAt = Time.unscaledTime;
            ConfigureRecording(args);
        }

        private void StartPatrol()
        {
            rewindProbeServer = false;
            visualProbeServer = true;
            if (!PlaceExposedTarget()) Debug.LogWarning("[CA Demo] patrol lane unavailable");
        }

        internal void LookAtPatrol(float yaw, float pitch)
        {
            if (Demo && view != null && (resumeTime == 0 || Time.unscaledTime - resumeTime < .25f)) view.AimDirectProbe(yaw, pitch);
        }

        private void DrivePatrol(ref MoveInput input)
        {
            var feet = demoOwner.Motor.Position;
            patrolHome ??= feet;
            float along = Vector3.Dot(feet - patrolHome.Value, Quaternion.Euler(0, visualMoveYaw, 0) * Vector3.forward);
            if (along >= 2.15f) patrolForward = false;
            if (along <= .03f) patrolForward = true;
            input = new MoveInput(0, patrolForward ? Vector2.up : Vector2.down, visualMoveYaw, 0);
        }

        private void ResumeDemo()
        {
            Probe = null;
            resumeTime = Time.unscaledTime;
            view.ResumeDirectInput();
            view.EnableDirectBattle(demoOwner.SelectGun, demoOwner.Reload, demoOwner.ReadWindowsFire);
            Debug.Log("[CA Demo] live controls");
            if (shots.Count >= 3) BeginTour(true);
        }

        internal void InspectShot(BloodstrikePlayer.DemoShot shot)
        {
            if (!Demo) return;
            echo?.Commit(shot.Request,shots.Count);
            echoUntil = Time.unscaledTime + 1.65f;
            if (shots.Count == 32)
            {
                shots.RemoveAt(3); // keep the three opening examples available
                if (selected >= 3) selected = Mathf.Max(3, selected - 1);
            }
            shots.Add(shot);
            if (shots.Count == 3 && resumeTime > 0) BeginTour(true);
            Debug.Log($"[CA Demo] shot={shot.Serial} outcome={(BloodstrikePlayer.ShotResult)shot.Outcome} live={shot.LiveHit} rewind={shot.Rewound} age={shot.Age:F1} hp={shot.Health} liveOnly={shot.LiveOnly} historyHit={shot.HistoryHit} part={shot.Part}");
        }

        internal void InspectReplay(Vector3 before, Vector3 after, Vector3 state, uint tick)
        {
            ObserveVisualCorrection(before, after);
            if (OnStage && replayAge >= 64)
            {
                if((before-after).magnitude>cutShift)
                {
                    cutShift=(before-after).magnitude;
                    lostFeet=before;
                }
                cutResidual=Vector3.Distance(after,state);
            }
            if (demoLayer == null) return;
            authority = state;
            authorityTick = tick;
            correction = Vector3.Distance(before, after);
            corrections[samples++ % corrections.Length] = correction;
            peak = Mathf.Max(peak, correction);
        }

        internal void ApplyDemoNetwork(byte index)
        {
            if (!Demo || index > 3) return;
            preset = index;
            if (!server && !tourActive)
            {
                toast = index switch { 0 => "恢复本地网络", 1 => "轻度弱网", 2 => "重度弱网", _ => "随机网络抖动" };
                toastUntil = Time.unscaledTime + 1.2f;
            }
            weakSocketSimulation = true;
            weakSocketDelay = index == 0 ? 0 : index == 2 ? 80 : 40;
            weakSocketLoss = index == 0 ? 0 : index == 1 ? 2 : index == 2 ? 5 : 0;
            StartWeakSocketSimulation();
        }

        private void DemoKey(int key)
        {
            if (key == 1) visible = !visible;
            if (key >= 2 && key <= 4)
            {
                visible = true;
                page = key;
                selected = -1;
            }
            if (resumeTime <= 0 || waitingForPose) return;
            if (key == 4 && !tourActive && shots.Count >= 3 && recordPath == null)
            { BeginTour(true); return; }
            if (key == 12 && recordPath == null) { BeginTour(); return; }
            if (key >= 7 && key <= 11) ToggleFeature(key);
            if (key == 5) demoOwner.SetDemoNetwork((byte)((preset + 1) % 4));
            if (!tourActive && (key == 7 || key == 9 || key == 10))
            {
                toast = key==7 ? (Prediction ? "已开启本地预测" : "已关闭本地预测") :
                    key==9 ? (AllowRewind ? "已开启射击回溯" : "按实时位置判定") : (Smooth ? "镜头平滑校正" : "镜头立即校正");
                toastUntil = Time.unscaledTime + .95f;
            }
            if (key == 6)
            {
                visible = true;
                page = 2;
                peak = recovery = 0;
                Array.Clear(corrections, 0, corrections.Length);
                waitingForPose = true;
                cutUntil = Time.unscaledTime + RoundOutageSeconds;
                demoLayer.Begin(RoundOutageSeconds);
                Debug.Log("[CA Demo] cut 3s");
            }
        }

        private void Update()
        {
            if (!Demo || demoLayer == null || demoOwner == null || view == null) return;
            float now = Time.unscaledTime;
            if (Input.GetKeyDown(KeyCode.Tab)) { details = !details; visible = true; }
            var other = ClientOpponent(demoOwner);
            if (other != null && introStart == 0) introStart = now;
            if (introStart > 0 && resumeTime == 0 && now - introStart > 14f)
            {
                Debug.LogWarning("[CA Demo] intro incomplete, resuming manual controls");
                ResumeDemo();
            }
            for (int k = 1; k <= 12; k++)
                if (Input.GetKeyDown((KeyCode)((int)KeyCode.F1 + k - 1)))
                {
                    if (tourActive && recordPath == null) { StopTour(); break; }
                    DemoKey(k);
                }
            if (correctionTestPending && now - correctionTestAt > 1.2f) correctionTestPending = false;
            if (!tourActive && page == 4 && shots.Count > 0)
            {
                if (Input.GetKeyDown(KeyCode.LeftArrow))
                    selected = Mathf.Max(0, (selected < 0 ? shots.Count - 1 : selected) - 1);
                if (Input.GetKeyDown(KeyCode.RightArrow) && selected >= 0 && ++selected >= shots.Count)
                    selected = -1;
            }
            if (waitingForPose && now > cutUntil && other != null && other.SincePoseMs < (now - cutUntil) * 1000)
            {
                recovery = (now - cutUntil) * 1000;
                waitingForPose = false;
                Debug.Log($"[CA Demo] first fresh pose after cut={recovery:F0}ms dropped={demoLayer.Inbound}/{demoLayer.Outbound}");
            }
            if (now - sampleAt >= .5f)
            {
                long received = demoLayer.Received, sent = demoLayer.Sent;
                rxRate = (received - rx) / (now - sampleAt) / 1024;
                txRate = (sent - tx) / (now - sampleAt) / 1024;
                sampleAt = now;
                rx = received;
                tx = sent;
            }
            SampleVisualTrace();
            UpdateTour(now);
        }
    }
}
