using AuthorityPilot;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private static readonly Color Mint = new(.31f, .97f, .77f), Amber = new(1f, .73f, .34f),
            Paper = new(.93f, .97f, 1), Muted = new(.64f, .74f, .82f), Blue = new(.38f, .76f, 1),
            Ink = new(.025f, .065f, .11f, .94f), Grid = new(.16f, .25f, .32f);
        private GUIStyle demoText;

        private static void Bar(float x, float y, float w, float h, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        }

        private void Label(float x, float y, string text, Color color, int size = 14, bool bold = false)
        {
            GUI.color = Color.white;
            demoText.fontSize = size;
            demoText.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            demoText.normal.textColor = color;
            GUI.Label(new Rect(x, y, 440, size + 9), text, demoText);
        }

        private static void Segment(Vector2 a, Vector2 b, Color color, float width = 2)
        {
            var save = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(b.y-a.y, b.x-a.x) * Mathf.Rad2Deg, a);
            Bar(a.x, a.y - width * .5f, (b - a).magnitude, width, color);
            GUI.matrix = save;
        }

        private static void Ring(Vector2 center, float radius, Color color)
        {
            Vector2 last = center + Vector2.right * radius;
            for (int i = 1; i <= 24; i++)
            {
                float a = i * Mathf.PI / 12;
                Vector2 next = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                Segment(last, next, color);
                last = next;
            }
        }

        private void DrawNetDemo()
        {
            if (!visible || Event.current.type != EventType.Repaint) return;
            demoText ??= new GUIStyle(GUI.skin.label) { font = Font.CreateDynamicFontFromOSFont("Microsoft YaHei", 16), wordWrap = false, alignment = TextAnchor.MiddleLeft };
            var matrix = GUI.matrix;
            var color = GUI.color;
            int depth = GUI.depth;
            GUI.depth = -100;
            float scale = Mathf.Min(Screen.width / 1280f, Screen.height / 720f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            var other = ClientOpponent(demoOwner);
            int index = selected < 0 ? shots.Count-1 : selected;
            if (!details)
            {
                CompactHud(index);
                if (tourActive) DrawTourParameters(index,Screen.width/scale);
                GUI.matrix = matrix;
                GUI.color = color;
                GUI.depth = depth;
                return;
            }
            GUI.BeginGroup(new Rect(Screen.width / scale - 368, 94, 350, 442));
            Bar(0,0,350,431,Ink);
            Bar(0,0,350,3,Mint);
            Label(15,11,"血战回廊   /   网络诊断",Paper,17,true);
            Label(277,12,resumeTime == 0 ? "演示" : "实时",Mint,14,true);
            Label(15,40,$"UDP     30 Hz tick     15 Hz pose     {network.TimeManager.RoundTripTime} ms RTT",Muted);
            Label(15,62,$"RX  {rxRate:F1}     TX  {txRate:F1} KiB/s",Paper);
            Label(208,62,preset == 3 ? "5–75 ms 抖动" : $"+{weakSocketDelay} ms   {weakSocketLoss}% loss",Amber);
            Bar(16,94,318,1,Grid);
            Label(15,104,"F2   校正",page == 2 ? Mint : Muted,15,true);
            Label(117,104,"F3   插值",page == 3 ? Mint : Muted,15,true);
            Label(220,104,"F4   回放",page == 4 ? Mint : Muted,15,true);
            if (page == 2) DrawReplay();
            else if (page == 3 && other != null) DrawPoses(other);
            else if (page == 4 && index >= 0) DrawShot(shots[index]);
            else Label(15,150,other == null ? "等待第二个客户端加入" : "开场验证   /   墙体遮挡",Paper,17,true);
            Bar(16,344,318,1,Grid);
            string state = resumeTime == 0 ? "自动演示中   /   共三次服务端判定" :
                waitingForPose ? (Time.unscaledTime < cutUntil ? $"双向断流   /   剩余 {cutUntil-Time.unscaledTime:F1} 秒" : "等待恢复后的首个快照") :
                page == 4 ? "左右键回看   /   F4 回放   /   右键锁定鼠标" : "WASD 移动    右键锁定    1 / 2 切换    R 换弹";
            Label(15,353,state,waitingForPose ? Amber : Paper);
            Label(15,389,"F1 隐藏       F5 切换网络       F6 断流 3 秒",Mint,15,true);
            GUI.EndGroup();
            DrawFeaturePanel(index);
            if (tourActive) DrawTourParameters(index,Screen.width/scale,true);
            GUI.matrix = matrix;
            GUI.color = color;
            GUI.depth = depth;
        }

        private string ModeLabel => ActiveBuffer == BufferMode.Raw ? "关" : ActiveBuffer == BufferMode.Fixed ? "固定" : "自适应";

        private void DrawFeaturePanel(int index)
        {
            string heading = lesson, body = explanation;
            if (heading == null)
            {
                heading = resumeTime == 0 ? "开场演示   /   三次服务端判定" :
                    page == 2 ? "本地移动   /   逻辑与镜头" :
                    page == 3 ? "远端角色   /   橙色快照，实体画面" : "开火回看   /   蓝线为射线俯视投影";
                body = page == 2 ? (Prediction ? "站定后按 F11，比较两种校正方式。" : "关闭预测时等待服务端返回位置，F7 可恢复。") :
                    page == 3 ? "F8 依次切换原始、固定和自适应模式。" :
                    index < 0 ? "独立服和两个 Windows 客户端已经就绪。" :
                    index == 0 ? "第一发先碰到墙壁，墙后的目标没有扣血。" :
                    "F9 切换碰撞对照，历史结算与生命值保持不变。";
            }
            Bar(20,20,453,77,Ink);
            Bar(20,20,4,77,Mint);
            Label(36,29,heading,Paper,18,true);
            Label(36,61,body,Muted,15);
            if (resumeTime <= 0) return;
            Bar(20,108,280,119,Ink);
            Label(34,116,Prediction ? "F7   预测 开" : "F7   预测 关",Prediction ? Mint : Amber,14,true);
            Label(157,116,"F8   插值 "+ ModeLabel,ActiveBuffer != BufferMode.Adaptive ? Amber : Mint,14,true);
            Label(34,144,AllowRewind ? "F9   回溯 开" : "F9   回溯 关",AllowRewind ? Mint : Amber,14,true);
            Label(157,144,Smooth ? "F10 平滑 开" : "F10 平滑 关",Smooth ? Mint : Amber,14,true);
            Bar(35,176,248,1,Grid);
            Label(34,187,tourActive ? $"自动对照   {tourAge:F0} / {(openingReplay ? 20 : Steps[Steps.Length-1]):F0} 秒" : "F11  注入误差    F12  自动对照",Paper,14);
            if (page == 2 && testCount > 0 && !waitingForPose && recovery == 0)
            {
                Bar(20,238,280,114,Ink);
                Label(34,247,"校正后 300 ms · 镜头剩余偏移",Paper);
                Bar(35,322,248,1,Grid);
                Label(34,325,"0 ms",Muted,12);
                Label(234,325,"300 ms",Muted,12);
                for (int i = 1; i < traceCount; i++) Segment(trace[i-1],trace[i],Mint,2.5f);
            }
            if (page == 4 && index >= 0)
            {
                var s = shots[index];
                bool history = AllowRewind && s.HistoryValid;
                bool hit = history ? s.HistoryHit : s.LiveHit;
                Bar(20,238,280,75,Ink);
                Label(34,246,$"#{s.Serial:00}   对照查询   /   {(history ? "历史" : "实时")}位置",Muted);
                Label(34,274,hit ? "射线相交" : "射线未中",hit ? Mint : Amber,18,true);
                Label(156,276,"不重复结算",Muted);
            }
        }

        private void DrawReplay()
        {
            Label(15,139,$"重放前后位移   {correction:F3} m",Paper,18,true);
            Label(15,168,$"峰值  {peak:F3} m     /     服务端 tick  {authorityTick}",Amber);
            for (int j = 0; j <= 2; j++) Bar(17,201+j*26,316,1,Grid);
            for (int i = 0; i < corrections.Length; i++)
            {
                float h = 51 * corrections[(samples+i)%corrections.Length] / Mathf.Max(peak,.05f);
                Bar(17+i*3.29f,253-h,2,Mathf.Max(1,h),Mint);
            }
            var p = demoOwner.Motor.Position;
            Label(15,262,$"本地 XZ    {p.x:F2}   {p.z:F2}    镜头差 {view.VisualError.magnitude:F2} m",Mint);
            Label(15,285,$"权威 XZ    {authority.x:F2}   {authority.z:F2}    平滑峰值 {visualPeak:F2} m",Blue);
            string a = confirmedMs < 0 ? "—" : $"{confirmedMs:F0} ms";
            string b = predictedMs < 0 ? "—" : predictedMs < 1 ? "同帧" : $"{predictedMs:F0} ms";
            string metric = tourActive && tourAge >= 18 && tourAge < 24 ?
                $"输入到起步   关 {a}    开 {b}" :
                recovery > 0 ? $"恢复后首个快照   +{recovery:F0} ms" :
                testCount > 0 ? $"上次注入   /   镜头瞬间跳变 {lastCameraJump:F3} m" : "F11   注入 0.55 m 的本地偏差";
            Label(15,310,metric,Paper,15,true);
        }

        private void DrawPoses(BloodstrikePlayer other)
        {
            var v = other.PresentedView;
            var latest = other.LatestPose;
            float blend = v.Blend/(float)ushort.MaxValue;
            float gap = Vector3.Distance(latest.Feet, other.PresentedPose.Feet);
            Label(15,139,$"位置差    {gap:F2} m",Paper,18,true);
            Label(15,175,$"最新快照   #{latest.Tick}      {other.SincePoseMs:F0} ms 前",Amber);
            Label(15,201,$"渲染时刻   #{v.Tick:F2}     插值 {blend:F2}",Mint);
            Bar(19,248,311,2,Grid);
            Bar(19,248,311*blend,2,Mint);
            Bar(19+blend*309,241,4,16,Mint);
            Label(15,262,$"#{v.Earlier}",Blue);
            Label(267,262,$"#{v.Later}",Blue);
            double ticks = ActiveBuffer == BufferMode.Raw ? 0 : ActiveBuffer == BufferMode.Fixed ? 2 : other.Playback.DelayTicks;
            Label(15,304,$"抖动 {other.Playback.JitterMs:F1} ms     缓冲 {ticks * 1000 / 30:F0} ms   {ModeLabel}",Paper,15,true);
        }

        private void DrawShot(BloodstrikePlayer.DemoShot shot)
        {
            string age = shot.Age < 0 ? "n/a" : $"{shot.Age:F0} ms";
            string result = (BloodstrikePlayer.ShotResult)shot.Outcome switch
            {
                BloodstrikePlayer.ShotResult.Hit => "命中" + BodyName(shot.Part),
                BloodstrikePlayer.ShotResult.Wall => "射线止于墙面",
                _ => "未命中"
            };
            Label(15,137,$"#{shot.Serial:00}   已结算 · {result}   /   HP {shot.Health}",Paper,16,true);
            Label(15,168,shot.LiveOnly ? "开火时已关闭回溯   /   实时判定" : shot.Rewound ? $"历史回溯   {age}   /   200 ms" :
                shot.Age > 200 ? $"已过期   {age}   /   按当前位姿判定" : "历史不可用   /   按当前位姿判定",shot.Rewound ? Mint : Amber);
            Label(15,193,shot.HistoryValid ? shot.HistoryHit ? "历史命中" : "历史未中" : "历史不可用",shot.HistoryValid ? Mint : Muted);
            Label(135,193,$"当前{(shot.LiveHit ? "命中" : "未中")}",Amber);
            Label(254,193,"射线",Blue);
            Vector3 axis = Vector3.ProjectOnPlane(shot.Direction,Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up,axis);
            Vector3 Offset(Vector3 point) => point-shot.Origin;
            float range = Mathf.Max(1,Offset(shot.Live).magnitude,shot.HistoryValid ? Offset(shot.History).magnitude : 0);
            float k = 76 / range;
            Vector2 Project(Vector3 p) => new(175 + k*Vector3.Dot(Offset(p),right), 301 - k*Vector3.Dot(Offset(p),axis));
            Bar(16,219,318,88,new Color(.04f,.10f,.15f));
            float end = 301 - Mathf.Min(79,shot.Distance*k*Vector3.Dot(axis,shot.Direction));
            Segment(new Vector2(175,301),new Vector2(175,end),Blue);
            if (end > 222) Bar(161,end,28,3,Paper);
            Ring(Project(shot.Live),4,Amber);
            if (shot.HistoryValid && AllowRewind) Ring(Project(shot.History),4,Mint);
            Label(15,311,$"画面 tick  {shot.Stamp.Tick:F1}     /     裁决 tick  {shot.ServerTick}",Muted);
        }
    }
}
