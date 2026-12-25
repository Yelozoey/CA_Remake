using System.Collections;
using System.Collections.Generic;
using System.IO;
using AuthorityPilot;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private bool visualProbeServer, visualCaptureComplete, visualPistolRequested;
        private float visualMoveAt, visualMoveYaw;
        private readonly HashSet<string> visualMotions = new();

        internal void PrimeVisualMotion(float yaw)
        {
            if (Demo) { Probe = null; patrolHome = null; patrolForward = true; }
            else if (Probe != "visual-actor") return;
            visualMoveYaw = yaw;
            visualMoveAt = Time.unscaledTime + 1f;
        }

        internal void ReadVisualMotion(ref MoveInput input)
        {
            if (Demo && visualMoveAt > 0f && Time.unscaledTime >= visualMoveAt)
            {
                DrivePatrol(ref input);
                return;
            }
            if (Probe != "visual-actor" || visualMoveAt <= 0f) return;
            float age = Time.unscaledTime - visualMoveAt;
            input = age switch
            {
                >= .45f and < .85f => new MoveInput(0, Vector2.up, visualMoveYaw, 4),
                >= .85f and < 1.05f => new MoveInput(0, Vector2.down, visualMoveYaw, 0),
                >= 1.05f and < 1.5f => new MoveInput(0, Vector2.up, visualMoveYaw, 2),
                >= 1.75f and < 2.0f => new MoveInput(0, Vector2.zero, visualMoveYaw, 1),
                _ => new MoveInput(0, Vector2.zero, visualMoveYaw, 0)
            };
        }

        internal bool TickVisualProbe(BloodstrikePlayer actor)
        {
            if (Probe == "visual-actor")
            {
                if (visualMoveAt > 0f && !visualPistolRequested && Time.unscaledTime > visualMoveAt + 2.8f)
                {
                    visualPistolRequested = true;
                    actor.SelectGun(PilotSession.Secondary);
                }
                if (visualPistolRequested && Time.unscaledTime > visualMoveAt + 5f)
                    Pass("remote driver PASS walk run crouch jump inputs");
                return true;
            }
            return Probe == "visual-observer";
        }

        internal void ObserveRemoteMotion(BloodstrikeRemoteVisual visual)
        {
            if (Probe != "visual-observer" || visual.MotionName == null) return;
            var name = visual.MotionName;
            if (name.EndsWith("_S") && visual.PistolShown)
            {
                if (visualMotions.Add("pistol")) Debug.Log($"[CA Remote] original motion={name} group=pistol");
                if (visualMotions.Count == 5 && visualCaptureComplete)
                    Pass("remote visuals PASS walk run crouch jump pistol");
                return;
            }
            if (!name.EndsWith("_L")) return;
            string group = name.StartsWith("Walk_") ? "walk" : name.StartsWith("Run_") ? "run" :
                name.StartsWith("CrouchWalk_") ? "crouch" : name.StartsWith("Jump") ? "jump" : "";
            if (group.Length == 0 || !visualMotions.Add(group)) return;
            if (!visual.HasVisibleSkin)
            {
                Fail("远端角色没有可用的原版蒙皮。");
                return;
            }
            Debug.Log($"[CA Remote] original motion={name} group={group}");
            if (group == "crouch" && captureDirectory != null)
            {
                view.GetComponentInChildren<PilotCharacterContact>()?.CaptureNextFrame(captureDirectory);
                StartCoroutine(CaptureRemote());
            }
        }

        private IEnumerator CaptureRemote()
        {
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(captureDirectory, "remote-character.png"));
            yield return new WaitForSecondsRealtime(.3f);
            visualCaptureComplete = true;
        }
    }
}
