using System;
using UnityEngine;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        [SerializeField] private Texture2D originalBattleAtlas;

        // AtlasUI and GameUI coordinates are from the Unity 4 bundles.
        private static readonly RectInt LeftDock = new RectInt(1491, 593, 128, 128);
        private static readonly RectInt LeftThumb = new RectInt(1338, 1085, 110, 110);
        private static readonly RectInt TriggerDock = new RectInt(1195, 727, 128, 128);
        private static readonly RectInt TriggerPressed = new RectInt(1105, 437, 128, 128);
        private static readonly RectInt JumpIcon = new RectInt(1102, 1595, 128, 128);
        private static readonly RectInt CrouchIcon = new RectInt(1751, 564, 128, 128);
        private static readonly RectInt CrouchPressed = new RectInt(1147, 1858, 128, 128);
        private static readonly RectInt SwitchIcon = new RectInt(1756, 930, 106, 106);
        private static readonly RectInt ReloadIcon = new RectInt(1563, 1251, 94, 84);
        private static readonly RectInt WeaponPanel = new RectInt(1450, 1579, 66, 84);
        private static readonly RectInt HealthIcon = new RectInt(1996, 990, 41, 41);
        private static readonly RectInt HealthFrame = new RectInt(1155, 1298, 10, 31);
        private static readonly RectInt HealthBar = new RectInt(1520, 1532, 9, 9);
        private static readonly RectInt AllianceScore = new RectInt(1338, 966, 5, 5);
        private static readonly RectInt RebelScore = new RectInt(1144, 1526, 5, 5);
        private int fireFinger = -1;
        private (int Life, int Slot, int Item, string Label) displayedAmmo;
        private int renderedClip, renderedReserve;
        private int hudFrame = -1;
        private Rect safeHud;
        private float hudScale;
        private int hudSeconds = int.MinValue;
        private string hudClock;
        private float cachedHealth = float.NaN;
        private string healthText;
        private struct NumericLabel
        {
            private int previous;
            private string label;

            internal string Get(int value)
            {
                if (label == null || value != previous)
                {
                    previous = value;
                    label = value.ToString();
                }
                return label;
            }
        }
        private NumericLabel allianceLabel, rebelLabel;

        private string ClockLabel(int seconds)
        {
            if (seconds != hudSeconds)
            {
                hudSeconds = seconds;
                hudClock = seconds < 0 ? "--:--" : $"{seconds / 60:00}:{seconds % 60:00}";
            }
            return hudClock;
        }

        private void ApplyAmmo(WireReader body)
        {
            int generation = body.Int(), slot = body.Int(), item = body.Int();
            int clip = body.Int(), reserve = body.Int();
            if (generation <= 0 || clip < 0 || reserve < 0 || body.Remaining != 0 ||
                (slot != PilotSession.Primary && slot != PilotSession.Secondary) ||
                item <= 0 || item != spawnedLoadout.ItemAt(slot))
                return;
            StoreDisplayedAmmo(generation, slot, item, clip, reserve);
            ObserveDevelopmentAmmo(generation, slot, item, clip, reserve);
        }

        private void StoreDisplayedAmmo(int generation, int slot, int item, int clip, int reserve)
        {
            if (displayedAmmo.Life == generation && displayedAmmo.Slot == slot && displayedAmmo.Item == item &&
                displayedAmmo.Label != null && renderedClip == clip && renderedReserve == reserve) return;
            renderedClip = clip;
            renderedReserve = reserve;
            displayedAmmo = (generation, slot, item, FormattableString.Invariant($"{clip}/{reserve}"));
        }

        partial void ObserveDevelopmentAmmo(int generation, int slot, int item, int clip, int reserve);

        private float OriginalHudScale
        {
            get
            {
                if (hudFrame != Time.frameCount)
                {
                    hudFrame = Time.frameCount;
                    safeHud = Screen.safeArea;
                    hudScale = Mathf.Min(safeHud.width / 1024f, safeHud.height / 768f);
                }
                return hudScale;
            }
        }

        private Rect HudBox(float x, float y, float width, float height)
        {
            float scale = OriginalHudScale;
            Rect safe = safeHud;
            return new Rect(safe.center.x + (x - width * .5f) * scale,
                Screen.height - safe.center.y - (y + height * .5f) * scale, width * scale, height * scale);
        }

        private void DrawHudSprite(Rect box, RectInt source)
        {
            GUI.DrawTextureWithTexCoords(box, originalBattleAtlas,
                new Rect(source.x / 2048f, 1f - source.yMax / 2048f, source.width / 2048f, source.height / 2048f));
        }

        private void DrawOriginalHud(string time)
        {
            if (Event.current.type != EventType.Repaint) return;
            Matrix4x4 previous = GUI.matrix;
            GUI.matrix = Matrix4x4.identity;
            int oldSize = bodyText.fontSize;
            bodyText.fontSize = Mathf.Max(12, Mathf.RoundToInt(24f * OriginalHudScale));
            try
            {
                DrawHudSprite(HudBox(-73, 342, 96, 33), AllianceScore);
                DrawHudSprite(HudBox(73, 342, 96, 33), RebelScore);
                Text(HudBox(-73, 342, 96, 33), allianceLabel.Get(policeKills), bodyText, Paper, TextAnchor.MiddleCenter);
                Text(HudBox(0, 342, 62, 36), time, bodyText, Paper, TextAnchor.MiddleCenter);
                Text(HudBox(73, 342, 96, 33), rebelLabel.Get(rivalKills), bodyText, Paper, TextAnchor.MiddleCenter);
                if (life == 0) return;

                DrawHudSprite(HudBox(-426, -260, 41, 41), HealthIcon);
                DrawHudSprite(HudBox(-358, -260, 96, 41), HealthFrame);
                float fillWidth = maxHealth > 0f ? 96f * Mathf.Clamp01(health / maxHealth) : 0;
                if (fillWidth > 0f)
                    DrawHudSprite(HudBox(-406f + fillWidth * .5f, -260, fillWidth, 39), HealthBar);
                if (health != cachedHealth)
                {
                    cachedHealth = health;
                    healthText = health.ToString("0");
                }
                Text(HudBox(-358, -260, 75, 35), healthText, bodyText, Paper, TextAnchor.MiddleCenter);
                if (Application.isMobilePlatform)
                {
                    DrawHudSprite(HudBox(-292, -174, 128, 128), LeftDock);
                    DrawHudSprite(HudBox(-292 + 38 * touchAxis.x, -174 + 38 * touchAxis.y, 110, 110), LeftThumb);
                    DrawHudSprite(HudBox(292, -174, 128, 128), TriggerDock);
                    if (fireFinger >= 0) DrawHudSprite(HudBox(292, -174, 110, 110), TriggerPressed);
                    DrawHudSprite(HudBox(-448, -320, 128, 128), duck ? CrouchPressed : CrouchIcon);
                    DrawHudSprite(HudBox(448, -320, 128, 128), JumpIcon);
                    DrawHudSprite(HudBox(316, -320, 106, 106), SwitchIcon);
                    DrawHudSprite(HudBox(-74, -328, 94, 84), ReloadIcon);
                }
                int shownSlot = PresentedWeaponSlot;
                if (shownSlot > 0)
                {
                    int item = spawnedLoadout.ItemAt(shownSlot);
                    string weapon = item switch { 403061 => "AK47", 105021 => "G17", _ => SlotLabel(shownSlot) };
                    DrawHudSprite(HudBox(62, -328, 176, 84), WeaponPanel);
                    Text(HudBox(62, -318, 110, 34), weapon, bodyText, Paper, TextAnchor.MiddleCenter);
                    bodyText.fontSize = Mathf.Max(12, Mathf.RoundToInt(19f * OriginalHudScale));
                    bool confirmed = displayedAmmo.Life == life && displayedAmmo.Slot == shownSlot && displayedAmmo.Item == item;
                    Text(HudBox(66, -353, 100, 23), confirmed ? displayedAmmo.Label : "—",
                        bodyText, Paper, TextAnchor.MiddleCenter);
                }
            }
            finally
            {
                bodyText.fontSize = oldSize;
                GUI.matrix = previous;
            }
        }

        private bool HandleOriginalHudTouch(Touch touch)
        {
            if (originalBattleAtlas == null) return false;
            bool ended = touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled;
            if (touch.fingerId == fireFinger)
            {
                if (ended) fireFinger = -1;
                else touchFire = true;
                return true;
            }
            if (touch.phase != TouchPhase.Began) return false;
            Vector2 point = new Vector2(touch.position.x, Screen.height - touch.position.y);
            if (fireFinger < 0 && HudBox(292, -174, 128, 128).Contains(point))
            {
                fireFinger = touch.fingerId;
                touchFire = true;
                if (directWeaponSelect != null)
                    directTriggerDown = true;
            }
            else if (HudBox(-448, -320, 128, 128).Contains(point)) duck = !duck;
            else if (HudBox(448, -320, 128, 128).Contains(point)) jump = true;
            else if (HudBox(316, -320, 106, 106).Contains(point))
                SelectBattleWeapon(activeWeapon == PilotSession.Primary ? PilotSession.Secondary : PilotSession.Primary);
            else if (HudBox(-74, -328, 94, 84).Contains(point)) RequestBattleReload();
            else return false;
            return true;
        }

        private void SelectBattleWeapon(int slot)
        {
            if (life == 0 || slot == PresentedWeaponSlot || spawnedLoadout.ItemAt(slot) <= 0) return;
            if (directWeaponSelect != null)
                directWeaponSelect(slot);
            else if (session != null)
                _ = Observe(session.SelectWeapon(slot));
        }
    }
}
