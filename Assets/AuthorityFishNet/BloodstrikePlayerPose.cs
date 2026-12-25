using System;
using AuthorityPilot;
using FishNet.Object;
using FishNet.Transporting;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer
    {
        internal const int PoseInterval = SnapshotWindow.PublishInterval;
        internal const double RenderDelayTicks = PoseClock.BaseDelay;
        internal const double MaxRewindSeconds = SnapshotWindow.MaximumSeconds;
        private readonly BloodstrikePoseHistory poseHistory = new();
        internal readonly PoseClock Playback = new();
        private BloodstrikePose previousPose;
        private uint poseEpoch;
        private bool publishPoseImmediately = true;
        private uint latestReceivedTick;
        private double latestReceivedAt, lastPresentedTick;
        internal BloodstrikePose LatestPose { get; private set; }
        internal float SincePoseMs => (float)(Time.unscaledTimeAsDouble - latestReceivedAt) * 1000;
        internal BloodstrikePose PresentedPose { get; private set; }
        internal BloodstrikeShotView PresentedView { get; private set; }
        internal long ProbePresentedAt { get; private set; }

        // The probe waits out local frame stalls before testing a shot meant to use fresh history.
        internal bool HasFreshProbeView => PresentedView.Earlier != 0 &&
            (latestReceivedTick - PresentedView.Tick) * TimeManager.TickDelta +
            (Time.unscaledTimeAsDouble - latestReceivedAt) <= .125;

        private void PublishPose()
        {
            UpdateRegions();
            uint tick = TimeManager.LocalTick;
            if (!publishPoseImmediately && tick % PoseInterval != 0) return;
            publishPoseImmediately = false;
            var pose = new BloodstrikePose
            {
                Tick = tick, Epoch = poseEpoch, Feet = Motor.Position, Yaw = facing, Height = Motor.BodyHeight,
                Flags = Motor.MovementFlags, Motion = Regions.Motion
            };
            if (poseHistory.Append(pose, Time.realtimeSinceStartupAsDouble))
            {
                if (BloodstrikeSession.Instance.ShotTimingProbe)
                    Debug.Log($"[CA Timing] publish target={ObjectId} tick={tick} clock={BloodstrikeSession.ShotTimingClock()}");
                Regions.Publish();
                ReceivePose(pose);
            }
        }

        [ObserversRpc(ExcludeOwner = true)]
        private void ReceivePose(BloodstrikePose pose, Channel channel = Channel.Unreliable)
        {
            bool reset = LatestPose.Epoch != pose.Epoch || pose.Tick > LatestPose.Tick &&
                pose.Tick - LatestPose.Tick > SnapshotWindow.MaxSpan;
            if (!poseHistory.Append(pose, discontinuity: reset)) return;
            previousPose = LatestPose;
            Playback.Receive(pose.Tick, Time.unscaledTimeAsDouble, TimeManager.TickDelta, reset);
            LatestPose = pose;
            latestReceivedTick = pose.Tick;
            latestReceivedAt = Time.unscaledTimeAsDouble;
            if (BloodstrikeSession.Instance.ShotTimingProbe)
                Debug.Log($"[CA Timing] receive target={ObjectId} tick={pose.Tick} clock={BloodstrikeSession.ShotTimingClock()}");
            if (reset) lastPresentedTick = 0;
        }

        private void AdvancePoseEpoch()
        {
            poseEpoch++;
            publishPoseImmediately = true;
        }

        private bool PresentPose(out BloodstrikePose earlier, out BloodstrikePose later)
        {
            var session = BloodstrikeSession.Instance;
            double desired = Playback.Sample(session.ActiveBuffer, Time.unscaledTimeAsDouble, TimeManager.TickDelta, lastPresentedTick);
            if (!poseHistory.TrySample(desired, out earlier, out later, out var blend)) return false;
            PresentedPose = BloodstrikePose.Interpolate(earlier, later, blend);
            PresentedView = new BloodstrikeShotView
            {
                TargetId = ObjectId, Earlier = earlier.Tick, Later = later.Tick, Blend = blend
            };
            lastPresentedTick = PresentedView.Tick;
            transform.SetPositionAndRotation(PresentedPose.Feet, Quaternion.Euler(0f, PresentedPose.Yaw, 0f));
            if (session.ShotTimingProbe) ProbePresentedAt = BloodstrikeSession.ShotTimingClock();
            return true;
        }

        private HistoryDecision Rewind(BloodstrikeShotView view, uint now, double admittedAt,
            out BloodstrikePose pose, out double ageSeconds)
        {
            pose = default;
            ageSeconds = double.NaN;
            var verdict = SnapshotWindow.CheckReference(view.TargetId, ObjectId, view.Earlier, view.Later, now);
            if (verdict != HistoryDecision.Valid) return verdict;
            if (!poseHistory.TryGet(view.Earlier, out var earlier, out double earlierAt) ||
                !poseHistory.TryGet(view.Later, out var later, out double laterAt))
                return HistoryDecision.Missing;
            verdict = SnapshotWindow.CheckTimes(earlier.Epoch, later.Epoch, poseEpoch,
                earlierAt, laterAt, view.Blend, admittedAt, out ageSeconds);
            if (verdict == HistoryDecision.Valid)
                pose = BloodstrikePose.Interpolate(earlier, later, view.Blend);
            return verdict;
        }
    }
}
