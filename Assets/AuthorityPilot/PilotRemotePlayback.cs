using System;
using System.Collections.Generic;
using UnityEngine;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private const double DefaultPlaybackDelayMs = 40.0;
        private const double ViewTravelBudgetMs = 140.0;
        private const int BlendSteps = 1000;
        private readonly List<RemoteFrame> remotePlayback = new List<RemoteFrame>(12);
        private double playbackMs = -1;
        private bool fixedUdpBuffer;
        private double playbackDelayMs = DefaultPlaybackDelayMs, playbackRttMs = -1;
        private double playbackBehindLatestMs;

        private readonly struct RemotePose
        {
            public readonly int Life;
            public readonly Vector3 Position;
            public readonly float Heading, Height;

            public RemotePose(int life, Vector3 position, float heading, float height)
            {
                Life = life;
                Position = position;
                Heading = heading;
                Height = height;
            }
        }

        private sealed class RemoteFrame
        {
            public readonly long Stamp;
            public readonly double Received = Time.realtimeSinceStartupAsDouble;
            public readonly Dictionary<int, RemotePose> Poses = new Dictionary<int, RemotePose>();

            public RemoteFrame(long stamp) => Stamp = stamp;
        }

        private void EnqueueRemoteFrame(RemoteFrame frame)
        {
            remotePlayback.Add(frame);
            if (remotePlayback.Count > 12)
                remotePlayback.RemoveAt(0);
        }

        private void PresentRemotePlayback()
        {
            if (remotePlayback.Count == 0)
                return;
            RemoteFrame latest = remotePlayback[remotePlayback.Count - 1];
            double elapsedMs = (Time.realtimeSinceStartupAsDouble - latest.Received) * 1000;
            playbackRttMs = session.UdpRoundTripMs;
            playbackDelayMs = !fixedUdpBuffer && playbackRttMs >= 0
                ? Math.Max(0, Math.Min(DefaultPlaybackDelayMs, ViewTravelBudgetMs - playbackRttMs))
                : DefaultPlaybackDelayMs;
            double goal = Math.Min(latest.Stamp, latest.Stamp + elapsedMs - playbackDelayMs);
            double speed = 1250.0 + 250.0 * (1.0 - playbackDelayMs / DefaultPlaybackDelayMs);
            double advance = Time.unscaledDeltaTime * speed;
            playbackMs = Math.Max(Math.Max(remotePlayback[0].Stamp, playbackMs),
                Math.Min(goal, playbackMs + advance));

            while (remotePlayback.Count > 1 && remotePlayback[1].Stamp <= playbackMs)
                remotePlayback.RemoveAt(0);
            RemoteFrame lower = remotePlayback[0];
            RemoteFrame upper = remotePlayback.Count > 1 ? remotePlayback[1] : lower;
            int blend = upper == lower || upper.Stamp - lower.Stamp > 200 ? 0 : Mathf.Clamp(
                (int)Math.Floor((playbackMs - lower.Stamp) * BlendSteps / (upper.Stamp - lower.Stamp)), 0, BlendSteps - 1);
            float fraction = blend / (float)BlendSteps;

            present.Clear();
            foreach (var (role, pose) in lower.Poses)
            {
                if (blend > 0 && upper.Poses.TryGetValue(role, out RemotePose next) && next.Life == pose.Life)
                    DrawRemote(role, Vector3.LerpUnclamped(pose.Position, next.Position, fraction),
                        Mathf.LerpAngle(pose.Heading, next.Heading, fraction), Mathf.Lerp(pose.Height, next.Height, fraction));
                else
                    DrawRemote(role, pose.Position, pose.Heading, pose.Height);
            }
            RemoveAbsentRemotes();
            displayedFrame = lower.Stamp;
            displayedNextFrame = blend > 0 ? upper.Stamp : lower.Stamp;
            displayedBlend = blend;
            playbackBehindLatestMs = latest.Stamp - (lower.Stamp + (upper.Stamp - lower.Stamp) * (double)fraction);
        }

        private void ClearRemotePlayback()
        {
            remotePlayback.Clear();
            playbackMs = -1;
            playbackDelayMs = DefaultPlaybackDelayMs;
            playbackRttMs = -1;
            playbackBehindLatestMs = 0;
        }
    }
}
