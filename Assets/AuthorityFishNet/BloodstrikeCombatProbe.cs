using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private bool combatProbeServer, testLaneReady, targetObservedHit;
        private BloodstrikePlayer testShooter, testTarget;
        private float testYaw, testPitch;
        private Action pendingCombatAction;
        private float executeCombatActionAt;
        private string captureDirectory;

        private static bool IsProbeRole(string role) =>
            role == "actor" || role == "observer" || role == "shooter" || role == "target" ||
            role == "rewind-shooter" || role == "rewind-target" || role == "round-shooter" || role == "round-target" ||
                role == "visual-actor" || role == "visual-observer" || role == "round-time" || role == "round-disconnect";

        private void ConfigureCombatProbe(string[] args)
        {
            rewindProbeServer = Debug.isDebugBuild && server && args.Contains("-fishRewindVerify");
            visualProbeServer = Debug.isDebugBuild && server && args.Contains("-fishVisualVerify");
            combatProbeServer = Debug.isDebugBuild && server && (rewindProbeServer || args.Contains("-fishCombatVerify") ||
                shortRound || fullRoundProbe || visualProbeServer);
            int flag = Array.IndexOf(args, "-fishCaptureDir");
            if ((Probe != "shooter" && Probe != "visual-observer") || flag < 0) return;
            if (flag + 1 >= args.Length)
                throw new ArgumentException("缺少截图目录。");
            captureDirectory = Path.GetFullPath(args[flag + 1]);
            Directory.CreateDirectory(captureDirectory);
        }

        private void PrepareCombatProbe()
        {
            if (!combatProbeServer || actors.Count != 2 || testLaneReady) return;
            testShooter = actors.Values.First(actor => actor.Team == 0);
            testTarget = actors.Values.First(actor => actor.Team == 1);
            bool workshopLane = false;
            PrepareWorkshop(ref workshopLane);
            if (workshopLane) return;
            if (shortRound || fullRoundProbe || visualProbeServer)
            {
                if (!PlaceExposedTarget()) Fail("无法安排团竞双方对射。");
                return;
            }
            if (ShotTimingProbe && PlaceCoveredTarget(seekEdge: true)) return;
            if (!PlaceCoveredTarget(seekEdge: false))
                Fail("血战回廊中未找到可复现的遮挡验收位置。");
        }

        private bool PlaceCoveredTarget(bool seekEdge)
        {
            var physics = map.GetPhysicsScene();
            var origin = testShooter.CombatEye;
            int angleStep = seekEdge ? 1 : 10;
            for (int angle = 0; angle < 360; angle += angleStep)
            {
                var direction = Quaternion.Euler(0, angle, 0) * Vector3.forward;
                if (!physics.Raycast(origin, direction, out var wall, 7f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore) || wall.distance < 1.5f || Mathf.Abs(wall.normal.y) > .15f)
                    continue;
                float clearYaw = angle;
                if (seekEdge && !FindAdjacentClearRay(physics, origin, angle, wall.distance, out clearYaw))
                    continue;
                var ray = new Ray(origin, direction);
                for (float behind = .65f; behind <= 3f; behind += .4f)
                {
                    if (!FindCombatFloor(physics, origin + direction * (wall.distance + behind), out var covered)) continue;
                    testTarget.PlaceServerPlayer(covered, angle + 180f);
                    Physics.SyncTransforms();
                    var body = testTarget.Regions.Trace(ray,100f);
                    if (!body.Hit || body.Distance <= wall.distance)
                        continue;
                    testLaneReady = true;
                    testYaw = angle;
                    Debug.Log($"[CA Combat] covered fixture wall={wall.distance:F2} target={body.Distance:F2} yaw={testYaw}");
                    if (seekEdge)
                        Debug.Log($"[CA Timing] cover edge blockedYaw={angle} clearYaw={clearYaw:F1} wall={wall.distance:F2} target={body.Distance:F2}");
                    testShooter.SendProbeAim(testShooter.Owner, testYaw, 0f);
                    return true;
                }
            }
            return false;
        }

        private static bool FindAdjacentClearRay(PhysicsScene physics, Vector3 origin, float yaw, float wall, out float clearYaw)
        {
            foreach (float offset in new[] { -2f, 2f, -4f, 4f, -6f, 6f, -8f, 8f })
            {
                var direction = Quaternion.Euler(0, yaw + offset, 0) * Vector3.forward;
                if (physics.Raycast(origin, direction, wall + .4f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                clearYaw = yaw + offset;
                return true;
            }
            clearYaw = yaw;
            return false;
        }

        // Demo only. WallMiddle encloses the map origin. The open cross-lane is north of it.
        private bool PlaceCrossLane()
        {
            var physics = map.GetPhysicsScene();
            if (!FindCombatFloor(physics,new Vector3(-.5f,1.4f,14.6f),out var shooter) ||
                !FindCombatFloor(physics,new Vector3(.45f,1.4f,18.45f),out var target)) return false;
            testShooter.PlaceServerPlayer(shooter,0);
            testTarget.PlaceServerPlayer(target,270);
            Physics.SyncTransforms();
            var eye = testShooter.CombatEye;
            if (physics.Raycast(eye,Vector3.forward,target.z-eye.z,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)) return false;
            testYaw=0;
            testPitch = Mathf.Atan2(target.y+1.04f-eye.y,target.z-eye.z)*Mathf.Rad2Deg;
            if (visualProbeServer)
            {
                testShooter.SendDemoLook(testShooter.Owner,testYaw,testPitch);
                testTarget.SendVisualMotion(testTarget.Owner,270);
            }
            else
            {
                testShooter.SendProbeAim(testShooter.Owner,testYaw,testPitch);
                testTarget.SendProbeMotion(testTarget.Owner,270);
            }
            Debug.Log($"[CA Stage] cross-lane observer={shooter} runner={target}");
            return true;
        }

        private bool PlaceExposedTarget()
        {
            if (Demo) return PlaceCrossLane();
            var physics = map.GetPhysicsScene();
            var origin = testShooter.CombatEye;
            for (float distance = 2.2f; distance < 6f; distance += .8f)
            for (int angle = 0; angle < 360; angle += 15)
            {
                var outward = Quaternion.Euler(0, angle, 0) * Vector3.forward;
                if (!FindCombatFloor(physics, origin + outward * distance, out var feet)) continue;
                var towards = feet + Vector3.up * 1.1f - origin;
                var direction = towards.normalized;
                if (physics.Raycast(origin, direction, towards.magnitude + .1f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                float motionYaw = 0;
                if ((rewindProbeServer || visualProbeServer) && !TryRewindMotion(physics, feet, outward, out motionYaw)) continue;
                testTarget.PlaceServerPlayer(feet, angle + 180f);
                Physics.SyncTransforms();
                var body = testTarget.Regions.Trace(new Ray(origin,direction),towards.magnitude+.45f);
                if (!body.Hit) continue;
                testYaw = angle;
                testPitch = Mathf.Asin(direction.y) * Mathf.Rad2Deg;
                Debug.Log($"[CA Combat] exposed fixture target={body.Distance:F2} yaw={testYaw} pitch={testPitch:F1}");
                if (Demo && visualProbeServer) testShooter.SendDemoLook(testShooter.Owner, testYaw, testPitch);
                else testShooter.SendProbeAim(testShooter.Owner, testYaw, testPitch);
                if (rewindProbeServer)
                    testTarget.SendProbeMotion(testTarget.Owner, motionYaw);
                if (visualProbeServer)
                    testTarget.SendVisualMotion(testTarget.Owner, motionYaw);
                return true;
            }
            return false;
        }

        private static bool FindCombatFloor(PhysicsScene physics, Vector3 eye, out Vector3 feet)
        {
            feet = default;
            if (!physics.Raycast(eye + Vector3.up * .55f, Vector3.down, out var floor, 2.5f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) || floor.normal.y < .85f)
                return false;
            feet = floor.point + Vector3.up * .02f;
            if (Mathf.Abs(eye.y - feet.y - 1.4f) > .32f) return false;
            return physics.OverlapCapsule(feet + Vector3.up * .37f, feet + Vector3.up * 1.34f, .32f,
                new Collider[1], Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) == 0;
        }

        internal void RecordCombatShot(BloodstrikePlayer actor, ShotResult result, int targetHp,
            Ray ray, float obstructionDistance)
        {
            if (!testLaneReady || actor != testShooter) return;
            var frame = actor.Combat;
            Debug.Log($"[CA Combat] server shot={frame.ShotSerial} slot={frame.Slot} result={result} ammo={frame.Clip}/{frame.Reserve} targetHp={targetHp}");
            var reportedHit = testTarget.Regions.Trace(ray,100f);
            float body = reportedHit.Hit ? reportedHit.Distance : -1f;
            Debug.Log($"[CA Combat] shot ray origin={ray.origin} target={testTarget.Motor.Position} body={body:F2} map={obstructionDistance:F2}");
            if (frame.ShotSerial == 1 && result == ShotResult.Wall && targetHp == 100 && !PlaceExposedTarget())
                Fail("血战回廊中未找到无遮挡的命中验收位置。");
        }

        internal void StartProbeShots(BloodstrikePlayer actor, float yaw, float pitch)
        {
            bool handled = false;
            WorkshopAim(yaw, pitch, ref handled);
            StressAim(yaw, pitch, ref handled);
            if (handled) return;
            if (Probe == "visual-observer")
            {
                view?.AimDirectProbe(yaw, pitch);
                return;
            }
            if (Probe == "rewind-shooter")
            {
                PrimeRewindProbe(actor, yaw, pitch);
                return;
            }
            if (Probe == "round-shooter")
            {
                roundProbeAim = true;
                if (fullRoundProbe)
                {
                    roundProbeAimLife++;
                    roundProbeAimAt = Time.unscaledTime;
                    roundProbeFireAt = roundProbeAimAt + .6f;
                }
                testYaw = yaw;
                testPitch = pitch;
                view?.AimDirectProbe(yaw, pitch);
                return;
            }
            if (Probe != "shooter") return;
            bool first = testShooter == null;
            testShooter = actor;
            testYaw = yaw;
            testPitch = pitch;
            view?.AimDirectProbe(yaw, pitch);
            if (first)
                ScheduleCombat(() => actor.Fire(testYaw, testPitch), 1f);
        }

        internal bool TickCombatProbe(BloodstrikePlayer actor)
        {
            if (Probe != "shooter") return Probe == "target";
            if (pendingCombatAction != null && Time.unscaledTime >= executeCombatActionAt)
            {
                var send = pendingCombatAction;
                pendingCombatAction = null;
                send();
            }
            return true;
        }

        private void ScheduleCombat(Action action, float delay)
        {
            pendingCombatAction = action;
            executeCombatActionAt = Time.unscaledTime + delay;
        }

        private void ObserveCombatProbe(CombatFrame previous, CombatFrame current)
        {
            if (Probe == "target")
            {
                if (current.Hp == 73) targetObservedHit = true;
                if (targetObservedHit && current.Hp == 53 && current.Phase == BloodstrikeRoundPhase.Finished)
                    Pass("target damage PASS health=100→73→53");
                return;
            }
            if (Probe != "shooter" || testShooter == null) return;
            try
            {
                if (current.ShotSerial != previous.ShotSerial)
                {
                    switch (current.ShotSerial)
                    {
                        case 1:
                            RequireShot(current, ShotResult.Wall, 29, 60);
                            VerifyPresentation(403061, "Fire", current);
                            ScheduleCombat(() => testShooter.Fire(testYaw, testPitch), .65f);
                            break;
                        case 2:
                            RequireShot(current, ShotResult.Hit, 28, 60);
                            VerifyPresentation(403061, "Fire", current);
                            ScheduleCombat(testShooter.Reload, .45f);
                            break;
                        case 3:
                            RequireShot(current, ShotResult.Hit, 9, 30);
                            VerifyPresentation(105021, "Fire", current);
                            CaptureCombat("g17-fire", "Fire");
                            ScheduleCombat(() => testShooter.SelectGun(11), .75f);
                            break;
                    }
                }
                if (current.Reloading && !previous.Reloading)
                {
                    VerifyPresentation(403061, "Reload", current);
                    CaptureCombat("ak47-reload", "Reload");
                }
                if (previous.Reloading && !current.Reloading && current.Slot == 11 && current.ShotSerial == 2)
                {
                    if (current.Clip != 30 || current.Reserve != 58)
                        throw new InvalidOperationException($"换弹后弹药错误 {current.Clip}/{current.Reserve}");
                    Debug.Log("[CA Combat] reload PASS AK47 ammo=30/58");
                    ScheduleCombat(() => testShooter.SelectGun(12), .3f);
                }
                if (previous.Slot != current.Slot && current.Slot == 12)
                {
                    if (current.Clip != 10 || current.Reserve != 30)
                        throw new InvalidOperationException("G17 初始弹药错误。");
                    VerifyPresentation(105021, "TakeIn", current);
                    ScheduleCombat(() => testShooter.Fire(testYaw, testPitch), .65f);
                }
                if (previous.Slot == 12 && current.Slot == 11 && current.ShotSerial == 3)
                {
                    if (current.Clip != 30 || current.Reserve != 58)
                        throw new InvalidOperationException("换枪返回后 AK47 弹药错误。");
                    VerifyPresentation(403061, "TakeIn", current);
                    ScheduleCombat(() => Pass("shooter combat PASS cover hit reload switch AK47=30/58 G17=9/30"), 1f);
                }
            }
            catch (Exception error) { Fail(error.Message); }
        }

        private static void RequireShot(CombatFrame frame, ShotResult result, int clip, int reserve)
        {
            if ((ShotResult)frame.LastShot != result || frame.Clip != clip || frame.Reserve != reserve)
                throw new InvalidOperationException($"第 {frame.ShotSerial} 发期望 {result} {clip}/{reserve}，实际 {(ShotResult)frame.LastShot} {frame.Clip}/{frame.Reserve}");
        }

        private void VerifyPresentation(int item, string action, CombatFrame frame)
        {
            if (view == null) return;
            if (!view.CheckDirectPresentation(item, action, frame.Clip, frame.Reserve))
                throw new InvalidOperationException($"第一人称枪械、手部动画或 HUD 状态不匹配 item={item} action={action}");
            Debug.Log($"[CA Combat] presentation PASS item={item} action={action} handBones=38 hudAmmo={frame.Clip}/{frame.Reserve}");
        }

        private void CaptureCombat(string file, string action)
        {
            if (captureDirectory != null && view != null)
                StartCoroutine(CaptureAnimatedPose(file, action));
        }

        private IEnumerator CaptureAnimatedPose(string file, string action)
        {
            Vector3 initial = view.DirectHandPose();
            float delay = Mathf.Min(action == "Reload" ? .65f : .12f, view.DirectWeaponClipDuration(action) * .4f);
            yield return new WaitForSecondsRealtime(delay);
            yield return new WaitForEndOfFrame();
            if (view == null || Vector3.Distance(initial, view.DirectHandPose()) < .005f)
            {
                Fail($"第一人称手部没有随 {action} 动画更新。");
                yield break;
            }
            Debug.Log($"[CA Combat] hand pose PASS action={action} elapsed={delay:F3}");
            ScreenCapture.CaptureScreenshot(Path.Combine(captureDirectory, file + ".png"));
        }
    }
}
