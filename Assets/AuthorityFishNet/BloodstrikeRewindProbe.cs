using System;
using AuthorityPilot;
using UnityEngine;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private enum RewindStep { Waiting, CoverReady, ViewMoving, SendExpired, Finished }
        private bool rewindProbeServer, motionOriginSet, movingShotInput;
        private RewindStep rewindStep;
        private float rewindActionAt, rewindMotionAt, rewindMotionYaw, targetCheckAt;
        private uint coveredEpoch;
        private Vector3 motionOrigin;
        private BloodstrikeShotView movingShotView;
        private float movingShotYaw, movingShotPitch;
        private int weakRewindExpectedHp = 100;
        internal bool RewindProbeServer => rewindProbeServer;

        private static bool TryRewindMotion(PhysicsScene physics, Vector3 feet, Vector3 outward, out float yaw)
        {
            var across = Vector3.Cross(Vector3.up, outward);
            foreach (var direction in new[] { across, -across })
            {
                var bottom = feet + Vector3.up * .38f;
                var top = feet + Vector3.up * 1.32f;
                if (physics.CapsuleCast(bottom, top, .33f, direction, out _, 1.75f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                if (!FindCombatFloor(physics, feet + direction * 1.7f + Vector3.up * 1.4f, out var end) ||
                    Mathf.Abs(end.y - feet.y) > .27f)
                    continue;
                yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                return true;
            }
            yaw = 0;
            return false;
        }

        private void PrimeRewindProbe(BloodstrikePlayer actor, float yaw, float pitch)
        {
            testShooter = actor;
            testYaw = yaw;
            testPitch = pitch;
            view?.AimDirectProbe(yaw, pitch);
            if (rewindStep == RewindStep.Waiting)
            {
                rewindStep = RewindStep.CoverReady;
                rewindActionAt = Time.unscaledTime + (Demo ? 2f : 1.4f);
            }
            else if (rewindStep == RewindStep.Finished)
            {
                rewindStep = RewindStep.ViewMoving;
            }
        }

        internal void PrimeRewindMotion(float yaw)
        {
            if (Probe != "rewind-target") return;
            rewindMotionYaw = yaw;
            rewindMotionAt = Time.unscaledTime + (Demo ? 2.1f : .8f);
        }

        internal void ReadRewindProbeInput(ref MoveInput input)
        {
            if (Probe == "rewind-shooter")
            {
                if (movingShotInput)
                {
                    movingShotInput = false;
                    input = Demo ? new MoveInput(0,Vector2.zero,movingShotYaw,0) : new MoveInput(0, Vector2.right, movingShotYaw, 4);
                }
                else if (rewindStep == RewindStep.ViewMoving)
                    input = new MoveInput(0, Vector2.zero, testYaw, (byte)(Demo ? 0 : 2));
                return;
            }
            if (Probe != "rewind-target" || rewindMotionAt <= 0) return;
            float age = Time.unscaledTime - rewindMotionAt;
            input = new MoveInput(0, age >= 0 && age <= .65f ? Vector2.up : Vector2.zero, rewindMotionYaw, 0);
        }

        internal bool TickRewindProbe(BloodstrikePlayer actor)
        {
            if (Probe == "rewind-target")
            {
                if (targetCheckAt > 0f && Time.unscaledTime >= targetCheckAt)
                {
                    if (actor.Combat.Hp == weakRewindExpectedHp)
                        Pass($"rewind target PASS finalHp={actor.Combat.Hp}");
                    else Fail($"回溯目标生命错误 {actor.Combat.Hp}");
                }
                return true;
            }
            if (Probe != "rewind-shooter") return false;
            var remote = ClientOpponent(actor);
            if (remote == null || remote.PresentedView.Earlier == 0) return true;
            float now = Time.unscaledTime;
            switch (rewindStep)
            {
                case RewindStep.CoverReady when now >= rewindActionAt && remote.HasFreshProbeView:
                    coveredEpoch = remote.PresentedPose.Epoch;
                    rewindStep = RewindStep.Finished;
                    Debug.Log($"[CA Rewind] fired cover tick={actor.TimeManager.LocalTick} view={remote.PresentedView.Tick:F2}");
                    actor.FireAt(testYaw, testPitch, remote.PresentedView);
                    break;
                case RewindStep.ViewMoving:
                    if (remote.PresentedPose.Epoch == coveredEpoch || !remote.HasFreshProbeView) break;
                    if (!motionOriginSet)
                    {
                        motionOrigin = remote.PresentedPose.Feet;
                        motionOriginSet = true;
                    }
                    var movement = remote.PresentedPose.Feet - motionOrigin;
                    movement.y = 0f;
                    if (movement.sqrMagnitude < .45f * .45f ||
                        remote.PresentedView.Earlier == remote.PresentedView.Later ||
                        remote.PresentedView.Blend == 0 || remote.PresentedView.Blend == ushort.MaxValue)
                        break;
                    // Test the displayed torso while the latest pose continues moving across the ray.
                    var aimPoint = remote.PresentedPose.Feet + Vector3.up * 1.25f - movement.normalized * .045f;
                    if (Demo && remote.EchoSource != null)
                    {
                        foreach (var region in remote.EchoSource.Regions)
                            if (region.Part == 2) { aimPoint=region.Bone.TransformPoint(region.Center); break; }
                    }
                    var delta = aimPoint - actor.CombatEye;
                    var direction = delta.normalized;
                    movingShotYaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                    movingShotPitch = Mathf.Asin(direction.y) * Mathf.Rad2Deg;
                    movingShotView = remote.PresentedView;
                    Debug.Log($"[CA Rewind] aimed at rendered pose ticks={movingShotView.Earlier}/{movingShotView.Later} blend={movingShotView.Blend}");
                    view?.AimDirectProbe(movingShotYaw, movingShotPitch);
                    movingShotInput = true;
                    rewindStep = RewindStep.Finished;
                    if (ShotTimingProbe)
                        Debug.Log($"[CA Timing] view target={remote.ObjectId} earlier={movingShotView.Earlier} " +
                                  $"later={movingShotView.Later} blend={movingShotView.Blend} clock={remote.ProbePresentedAt}");
                    actor.FireAt(movingShotYaw, movingShotPitch, movingShotView);
                    break;
                case RewindStep.SendExpired when now >= rewindActionAt:
                    rewindStep = RewindStep.Finished;
                    actor.FireAt(movingShotYaw, movingShotPitch, movingShotView);
                    break;
            }
            return true;
        }

        private void ObserveRewindProbe(CombatFrame previous, CombatFrame current)
        {
            if (Probe == "rewind-target")
            {
                if (!Demo && !WeakSample && current.Hp < 100 && previous.Hp == 100)
                { weakRewindExpectedHp = current.Hp; targetCheckAt = Time.unscaledTime + .85f; }
                return;
            }
            if (Probe != "rewind-shooter" || current.ShotSerial == previous.ShotSerial) return;
            var outcome = (ShotResult)current.LastShot;
            switch (current.ShotSerial)
            {
                case 1 when outcome == ShotResult.Wall:
                    break;
                case 2 when Demo || WeakSample || outcome == ShotResult.Hit:
                    rewindStep = RewindStep.SendExpired;
                    rewindActionAt = Time.unscaledTime + (Demo ? .42f : .32f);
                    break;
                case 3 when Demo:
                    ResumeDemo();
                    break;
                case 3 when (WeakSample || outcome != ShotResult.Hit) && current.Clip == 27:
                    Pass("rewind shooter PASS static cover moving view and expired view");
                    break;
                default:
                    Fail($"回溯客户端第 {current.ShotSerial} 发结果错误 {outcome}。");
                    break;
            }
        }

        internal void FinishWeakRewindSample(int expectedHp)
        {
            if (!WeakSample || Probe != "rewind-target") return;
            weakRewindExpectedHp = expectedHp;
            targetCheckAt = Time.unscaledTime + .85f;
        }

        internal void RecordRewindShot(BloodstrikePlayer shooter, BloodstrikePlayer target, ShotResult outcome,
            bool rewound, BloodstrikePose pose, uint admittedAt, uint now, double viewAgeSeconds, BloodstrikeShotView stamp, Ray ray, float wallDistance,
            uint inputTick, bool historyValid, bool liveOnly, uint request, int part)
        {
            if (Demo && shooter == testShooter && target != null)
            {
                shooter.ReportDemoShot(target, outcome, rewound, pose, viewAgeSeconds, stamp, ray, wallDistance, now, historyValid, liveOnly, request, part);
                if (shooter.Combat.ShotSerial == 3) StartPatrol();
                return;
            }
            if (!rewindProbeServer || shooter != testShooter || target == null) return;
            var liveHit = target.Regions.Trace(ray,wallDistance).Hit;
            double tickAge = (admittedAt - stamp.Tick) * network.TimeManager.TickDelta * 1000;
            double age = double.IsFinite(viewAgeSeconds) ? viewAgeSeconds * 1000 : tickAge;
            uint shot = shooter.Combat.ShotSerial;
            var eyeMotion = shooter.CombatEye - ray.origin;
            float eyeLift = eyeMotion.y;
            eyeMotion.y = 0f;
            float shooterStep = eyeMotion.magnitude;
            Debug.Log($"[CA Rewind] shot={shot} rewound={rewound} result={outcome} liveWouldHit={liveHit} viewAgeMs={age:F1} " +
                      $"queueTicks={now - admittedAt} targetHp={target.Combat.Hp} inputTick={inputTick} shooterStep={shooterStep:F3} " +
                      $"eyeLift={eyeLift:F3} tickAgeMs={tickAge:F1} serverTimeKnown={double.IsFinite(viewAgeSeconds)}");
            if (WeakSample)
            {
                var expected = target.Regions.Trace(ray,wallDistance,rewound ? stamp : default);
                bool hit = expected.Hit;
                int expectedHp = Mathf.Max(0,weakRewindExpectedHp-expected.Damage(26));
                bool sequenceOk = shot switch
                {
                    1 => outcome == ShotResult.Wall && target.Combat.Hp == 100,
                    2 => shooterStep > .06f && eyeLift > .06f && stamp.Earlier < stamp.Later,
                    3 => age > 200 && !rewound,
                    _ => false
                };
                if (!sequenceOk || (outcome == ShotResult.Hit) != hit || target.Combat.Hp != expectedHp)
                    Fail($"弱网射击样本第 {shot} 发的判定、动作或生命不一致。");
                weakRewindExpectedHp = expectedHp;
                if (shot == 3) target.SendWeakRewindSampleResult(target.Owner, expectedHp);
                return;
            }
            var unblocked = target.Regions.Trace(ray,100f,rewound ? stamp : default);
            if (shot == 2) weakRewindExpectedHp = Mathf.Max(0,100 - unblocked.Damage(26));
            bool valid = shot switch
            {
                1 => outcome == ShotResult.Wall && target.Combat.Hp == 100 && unblocked.Hit && unblocked.Distance > wallDistance,
                2 => rewound && outcome == ShotResult.Hit && !liveHit && target.Combat.Hp == weakRewindExpectedHp &&
                    shooterStep > .06f && eyeLift > .06f &&
                    stamp.Earlier < stamp.Later && stamp.Blend > 0 && stamp.Blend < ushort.MaxValue,
                3 => !rewound && outcome != ShotResult.Hit && age > 200.0 && target.Combat.Hp == weakRewindExpectedHp,
                _ => false
            };
            if (!valid)
                Fail($"服务端回溯验收第 {shot} 发失败。");
        }
    }
}
