#if UNITY_EDITOR || DEBUG
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        // Keep the game visible. One question, one measurement and one visual comparison at a time.
        partial void DrawWorkshop()
        {
            if (!workshopPlaying || Event.current.type != EventType.Repaint) return;
            demoText ??= new GUIStyle(GUI.skin.label)
            {
                font = Font.CreateDynamicFontFromOSFont("Microsoft YaHei", 16),
                wordWrap = false, alignment = TextAnchor.MiddleLeft
            };
            var matrix = GUI.matrix;
            var color = GUI.color;
            int depth = GUI.depth;
            try
            {
                GUI.depth = -100;
                float scale = Mathf.Min(Screen.width / 1280f, Screen.height / 720f);
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
                float t = (float)WorkshopSeconds;
                int chapter = t < 10.8f ? 0 : t < 22 ? 1 : 2;
                float begin = chapter == 0 ? 0 : chapter == 1 ? 10.8f : 22;
                float end = chapter == 0 ? 10.8f : chapter == 1 ? 22 : (float)WorkshopDuration;
                var accent = chapter == 0 ? Mint : chapter == 1 ? Blue : Amber;
                Bar(24, 24, 394, 155, Ink);
                Label(42, 32, chapter == 0 ? "01    /    客户端底层" : chapter == 1 ? "02    /    实时联网" : "03    /    战斗系统", accent, 16, true);
                Label(310, 33, "双端实录", Muted, 14);
                Bar(387, 43, 6, 6, Mint);
                if (chapter == 0) DrawBinding();
                else if (chapter == 1) DrawTransport(t);
                else DrawDecision(t);
                for (int i = 0; i < 3; i++)
                {
                    float x = 24 + i * 132;
                    Bar(x, 176, 130, 3, Grid);
                    float ratio = i < chapter ? 1 : i > chapter ? 0 : Mathf.Clamp01((t - begin) / (end - begin));
                    if (ratio > 0) Bar(x, 176, 130 * ratio, 3, accent);
                }
            }
            finally
            {
                GUI.matrix = matrix;
                GUI.color = color;
                GUI.depth = depth;
            }
        }

        private void DrawBinding()
        {
            int changes = view.BindCount - enterBinds;
            Label(42, 61, changes < 2 ? "首次切换，按需创建" : "再次切回，复用手部模型", Paper, 22, true);
            Label(42, 98, $"切换 {changes} 次     /     已创建 {view.RigBuilds} 套     /     复用 {view.BindCount - view.RigBuilds} 次", Muted, 16);
            bool primary = view.MatchQaShown == ItemRules.Primary;
            Bar(44, 134, 166, 25, primary ? Mint : Grid);
            Bar(217, 134, 166, 25, primary ? Grid : Mint);
            Label(56, 134, primary ? "主武器    播放中" : "主武器    已暂停", primary ? Ink : Paper, 14, true);
            Label(228, 134, !primary ? "副武器    播放中" : view.RigBuilds < 2 ? "副武器    未创建" : "副武器    已暂停", !primary ? Ink : Paper, 14, true);
        }

        private void DrawTransport(float t)
        {
            if (t < 16.7f)
            {
                Label(42, 61, "两帧快照之间，角色仍在移动", Paper, 22, true);
                Label(42, 98, "UDP   /   30 Hz 模拟     15 Hz 远端快照", Muted, 16);
                Label(42, 131, "快照", Blue, 14, true);
                Label(106, 131, "画面", Mint, 14, true);
                Bar(84, 140, 8, 8, Blue);
                Bar(148, 140, 8, 8, Mint);
                Bar(174, 143, 213, 2, Grid);
                float Marker(float x) => 280 + Mathf.Clamp(x * 48, -103, 103);
                Bar(Marker(partner.LatestPose.Feet.x) - 3, 133, 6, 12, Blue);
                Bar(Marker(partner.PresentedPose.Feet.x) - 3, 145, 6, 12, Mint);
                DrawPositionGap();
                return;
            }
            Label(42, 61, "开火时才附带瞄准和历史帧", Paper, 22, true);
            Label(42, 99, "输入指令大小，不含传输协议头", Muted, 16);
            Label(42, 130, $"移动   {motionBytes} B", Blue, 17, true);
            Label(205, 130, actionBytes == 0 ? "等待开火…" : $"开火   {actionBytes} B", actionBytes == 0 ? Muted : Amber, 17, true);
        }

        private void DrawPositionGap()
        {
            var camera = view.BattleCamera;
            Vector2 Above(Vector3 feet)
            {
                Vector3 p = camera.WorldToViewportPoint(feet + Vector3.up * 1.92f);
                return new Vector2(p.x * 1280, (1 - p.y) * 720);
            }
            var a = Above(partner.LatestPose.Feet);
            var b = Above(partner.PresentedPose.Feet);
            float left = Mathf.Min(a.x, b.x);
            float span = Mathf.Abs(a.x - b.x);
            Bar(left - 5, b.y - 2, span + 10, 4, Ink);
            Bar(left, b.y - 1, span, 2, Paper);
            Bar(a.x - 4, b.y - 11, 8, 11, Blue);
            Bar(b.x - 4, b.y, 8, 11, Mint);
        }

        private void DrawDecision(float t)
        {
            if (t < 28.4f)
            {
                Label(42, 61, "动作先播，确认后再扣弹", Paper, 22, true);
                bool pending = Scripted.FireCount > acknowledged;
                Label(42, 97, pending ? "已播放本地动作    /    等待服务端" :
                    $"第 {acknowledged} 次确认    /    耗时 {lastReceipt:F0} ms    /   对方生命 {partner.Combat.Hp}", Muted, 16);
                Label(42, 130, $"本地 {Scripted.FireCount} 次       确认 {acknowledged} 次       重播 {Scripted.AckFire} 次", Amber, 16, true);
                if (WorkshopSeconds - feedbackAt < .4) Bar(24, 61, 3, 33, Amber);
                return;
            }
            var state = presenter.Combat;
            if (t < 33.7f)
            {
                Label(42, 61, reloadCancels == 0 ? "换弹未结束时切换武器" : "换弹取消，弹药不变", Paper, 22, true);
                Label(42, 97, reloadCancels == 0 ? "等待完成前，服务端不会提前补弹" : "切回主武器，核对弹匣和备弹", Muted, 16);
            }
            else if (t < 38.3f)
            {
                Label(42, 61, "重复请求，只结算一次", Paper, 22, true);
                Label(42, 97, $"本轮按键 {Mathf.Max(0, workshopStep - 10)} 次    /    完成换弹 {reloadFinishes} 次", Muted, 16);
            }
            else
            {
                Label(42, 61, $"{observedHits} 次命中，回包重播 {Scripted.AckFire} 次", Paper, 22, true);
                Label(42, 97, $"换弹中断 {reloadCancels} 次    /    完成 {reloadFinishes} 次", Muted, 16);
            }
            string slot = state.Slot == ItemRules.Primary ? "主武器" : "副武器";
            Label(42, 130, $"服务端确认    {slot}    {state.Clip} / {state.Reserve}" + (state.Reloading ? "    换弹中" : ""), Amber, 16, true);
        }
    }
}
#endif
