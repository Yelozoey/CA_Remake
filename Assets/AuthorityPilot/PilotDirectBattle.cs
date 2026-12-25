using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private Action<int> directWeaponSelect;
        private Action directWeaponReload;
        private Action directFrameFire;
        private bool directTriggerDown;
        private bool directBattleEnded;
        private int directWinner, directTeam, directFinishSeconds, directPreviewSlot;

        private int PresentedWeaponSlot => directPreviewSlot != 0 ? directPreviewSlot : activeWeapon;
        internal bool ImmediateWeaponFeedback => directFrameFire != null;

        internal void EnableDirectBattle(Action<int> select, Action reload, Action frameFire)
        {
            directWeaponSelect = select;
            directWeaponReload = reload;
            directFrameFire = frameFire;
            spawnedLoadout = new PilotSession.Loadout(403061, 105021);
        }

        private struct FrameActions
        {
            internal bool Locked, Pressed, Held, Primary, Secondary, Reload, Release, Capture;
        }

        partial void SampleAutomation(ref FrameActions actions);

        private bool directHeld;
        private double directPressTime;

        private void PollDirectTrigger(FrameActions actions)
        {
            if (directWeaponSelect == null) return;
            directHeld = actions.Locked && actions.Held;
            if (!Application.isMobilePlatform)
            {
                if (!actions.Locked) directTriggerDown = false;
                else if (actions.Pressed)
                {
                    directTriggerDown = true;
                    directPressTime = Time.unscaledTimeAsDouble;
                }
            }
            directFrameFire?.Invoke();
        }

        internal bool ReadDirectFire(out float aimYaw, out float aimPitch)
        {
            aimYaw = yaw;
            aimPitch = pitch;
            bool pressed = directTriggerDown;
            directTriggerDown = false;
            touchFire = false;
            if (life == 0 || directBattleEnded) return false;
            if (Application.isMobilePlatform)
                return pressed || (activeWeapon == PilotSession.Primary && fireFinger >= 0);
            // Keep a short press across simulation ticks, not across a long pause or a future draw.
            bool freshPress = pressed && Time.unscaledTimeAsDouble - directPressTime <= .12;
            return freshPress || (activeWeapon == PilotSession.Primary && directHeld);
        }

        internal void PreviewDirectWeapon(int slot)
        {
            directPreviewSlot = slot;
            directTriggerDown = false;
            UpdateViewWeapon();
        }

        internal void SetDirectBattleState(int generation, int actor, int slot, int previewSlot, int clip, int reserve,
            int hp, int team0, int team1, int seconds, bool finished, int winner, int side)
        {
            if (!directBattleEnded && finished)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            directBattleEnded = finished;
            directWinner = winner;
            directTeam = side;
            directFinishSeconds = seconds;
            actorId = actor;
            if (life != generation || hp <= 0 || finished)
            {
                directTriggerDown = false;
                ClearVisualError();
            }
            life = hp > 0 ? generation : 0;
            health = hp;
            maxHealth = 100;
            activeWeapon = slot;
            directPreviewSlot = previewSlot;
            policeKills = team0;
            rivalKills = team1;
            roundEndsAt = seconds < 0 ? -1f : Time.unscaledTime + seconds;
            if (life != 0)
                StoreDisplayedAmmo(life, slot, spawnedLoadout.ItemAt(slot), clip, reserve);
            UpdateViewWeapon();
        }

        internal Camera BattleCamera => view;
        internal Vector3 VisualError { get; private set; }
        private float lastVisualUpdate;

        internal void ClearVisualError() => VisualError = Vector3.zero;

        internal const float SnapDistance = 1.5f;
        internal void AddVisualError(Vector3 delta)
        {
            if (delta.sqrMagnitude < .000001f) return;
            Vector3 next = VisualError + delta;
            // Large corrections include teleports or outage recovery. Snap without drifting through geometry.
            if (delta.sqrMagnitude >= SnapDistance * SnapDistance || next.sqrMagnitude >= SnapDistance * SnapDistance)
            {
                ClearVisualError();
                return;
            }
            VisualError = next;
            lastVisualUpdate = Time.unscaledTime;
        }

        private Vector3 CameraPosition()
        {
            Vector3 eye = avatar.Position + Vector3.up * avatar.EyeHeight;
            if (VisualError == Vector3.zero) return eye;
            float now = Time.unscaledTime;
            VisualError *= Mathf.Exp(-20f * (now - lastVisualUpdate));
            lastVisualUpdate = now;
            float distance = VisualError.magnitude;
            if (distance < .003f) ClearVisualError();
            else if (SceneManager.GetActiveScene().GetPhysicsScene().SphereCast(eye, .09f, VisualError / distance,
                out var hit, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                VisualError = VisualError.normalized * Mathf.Max(0, hit.distance - .01f);
            return eye + VisualError;
        }
        internal void ResumeDirectInput() => directLiveInput = true;
        internal void PauseDirectInput() { directLiveInput = false; directTriggerDown = directHeld = false; }

        internal void PresentLocalDirectFire() => RecoilViewWeapon();

        internal void ConfirmDirectFire(bool hit)
        {
            if (!ImmediateWeaponFeedback) RecoilViewWeapon();
            if (hit)
                hitUntil = Time.unscaledTime + .25f;
        }

        internal void PresentDirectReload()
        {
            if (PresentedWeaponSlot == activeWeapon) PlayWeaponAction("Reload");
        }

        internal void AimDirectProbe(float aimYaw, float aimPitch)
        {
            yaw = aimYaw;
            pitch = aimPitch;
            PositionCamera();
        }

        private void RequestBattleReload()
        {
            if (directWeaponReload != null)
                directWeaponReload();
            else if (session != null)
                _ = Observe(session.Reload());
        }

        private void DrawDirectBattle(float w, float h)
        {
            int seconds = directBattleEnded ? directFinishSeconds : Mathf.Max(0, Mathf.CeilToInt(roundEndsAt - Time.unscaledTime));
            DrawOriginalHud(ClockLabel(roundEndsAt < 0f ? -1 : seconds));
            if (directBattleEnded)
            {
                var panel = new Rect(w * .5f - 176, h * .5f - 81, 352, 168);
                Fill(panel, Glass);
                string title = directWinner < 0 ? "平局" : directWinner == directTeam ? "胜利" : "失败";
                Text(new Rect(panel.x, panel.y + 8, panel.width, 42), title, titleText, Paper, TextAnchor.MiddleCenter);
                Text(new Rect(panel.x, panel.y + 53, panel.width, 34), $"{policeKills}  :  {rivalKills}",
                    largeText, Paper, TextAnchor.MiddleCenter);
                if (ActionButton(new Rect(w * .5f - 74, panel.y + 107, 148, 44), "返回大厅"))
                    EndMovementReview("");
                return;
            }
            if (life != 0)
                DrawBattleReticle(w * .5f, h * .5f);
            else if (activeWeapon != 0)
                Text(new Rect(w * .5f - 110, h * .5f - 28, 220, 36), "等待复活", bodyText, Paper, TextAnchor.MiddleCenter);
            if (Cursor.lockState != CursorLockMode.Locked &&
                ActionButton(new Rect(w - 118, 18, 100, 36), "离开"))
                EndMovementReview("");
        }

        internal bool CheckDirectPresentation(int item, string motion, int clip, int reserve)
        {
            return originalBattleAtlas != null && weaponAnimation != null &&
                originalArms != null && originalArms.bones.Length == 38 && renderedArms != null &&
                renderedArms.vertexCount > 0 && viewItem == item && weaponAnimation.IsPlaying(motion) &&
                displayedAmmo.Label == FormattableString.Invariant($"{clip}/{reserve}");
        }

        internal float DirectWeaponClipDuration(string action) => weaponAnimation[action].length;

        internal Vector3 DirectHandPose()
        {
            var vertices = renderedArms.vertices;
            var localToView = weaponMount.worldToLocalMatrix * originalArms.transform.localToWorldMatrix;
            Vector3 pose = Vector3.zero;
            int stride = Math.Max(1, vertices.Length / 29);
            for (int i = 0; i < vertices.Length; i += stride)
                pose += localToView.MultiplyPoint3x4(vertices[i]) * (1 + i % 7);
            return pose;
        }
    }
}
