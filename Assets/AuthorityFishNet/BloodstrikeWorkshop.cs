#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using AuthorityPilot;
using UnityEngine;
using UnityEngine.SceneManagement;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        internal int BindCount { get; private set; }
        internal int RigBuilds { get; private set; }

        partial void ObserveBinding(bool created)
        {
            BindCount++;
            if (created) RigBuilds++;
        }
    }
}

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer
    {
        partial void ObserveOutgoing(MoveCommand command) =>
            BloodstrikeSession.Instance.ObserveWorkshopCommand(command);

        internal double LastReceiptMs => reservations.LastLatencyMs;
    }

    // Recorded by a live graphical client. The second process supplies movement, never hit results.
    // Inputs enter through exactly the same frame and tick paths as normal play.
    public sealed partial class BloodstrikeSession
    {
        private bool workshop, workshopReady, workshopPlaying;
        private BloodstrikePlayer presenter, partner;
        private double workshopStart;
        private float workshopYaw, workshopPitch;
        private int workshopStep, walkTick, motionBytes, actionBytes, motionSamples;
        private int enterDraws, enterReplays, enterBinds, reloadCancels, reloadFinishes;
        private int acknowledged, observedHits;
        private float remoteMin, remoteMax, largestPoseGap;
        private double feedbackAt, lastReceipt;
        private List<string> workshopTrace;
        private const double WorkshopDuration = 43;
        private double WorkshopSeconds => Time.unscaledTimeAsDouble - workshopStart;

        partial void ConfigureWorkshop(string[] args)
        {
            if (Array.IndexOf(args, "-fishWorkshop") < 0) return;
            if (Application.platform != RuntimePlatform.WindowsPlayer || serverAddress != Loopback ||
                bindAddress != Loopback || Demo || Probe != null || stressQa || benchmarkLayer != null ||
                combatProbeServer || !WeakSample || !weakSocketSimulation)
                throw new ArgumentException("Workshop requires a dedicated Windows developer loopback session and socket simulation.");
            workshop = true;
            combatProbeServer = server;
            if (!server && !Application.isBatchMode)
            {
                Debug.Log($"[CA Workshop] targetHz={Application.targetFrameRate} vsync={QualitySettings.vSyncCount} buffer={ActiveBuffer}");
                ConfigureRecording(args, () => workshopPlaying, () => !workshopPlaying, () => WorkshopSeconds);
            }
        }

        partial void PrepareWorkshop(ref bool handled)
        {
            if (!workshop) return;
            handled = true;
            var physics = map.GetPhysicsScene();
            if (!FindCombatFloor(physics, new Vector3(0, 1.4f, 14.6f), out var near) ||
                !FindCombatFloor(physics, new Vector3(0, 1.4f, 18.45f), out var far))
            {
                Fail("无法在演示区放置两名玩家。");
                return;
            }
            testShooter.PlaceServerPlayer(near, 0);
            testTarget.PlaceServerPlayer(far, 180);
            Physics.SyncTransforms();
            var eye = testShooter.CombatEye;
            float pitch = Mathf.Atan2(far.y + 1.08f - eye.y, far.z - eye.z) * Mathf.Rad2Deg;
            testLaneReady = true;
            testShooter.SendProbeAim(testShooter.Owner, 0, pitch);
            testTarget.SendProbeAim(testTarget.Owner, 180, 0);
            Debug.Log($"[CA Workshop] placed players={near} {far}");
        }

        partial void WorkshopAim(float yaw, float pitch, ref bool handled)
        {
            if (!workshop) return;
            handled = true;
            if (workshopReady) return;
            workshopReady = true;
            workshopYaw = yaw;
            workshopPitch = pitch;
            workshopStart = Time.unscaledTimeAsDouble + 1.4;
            view?.AimDirectProbe(yaw, pitch);
        }

        partial void StartWorkshop(BloodstrikePlayer player)
        {
            if (!workshop) return;
            presenter = player;
            view.ProbeInput = new PilotGame.PlaybackProbe();
            StartCoroutine(RunWorkshop());
        }

        partial void WorkshopInput(ref MoveInput input)
        {
            if (!workshop || !workshopReady) return;
            // Each participant walks a bounded number of ticks in each direction. No teleports.
            bool peer = Application.isBatchMode;
            int limit = peer ? 7 : 3;
            int cycle = peer ? 80 : 60;
            int direction = 0;
            double now = WorkshopSeconds;
            if (now >= (peer ? 11.1 : 11.5) && walkTick < 2 * cycle)
            {
                int phase = walkTick++ % cycle;
                if (phase < limit) direction = 1;
                else if (phase >= cycle / 4 && phase < cycle / 4 + 2 * limit) direction = -1;
                else if (phase >= cycle * 3 / 4 && phase < cycle * 3 / 4 + limit) direction = 1;
            }
            input = new MoveInput(0, Vector2.right * direction, workshopYaw, 0);
        }

        internal void ObserveWorkshopCommand(MoveCommand command)
        {
            if (!workshopPlaying) return;
            if (command.Shot != 0)
            {
                actionBytes = MeasureCommand(command);
                LogStep("submit", command.Shot, actionBytes);
            }
            else if (command.Axis.sqrMagnitude > 0)
            {
                if (motionSamples++ == 0)
                {
                    motionBytes = MeasureCommand(command);
                    LogStep("move", 0, motionBytes);
                }
            }
        }

        partial void WorkshopCombat(CombatFrame previous, CombatFrame current)
        {
            if (!workshopPlaying) return;
            if (current.WeaponSelection != previous.WeaponSelection) LogStep("select_ack");
            if (current.ShotSerial != previous.ShotSerial)
            {
                acknowledged++;
                if (current.LastShot == (byte)ShotResult.Hit) observedHits++;
                lastReceipt = presenter.LastReceiptMs;
                LogStep("receipt", current.LastAccepted, 0, lastReceipt);
            }
            if (current.Reloading == previous.Reloading) return;
            if (current.Reloading) LogStep("reload_begin");
            else if (current.WeaponSelection != previous.WeaponSelection)
            {
                reloadCancels++;
                LogStep("reload_cancel");
            }
            else
            {
                reloadFinishes++;
                LogStep("reload_finish");
            }
        }

        private void LogStep(string name, uint request = 0, int bytes = 0, double receipt = 0)
        {
            var state = presenter.Combat;
            var pose = partner.LatestPose;
            var rendered = partner.PresentedPose;
            string row = FormattableString.Invariant($"{WorkshopSeconds * 1000:F0},{name},{Time.frameCount},{request},{state.Slot},{state.Clip},{state.Reserve},{partner.Combat.Hp},{bytes},{receipt:F1},{view.RigBuilds},{view.BindCount - enterBinds},{pose.Tick},{pose.Feet.x:F3},{rendered.Feet.x:F3},{presenter.Motor.Position.x:F3},{Scripted.FireCount},{Scripted.AckFire},{Scripted.ReloadCount},{state.WeaponSelection}");
            workshopTrace.Add(row);
            if (name != "sample") Debug.Log($"[CA Workshop] {row}");
        }

        private static readonly (double at, KeyCode key)[] WorkshopActions =
        {
            (1.55, KeyCode.Alpha2), (3.95, KeyCode.Alpha1), (6.4, KeyCode.Alpha2), (8.6, KeyCode.Alpha1),
            (19.1, KeyCode.Mouse0), (23.6, KeyCode.Mouse0), (26.2, KeyCode.Mouse0),
            (28.4, KeyCode.R), (29.9, KeyCode.Alpha2), (31.3, KeyCode.Alpha1),
            (33.7, KeyCode.R), (34, KeyCode.R), (34.25, KeyCode.R), (34.55, KeyCode.R)
        };

        private void WorkshopAction(KeyCode key)
        {
            if (key == KeyCode.Mouse0)
            {
                // The player and the peer can drift a little under packet loss. Use what was rendered.
                Vector3 aim = partner.PresentedPose.Feet + Vector3.up * 1.08f - presenter.CombatEye;
                workshopYaw = Mathf.Atan2(aim.x, aim.z) * Mathf.Rad2Deg;
                workshopPitch = Mathf.Atan2(aim.y, new Vector2(aim.x, aim.z).magnitude) * Mathf.Rad2Deg;
                view.AimDirectProbe(workshopYaw, workshopPitch);
                Scripted.Click = true;
                LogStep("press");
                return;
            }
            Scripted.Key = key;
            LogStep(key == KeyCode.R ? "reload_request" : "select_request");
        }

        private void WorkshopMotion(string action)
        {
            if (action == "Fire")
            {
                feedbackAt = WorkshopSeconds;
                LogStep("local_fire", (uint)Scripted.FireCount);
            }
            else if (action == "TakeIn") LogStep("local_draw");
            else if (action == "Reload") LogStep("reload_motion");
        }

        private IEnumerator RunWorkshop()
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 25;
            while (!workshopReady || WorkshopSeconds < 0 || presenter.Combat.Phase != BloodstrikeRoundPhase.Playing ||
                (partner = ClientOpponent(presenter)) == null || partner.PresentedView.Earlier == 0)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    Debug.LogError("[CA Workshop] missing live partner, aim or snapshots");
                    Application.Quit(2);
                    yield break;
                }
                yield return null;
            }
            workshopStart = Time.unscaledTimeAsDouble;
            workshopPlaying = true;
            enterBinds = view.BindCount;
            enterDraws = Scripted.DrawCount;
            enterReplays = Scripted.AckDraw;
            Scripted.Motion = WorkshopMotion;
            workshopTrace = new List<string>(520);
            workshopTrace.Add("ms,event,frame,request,slot,clip,reserve,targetHp,payloadBytes,receiptMs,rigs,switches,poseTick,latestX,renderedX,localX,localFires,authorityFires,reloads,selection");
            remoteMin = remoteMax = partner.PresentedPose.Feet.x;
            LogStep("begin");
            double nextSample = 0;
            while (WorkshopSeconds < WorkshopDuration)
            {
                double seconds = WorkshopSeconds;
                if (workshopStep < WorkshopActions.Length && seconds >= WorkshopActions[workshopStep].at)
                    WorkshopAction(WorkshopActions[workshopStep++].key);
                if (seconds >= nextSample)
                {
                    nextSample = seconds + .095;
                    float remoteX = partner.PresentedPose.Feet.x;
                    remoteMin = Mathf.Min(remoteMin, remoteX);
                    remoteMax = Mathf.Max(remoteMax, remoteX);
                    largestPoseGap = Mathf.Max(largestPoseGap, Mathf.Abs(partner.LatestPose.Feet.x - remoteX));
                    LogStep("sample");
                }
                yield return null;
            }
            Scripted.Motion = null;
            view.AssertPresentationActive();
            bool clientPass = view.RigBuilds == 2 && view.BindCount - enterBinds == 6 &&
                Scripted.DrawCount - enterDraws == 6 && enterReplays == Scripted.AckDraw;
            bool networkPass = motionSamples == 24 && motionBytes > 0 && actionBytes > motionBytes &&
                remoteMax - remoteMin > .8f && largestPoseGap > .06f && lastReceipt > 0;
            bool battlePass = acknowledged == 3 && observedHits == 3 && Scripted.FireCount == 3 &&
                Scripted.AckFire == 0 && Scripted.ReloadCount == 2 && reloadCancels == 1 && reloadFinishes == 1 &&
                presenter.Combat.WeaponSelection == 6 && view.MatchQaAmmo == (11, "30/57") &&
                partner.Combat.Hp > 0 && partner.Combat.Hp < 100;
            bool pass = clientPass && networkPass && battlePass;
            LogStep(pass ? "pass" : "fail");
            if (recordPath != null)
                File.WriteAllLines(Path.Combine(recordPath, "events.csv"), workshopTrace);
            Debug.Log($"[CA Workshop] client={clientPass} network={networkPass} combat={battlePass} built={view.RigBuilds} binds={view.BindCount - enterBinds} inputs={motionSamples} motion={motionBytes} action={actionBytes} range={remoteMax - remoteMin:F2} poseGap={largestPoseGap:F2} shots={acknowledged} hits={observedHits} ammo={view.MatchQaAmmo.Text}");
            workshopPlaying = false;
            yield return null;
            Debug.Log($"[CA Workshop] tour complete pass={pass}");
            Application.Quit(pass ? 0 : 1);
        }
    }
}
#endif
