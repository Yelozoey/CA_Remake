using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using AuthorityPilot;
using FishNet.Transporting;
using FishNet.Transporting.Tugboat;
using LiteNetLib.Layers;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private const float RoundOutageSeconds = 3f;
        private RoundOutageLayer roundOutage;
        private float roundOutageAt;
        private Vector3 roundOutageFeet;
        private float roundOutageTravel, roundOutageCorrection;
        private int roundOutageRemoteClip;
        private bool roundOutagePassed;
        private bool RoundOutageVerified => roundOutage == null || roundOutagePassed;

        private void ConfigureRoundOutageProbe(string[] args, Transport transport)
        {
            if (!fullRoundProbe || Probe != "round-target" || !args.Contains("-fishOutageVerify")) return;
            if (transport is not Tugboat tugboat)
                throw new InvalidOperationException("断网验收需要 Tugboat。");
            roundOutage = new RoundOutageLayer();
            tugboat.SetPacketLayer(roundOutage);
        }

        private void TickRoundOutageProbe(BloodstrikePlayer player)
        {
            if (RoundOutageVerified) return;
            var target = player.Combat;
            var shooter = ClientOpponent(player);
            var remote = shooter != null ? shooter.Combat : default;
            float now = Time.unscaledTime;
            if (roundOutageAt == 0)
            {
                if (target.Phase != BloodstrikeRoundPhase.Playing || target.Hp != 73 ||
                    remote.Generation != 1 || remote.Clip <= 26) return;
                roundOutageAt = now;
                roundOutageFeet = player.Motor.Position;
                roundOutageRemoteClip = remote.Clip;
                roundOutage.Begin(RoundOutageSeconds);
                Debug.Log($"[CA Outage] start seconds={RoundOutageSeconds:F1} hp={target.Hp} " +
                    $"score={target.Team0}-{target.Team1} opponentAmmo={remote.Clip}/{remote.Reserve}");
                return;
            }

            float elapsed = now - roundOutageAt;
            if (elapsed < RoundOutageSeconds)
            {
                roundOutageTravel = Mathf.Max(roundOutageTravel, Vector3.Distance(player.Motor.Position, roundOutageFeet));
                return;
            }
            float residual = Vector3.Distance(player.Motor.Position, roundOutageFeet);
            if (target.Phase == BloodstrikeRoundPhase.Playing && target.Generation == 1 && target.Hp == 0 &&
                target.Team0 == 1 && target.Team1 == 0 && target.Clip == 30 && target.Reserve == 60 &&
                remote.Clip < roundOutageRemoteClip && remote.Clip == 26 && remote.Reserve == 60 &&
                roundOutageTravel > 1f && roundOutageCorrection > 1f && residual < .20f &&
                roundOutage.Inbound > 0 && roundOutage.Outbound > 0)
            {
                roundOutagePassed = true;
                Debug.Log($"[CA Outage] PASS recoveredAfterMs={(elapsed - RoundOutageSeconds) * 1000:F0} " +
                    $"inbound={roundOutage.Inbound} outbound={roundOutage.Outbound} " +
                    $"predictedTravel={roundOutageTravel:F3} correction={roundOutageCorrection:F3} residual={residual:F3} " +
                    $"score={target.Team0}-{target.Team1} hp={target.Hp} ammo={target.Clip}/{target.Reserve} " +
                    $"opponentAmmo={remote.Clip}/{remote.Reserve}");
            }
            else if (elapsed > RoundOutageSeconds + 4f)
                Fail($"断网恢复后状态未收敛。hp={target.Hp} score={target.Team0}-{target.Team1} " +
                     $"opponentAmmo={remote.Clip}/{remote.Reserve} travel={roundOutageTravel:F3} " +
                     $"correction={roundOutageCorrection:F3} residual={residual:F3}");
        }

        internal void ReadRoundOutageInput(ref MoveInput input, float yaw)
        {
            if (!RoundOutageVerified && roundOutageAt > 0 && Time.unscaledTime - roundOutageAt < .75f)
                input = new MoveInput(0, Vector2.up, yaw, 0);
        }

        internal void ObserveRoundOutageCorrection(float displacement, Vector3 position)
        {
            if (!RoundOutageVerified && roundOutageAt > 0 && Time.unscaledTime - roundOutageAt >= RoundOutageSeconds &&
                Vector3.Distance(position, roundOutageFeet) < .20f)
                roundOutageCorrection = Mathf.Max(roundOutageCorrection, displacement);
        }

        private sealed class RoundOutageLayer : PacketLayerBase
        {
            private long resumeAt;
            private int inbound, outbound;
            private long received, sent;
            internal long Received => Interlocked.Read(ref received);
            internal long Sent => Interlocked.Read(ref sent);
            internal int Inbound => Volatile.Read(ref inbound);
            internal int Outbound => Volatile.Read(ref outbound);
            private bool Blocking => Stopwatch.GetTimestamp() < Volatile.Read(ref resumeAt);

            public RoundOutageLayer() : base(0) { }

            internal void Begin(float seconds) =>
                Volatile.Write(ref resumeAt, Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency));

            public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
            {
                if (!Blocking) { Interlocked.Add(ref received, length); return; }
                Interlocked.Increment(ref inbound);
                length = 0;
            }

            public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length)
            {
                if (!Blocking) { Interlocked.Add(ref sent, length); return; }
                Interlocked.Increment(ref outbound);
                length = 0;
            }
        }
    }
}
