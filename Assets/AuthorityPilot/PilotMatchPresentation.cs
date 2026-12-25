using System;
using System.Threading.Tasks;
using UnityEngine;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        private static readonly Color Ink = new Color32(12, 19, 23, 255);
        private static readonly Color Panel = new Color32(22, 33, 39, 255);
        private static readonly Color Border = new Color32(56, 74, 80, 255);
        private static readonly Color Paper = new Color32(233, 239, 231, 255);
        private static readonly Color Quiet = new Color32(167, 185, 187, 255);
        private static readonly Color Mint = new Color32(171, 227, 192, 255);
        private static readonly Color Amber = new Color32(241, 185, 114, 255);
        private static readonly Color Glass = new Color32(12, 19, 23, 224);

        private bool signedIn, hosting, readyRequested, matchEnding;
        private int policeKills, rivalKills, activeWeapon;
        private float roundEndsAt = -1f, maxHealth;
        private PilotSession.Loadout spawnedLoadout;
        private MatchResult matchResult;
        private GUIStyle titleText, largeText, bodyText, smallText, fieldText;

        private sealed class MatchResult
        {
            public int Winner, Deaths, Kills, Score, Side;
            public bool HasPlayer;
        }

        private void SelectLoadout(int index)
        {
            session.LoadoutIndex = index;
            var group = session.Loadouts;
            if (group.Length == 0)
                return;
            var row = group[index];
            if (row.ItemAt(session.StartingWeaponSlot) <= 0)
                session.StartingWeaponSlot = row.PrimaryItem > 0 ? PilotSession.Primary : PilotSession.Secondary;
        }

        private void SelectStartingSlot(int slot)
        {
            var rows = session.Loadouts;
            if (!readyRequested && rows.Length > 0 && rows[session.LoadoutIndex].ItemAt(slot) > 0)
                session.StartingWeaponSlot = slot;
        }

        private Task ReadyForMatch()
        {
            readyRequested = true;
            status = hosting ? "访客准备后，房主可开始对局。" : "已准备，等待房主开始。";
            return Observe(session.Ready());
        }

        private async Task ReturnToLobby()
        {
            if (working || session == null)
                return;
            var owner = session;
            working = true;
            try { await owner.Leave(); }
            catch (Exception exception) { Debug.LogWarning(exception.Message); }
            if (session != owner)
                return;
            Disconnect("");
            join = "";
            Connect();
        }

        private bool HandleMatchPacket(int type, WireReader body)
        {
            switch (type)
            {
                case PilotSession.WeaponChange:
                    if (body.Int() == session.RoleId)
                    {
                        int slot = body.Int();
                        if ((slot == PilotSession.Primary || slot == PilotSession.Secondary) && spawnedLoadout.ItemAt(slot) > 0)
                            activeWeapon = slot;
                    }
                    return true;
                case PilotSession.RoundStart:
                    roundEndsAt = Time.unscaledTime + body.Int();
                    policeKills = rivalKills = 0;
                    return true;
                case PilotSession.RoundKills:
                    policeKills = body.Int();
                    rivalKills = body.Int();
                    return true;
                case PilotSession.FightEnd:
                    FinishPresentation();
                    return true;
                case PilotSession.FightResult:
                    if (body.Int() != session.RoomId)
                        return true;
                    var result = new MatchResult { Winner = body.Int() };
                    body.Int(); // winner role, unused in team deathmatch
                    int count = body.Count(24);
                    for (int index = 0; index < count; index++)
                    {
                        if (body.Int() == session.RoleId)
                        {
                            result.HasPlayer = true;
                            result.Deaths = body.Int();
                            result.Kills = body.Int();
                            result.Score = body.Int();
                            result.Side = body.Int();
                            body.Int(); // best equipment star rating
                        }
                        else
                        {
                            body.Skip(20);
                        }
                    }
                    FinishPresentation();
                    matchResult = result;
                    return true;
                default:
                    return false;
            }
        }

        private void FinishPresentation()
        {
            matchEnding = true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            UpdateViewWeapon();
        }

        private void ResetPresentation()
        {
            signedIn = hosting = readyRequested = matchEnding = false;
            matchResult = null;
            roundEndsAt = -1f;
            policeKills = rivalKills = activeWeapon = 0;
            maxHealth = 0f;
            spawnedLoadout = default;
            displayedAmmo = default;
            UpdateViewWeapon();
        }

        private void InitializeGui()
        {
            if (titleText != null)
                return;
            Font font = GUI.skin.font;
            foreach (string name in Font.GetOSInstalledFontNames())
            {
                if (name != "Microsoft YaHei" && name != "Noto Sans CJK SC")
                    continue;
                font = Font.CreateDynamicFontFromOSFont(name, 18);
                break;
            }
            titleText = new GUIStyle(GUI.skin.label) { font = font, fontSize = 38, fontStyle = FontStyle.Bold };
            largeText = new GUIStyle(titleText) { fontSize = 27 };
            bodyText = new GUIStyle(titleText) { fontSize = 17, fontStyle = FontStyle.Normal };
            smallText = new GUIStyle(bodyText) { fontSize = 14 };
            fieldText = new GUIStyle(GUI.skin.textField) { font = font, fontSize = 17, alignment = TextAnchor.MiddleLeft };
            fieldText.padding = new RectOffset(11, 11, 0, 0);
            fieldText.normal.textColor = Color.white;
            fieldText.focused.textColor = Color.white;
        }

        internal bool DemoSpectator { get; set; }

        private void OnGUI()
        {
            if (DemoSpectator) return;
            InitializeGui();
            float scale = Mathf.Min(Screen.width / 960f, Screen.height / 540f);
            var original = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float w = Screen.width / scale, h = Screen.height / scale;
            if (matchEnding)
                DrawResult(w, h);
            else if (directWeaponSelect != null)
                DrawDirectBattle(w, h);
            else if (movementReview)
                DrawMovementReview(w, h);
            else if (inRoom)
                DrawBattle(w, h);
            else
                DrawLobby(w, h);
            GUI.matrix = original;
        }

        private void DrawLobby(float w, float h)
        {
            Fill(new Rect(0, 0, w, h), Ink);
            float x = (w - 872) / 2f, y = (h - 458) / 2f;
            Fill(new Rect(x, y, 872, 1), Border);
            Fill(new Rect(x, y, 154, 3), Mint);
            Text(new Rect(x, y + 17, 400, 52), "血战回廊", titleText, Paper);
            Text(new Rect(x, y + 74, 370, 28), "团队竞赛", bodyText, Mint);
            Text(new Rect(x, y + 108, 370, 26), "两队交战，先达击杀目标的一方获胜。", smallText, Quiet);
            Text(new Rect(x, y + 138, 370, 26), "时间耗尽时按队伍击杀数结算。", smallText, Quiet);
            if (Application.platform == RuntimePlatform.WindowsPlayer && !signedIn && session == null &&
                ActionButton(new Rect(x, y + 220, 252, 45), "单人手感验收"))
                _ = StartMovementReview();
            Fill(new Rect(x, y + 380, 372, 1), Border);
            Text(new Rect(x, y + 392, 385, 30), "WASD 移动 / 右键锁定瞄准 / 左键射击", smallText, Paper);
            Text(new Rect(x, y + 423, 385, 25), "空格跳跃 / Ctrl 下蹲 / R 换弹 / Esc 释放鼠标", smallText, Quiet);

            var card = new Rect(x + 413, y + 24, 459, 434);
            Frame(card);
            x = card.x + 24;
            y = card.y + 17;
            GUI.enabled = !working;
            if (!signedIn)
            {
                Text(new Rect(x, y, 390, 42), "登录测试服", largeText, Paper);
                host = InputField(x, y + 62, 269, "服务器", host);
                port = InputField(x + 284, y + 62, 126, "HTTP 端口", port);
                accountName = InputField(x, y + 141, 410, "账号", accountName);
                password = InputField(x, y + 220, 410, "密码", password, secret: true);
                if (ActionButton(new Rect(x, y + 298, 410, 47), "登录", true)) Connect();
            }
            else if (session.RoomId <= 0)
            {
                Text(new Rect(x, y, 390, 42), "对战大厅", largeText, Paper);
                Text(new Rect(x, y + 55, 390, 30), accountName, bodyText, Quiet);
                if (ActionButton(new Rect(x, y + 111, 410, 51), "创建房间", true)) _ = RequestRoom(true);
                join = InputField(x, y + 189, 410, "房间号", join);
                if (ActionButton(new Rect(x, y + 261, 252, 44), "加入房间")) _ = RequestRoom(false);
                if (ActionButton(new Rect(x + 264, y + 261, 146, 44), "退出登录")) Disconnect("");
            }
            else
            {
                DrawRoomSetup(x, y);
            }
            GUI.enabled = true;
            Text(new Rect(x, y + 363, 410, 33), status, smallText, Quiet);
        }

        private void DrawRoomSetup(float x, float y)
        {
            Text(new Rect(x, y, 405, 42), $"房间 {session.RoomId}", largeText, Paper);
            Text(new Rect(x, y + 55, 235, 31), "选择出场装备", bodyText, Paper);
            var group = session.Loadouts;
            if (group.Length > 0)
            {
                bool allowSelection = GUI.enabled && !readyRequested;
                GUI.enabled = allowSelection && session.LoadoutIndex > 0;
                if (ActionButton(new Rect(x, y + 99, 47, 40), "‹")) SelectLoadout(session.LoadoutIndex - 1);
                GUI.enabled = allowSelection && session.LoadoutIndex + 1 < group.Length;
                if (ActionButton(new Rect(x + 363, y + 99, 47, 40), "›")) SelectLoadout(session.LoadoutIndex + 1);
                GUI.enabled = true;
                Text(new Rect(x + 52, y + 99, 306, 40), $"方案 {session.LoadoutIndex + 1} / {group.Length}", bodyText, Paper, TextAnchor.MiddleCenter);
                DrawSlot(x, y + 159, group[session.LoadoutIndex], PilotSession.Primary, allowSelection);
                DrawSlot(x + 211, y + 159, group[session.LoadoutIndex], PilotSession.Secondary, allowSelection);
                Text(new Rect(x, y + 244, 405, 28), "当前试点支持单射线枪械。", smallText, Quiet);
            }
            else
            {
                Text(new Rect(x, y + 109, 405, 40), "服务器未下发已保存的装备方案。", bodyText, Amber);
            }
            GUI.enabled = !working && (!readyRequested || hosting);
            if (ActionButton(new Rect(x, y + 282, 254, 51), hosting ? "开始对局" : readyRequested ? "已准备" : "准备", true))
                _ = ReadyForMatch();
            GUI.enabled = !working;
            if (ActionButton(new Rect(x + 266, y + 282, 144, 51), "离开房间")) _ = ReturnToLobby();
        }

        private void DrawSlot(float x, float y, PilotSession.Loadout row, int slot, bool allowSelection)
        {
            int item = row.ItemAt(slot);
            var rect = new Rect(x, y, 199, 81);
            bool selected = item > 0 && session.StartingWeaponSlot == slot;
            GUI.enabled = allowSelection && item > 0;
            if (ActionButton(rect, "", selected)) SelectStartingSlot(slot);
            Color color = selected ? Ink : Paper;
            Text(new Rect(x + 12, y + 10, 175, 29), SlotLabel(slot), bodyText, color);
            Text(new Rect(x + 12, y + 43, 175, 24), item > 0 ? $"装备编号 {item}" : "空槽", smallText, selected ? Ink : Quiet);
        }

        private void DrawBattle(float w, float h)
        {
            float center = w / 2f;
            int seconds = roundEndsAt < 0 ? 0 : Mathf.Max(0, Mathf.CeilToInt(roundEndsAt - Time.unscaledTime));
            string time = roundEndsAt < 0 ? "--:--" : $"{seconds / 60:00}:{seconds % 60:00}";
            if (originalBattleAtlas != null)
                DrawOriginalHud(time);
            else
            {
                Fill(new Rect(center - 151, 17, 302, 48), Glass);
                Fill(new Rect(center - 151, 17, 100, 2), Mint);
                Fill(new Rect(center + 51, 17, 100, 2), Amber);
                Text(new Rect(center - 145, 23, 96, 36), $"联盟 {policeKills}", bodyText, Mint, TextAnchor.MiddleCenter);
                Text(new Rect(center - 51, 20, 102, 41), time, largeText, Paper, TextAnchor.MiddleCenter);
                Text(new Rect(center + 51, 23, 96, 36), $"反叛 {rivalKills}", bodyText, Amber, TextAnchor.MiddleCenter);
            }
            Fill(new Rect(19, 17, 129, 36), Glass);
            Text(new Rect(29, 17, 106, 36), $"房间 {session.RoomId}", smallText, Paper);
            if (Cursor.lockState != CursorLockMode.Locked)
            {
                GUI.enabled = !working;
                if (ActionButton(new Rect(w - 114, 17, 95, 36), "离开")) _ = ReturnToLobby();
                GUI.enabled = true;
            }
            if (life == 0)
            {
                string label = respawnAt >= 0 ? $"{Mathf.CeilToInt(Mathf.Max(0f, respawnAt - Time.unscaledTime))} 秒后复活" : status;
                Fill(new Rect(center - 171, h / 2f - 27, 342, 54), Glass);
                Text(new Rect(center - 162, h / 2f - 22, 324, 44), label, bodyText, Paper, TextAnchor.MiddleCenter);
                return;
            }

            DrawBattleReticle(center, h / 2f);

            if (originalBattleAtlas != null)
                return;

            Fill(new Rect(19, h - 98, 161, 78), Glass);
            Text(new Rect(29, h - 90, 130, 22), "生命", smallText, Quiet);
            Text(new Rect(29, h - 68, 130, 37), $"{health:0}", largeText, Paper);
            Fill(new Rect(30, h - 28, 138, 3), Border);
            if (maxHealth > 0f)
                Fill(new Rect(30, h - 28, 138 * Mathf.Clamp01(health / maxHealth), 3), Mint);

            Fill(new Rect(w - 181, h - 98, 162, 78), Glass);
            Text(new Rect(w - 170, h - 91, 141, 24), "当前武器", smallText, Quiet);
            if (activeWeapon > 0)
                Text(new Rect(w - 170, h - 67, 141, 34), SlotLabel(activeWeapon), largeText, Paper);
            else
                Text(new Rect(w - 170, h - 67, 141, 34), "等待装备", bodyText, Quiet);
            if (Application.isMobilePlatform)
            {
                if (ActionButton(new Rect(w - 278, h - 164, 78, 49), duck ? "站立" : "下蹲")) duck = !duck;
                if (ActionButton(new Rect(w - 191, h - 164, 78, 49), "跳跃")) jump = true;
                if (ActionButton(new Rect(w - 104, h - 164, 85, 49), "射击", held: true)) touchFire = true;
                if (ActionButton(new Rect(w - 204, 17, 80, 36), "换弹")) _ = Observe(session.Reload());
            }
            else if (Cursor.lockState != CursorLockMode.Locked)
            {
                Fill(new Rect(center - 115, h - 58, 230, 34), Glass);
                Text(new Rect(center - 115, h - 58, 230, 34), "鼠标右键锁定瞄准", smallText, Paper, TextAnchor.MiddleCenter);
            }
        }

        private void DrawBattleReticle(float x, float y)
        {
            Color aim = Time.unscaledTime < hitUntil ? Amber : Paper;
            Fill(new Rect(x - 9, y - 1, 6, 2), aim);
            Fill(new Rect(x + 4, y - 1, 6, 2), aim);
            Fill(new Rect(x, y - 9, 2, 6), aim);
            Fill(new Rect(x, y + 4, 2, 6), aim);
            if (Time.unscaledTime < shotFeedbackUntil)
                Text(new Rect(x - 88, y + 20, 176, 31), shotFeedback, smallText, Amber, TextAnchor.MiddleCenter);
        }

        private void DrawResult(float w, float h)
        {
            Fill(new Rect(0, 0, w, h), new Color32(8, 14, 16, 223));
            float x = w / 2f - 279, y = h / 2f - 159;
            Frame(new Rect(x, y, 558, 318));
            Fill(new Rect(x, y, 152, 3), Mint);
            Text(new Rect(x + 24, y + 17, 508, 33), "团队竞赛结算", bodyText, Quiet);
            var result = matchResult;
            string heading = result == null ? "等待服务器结算…" : result.Winner == 4 ? "平局" :
                result.HasPlayer ? (result.Winner == result.Side ? "胜利" : "落败") :
                result.Winner == 1 ? "联盟获胜" : "反叛获胜";
            Text(new Rect(x + 24, y + 50, 508, 61), heading, titleText, Paper);
            if (result?.HasPlayer == true)
            {
                Stat(x + 24, y + 130, "击杀", result.Kills);
                Stat(x + 196, y + 130, "阵亡", result.Deaths);
                Stat(x + 368, y + 130, "得分", result.Score);
            }
            GUI.enabled = !working;
            if (ActionButton(new Rect(x + 24, y + 244, 510, 50), "返回大厅", true)) _ = ReturnToLobby();
            GUI.enabled = true;
        }

        private void Stat(float x, float y, string label, int value)
        {
            Fill(new Rect(x, y, 166, 91), Ink);
            Text(new Rect(x + 13, y + 10, 140, 28), label, smallText, Quiet);
            Text(new Rect(x + 13, y + 38, 140, 40), value.ToString(), largeText, Paper);
        }

        private static string SlotLabel(int slot) => slot == PilotSession.Primary ? "主武器" : "副武器";

        private string InputField(float x, float y, float w, string label, string value, bool secret = false)
        {
            Text(new Rect(x, y, w, 22), label, smallText, Quiet);
            var box = new Rect(x, y + 25, w, 40);
            Frame(box, Ink);
            fieldText.normal.background = fieldText.active.background = fieldText.hover.background = fieldText.focused.background = null;
            return secret ? GUI.PasswordField(box, value, '•', 32, fieldText) : GUI.TextField(box, value, 64, fieldText);
        }

        private bool ActionButton(Rect box, string text, bool primary = false, bool held = false)
        {
            var fill = primary ? Mint : Panel;
            if (GUI.enabled && box.Contains(Event.current.mousePosition)) fill = Color.Lerp(fill, Paper, .15f);
            Frame(box, fill);
            bool clicked = held ? GUI.RepeatButton(box, GUIContent.none, GUIStyle.none) : GUI.Button(box, GUIContent.none, GUIStyle.none);
            Text(box, text, bodyText, primary ? Ink : Quiet, TextAnchor.MiddleCenter);
            return clicked;
        }

        private static void Text(Rect rect, string text, GUIStyle style, Color color, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            style.normal.textColor = color;
            style.alignment = anchor;
            GUI.Label(rect, text, style);
        }

        private static void Frame(Rect box, Color? color = null)
        {
            Fill(box, Border);
            Fill(new Rect(box.x + 1, box.y + 1, box.width - 2, box.height - 2), color ?? Panel);
        }

        private static void Fill(Rect box, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
