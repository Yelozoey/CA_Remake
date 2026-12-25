using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private BloodstrikeEchoView echo;
        private bool details;
        private float toastUntil;
        private string toast;

        internal void CaptureEcho(BloodstrikePlayer owner, uint request)
        {
            if (echo == null) return;
            var opponent = ClientOpponent(owner);
            if (opponent != null) echo.Capture(request,opponent.EchoSource);
        }

        private static string BodyName(int part) => part switch
        {
            1 => "头部", 2 => "胸部", 3 => "腹部", 4 => "腿部", 5 => "手臂", _ => ""
        };

        private int ShotIndex => selected < 0 ? shots.Count-1 : selected;
        private bool ShowingCorrection => testCount > 0 && recovery == 0 && !waitingForPose &&
            traceCount > 0 && Time.unscaledTime - traceStart < 2.6f;

        internal void DrawEcho(BloodstrikeEchoView fx)
        {
            if (!visible || view == null || demoOwner == null) { fx.ResetEcho(); return; }
            var other = ClientOpponent(demoOwner);
            if (OnStage && other != null && other.EchoSource != null)
            {
                RenderNetworkStage(fx,other);
                return;
            }
            if (page == 2 && ShowingCorrection && !details)
            {
                // Replay the sampled camera offset at 1/6 speed. The real motor already reconciled.
                float t = Mathf.Clamp01((Time.unscaledTime - traceStart)/1.8f);
                float x = 35 + 248*t;
                int i=0;
                while(i+1<traceCount && trace[i+1].x<=x) i++;
                Vector2 a=trace[i], b=trace[Mathf.Min(i+1,traceCount-1)];
                float y=Mathf.Lerp(a.y,b.y,Mathf.InverseLerp(a.x,b.x,x));
                fx.ShowCorrection(demoOwner.EchoLocalModel,traceStart,.55f*Mathf.Clamp01((322-y)/46));
                return;
            }
            if (other == null || other.EchoSource == null || other.EchoSource.Body == null)
            { fx.ResetEcho(); return; }
            if (page == 3 && other.EchoSource.isActiveAndEnabled && other.PresentedView.Earlier > 0)
                fx.ShowRemote(other);
            else if (page == 4 && ShotIndex >= 0 && (selected >= 0 || resumeTime > 0 && Time.unscaledTime < echoUntil))
            {
                var shot = shots[ShotIndex];
                if (shot.HistoryValid || shot.LiveOnly)
                    fx.ShowShot(other,shot,ShotIndex,AllowRewind,tourActive && selected >= 0,replayAge);
                else fx.ResetEcho();
            }
            else fx.ResetEcho();
        }
        private float echoUntil;
        private void ActorTag(Vector3 feet,string text,Color tint,float dx)
        {
            var point=echo.LabelAnchor(feet);
            float x=point.x+dx;
            float y=Mathf.Max(point.y-42,82);
            Segment(new Vector2(x,y+29),new Vector2(point.x,point.y+6),tint,1.5f);
            Bar(x-50,y,100,30,Ink);
            Bar(x-50,y,100,2,tint);
            Label(x-text.Length*8,y+3,text,tint,16,true);
        }

        private void DrawStory(BloodstrikePlayer.DemoShot shot)
        {
            int step=replayAge < 4 ? 0 : replayAge < 8 ? 1 : replayAge < 12.5f ? 2 : replayAge < 16.5f ? 3 : 4;
            Color ink = step==2 ? Amber : Mint;
            string title=step switch {
                0=>"开火瞬间", 1=>"时间慢放", 2=>"只看现在", 3=>"查回开火时刻", _=>"服务器结算" };
            string line=step switch {
                0=>"开火时，准星对准了对手",
                1=>"对手继续跑，准星保持不动",
                2=>shot.LiveHit ? "现在仍在准星内" : "按现在的位置判定，会落空",
                3=>$"回溯 {shot.Age:F0} 毫秒，核对开火时的位置",
                _=>shot.HistoryHit ? $"命中{BodyName(shot.HistoryPart)}，对手生命 100 → {shot.Health}" : "历史位置也未命中" };
            Bar(24,25,385,88,Ink);
            Label(41,34,$"射击回溯     /     {step+1}   {title}",ink,15,true);
            Label(40,65,line,Paper,21,true);
            for(int j=0;j<5;j++) Bar(24+78*j,110,73,3,j<=step?ink:Grid);
            if (echo == null || !echo.HasBody) return;
            bool both=step>=3;
            float side=echo.LabelAnchor(shot.Live).x>=echo.LabelAnchor(shot.History).x ? 1 : -1;
            ActorTag(echo.ReplayedFeet,step==0?"开火时":step==1?"移动中":"现在",step<2?Paper:Amber,both?35*side:0);
            if (both) ActorTag(shot.History,"开火时",Mint,-35*side);
            float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
            Vector2 center=new Vector2(Screen.width,Screen.height)*.5f/scale;
            if (step==0 || step==4)
            {
                float age=step==0 ? replayAge : replayAge-16.5f;
                Ring(center,18+22*Mathf.Exp(-age*4),step==0?Paper:Mint);
            }
        }

        private void CompactHud(int index)
        {
            if (OnStage) { StageCaption(); return; }
            if (tourActive && page==4 && index==1 && shots[index].HistoryValid && shots[index].Rewound)
            {
                DrawStory(shots[index]);
                return;
            }
            string topic, line;
            string gold = null, cyan = null;
            Color accent = Mint;
            if (resumeTime==0) { topic="血战回廊   /   双端联机"; line="正在记录本次交火"; }
            else if (page==4 && selected<0 && Time.unscaledTime>echoUntil && !tourActive)
            {
                topic="血战回廊   /   自由操作";
                line="F4 回看开火    F12 完整演示";
            }
            else if (page == 4 && index >= 0)
            {
                var shot = shots[index];
                bool use = shot.HistoryValid && AllowRewind;
                bool hit = use ? shot.HistoryHit : shot.LiveHit;
                topic = $"第 {shot.Serial} 发   /   " + (use ? $"回溯 {shot.Age:F0} ms" : shot.Age>200 ? "历史过期" : "实时位置");
                if (!hit && shot.Outcome == (byte)BloodstrikePlayer.ShotResult.Wall && !shot.HistoryHit && shot.Age <= 200) line="墙体阻挡";
                else if (shot.Age > 200) line = "超出窗口，按当前位置判定";
                else if (hit) line = "命中" + BodyName(use ? shot.HistoryPart : shot.LivePart);
                else line = "未命中";
                if (!use || !hit) accent=Amber;
                if (shot.HistoryValid && (selected>=0 || Time.unscaledTime < echoUntil) && Vector3.Distance(shot.Live,shot.History)>.06f)
                {
                    gold = "当前实体";
                    cyan = use ? "开火时" : null;
                }
            }
            else if (page == 3)
            {
                topic="远端移动   /   " + (ActiveBuffer == BufferMode.Raw ? "关闭插值" : ModeLabel + "插值");
                line=ActiveBuffer == BufferMode.Raw ? "收到快照才移动" : "在两帧之间平滑移动";
                if (ActiveBuffer != BufferMode.Raw) { gold="最新快照"; cyan="屏幕位置"; }
                if (ActiveBuffer == BufferMode.Raw) accent=Amber;
            }
            else if (page == 2)
            {
                bool showMove = tourActive && tourAge<24;
                if (waitingForPose || recovery>0)
                {
                    topic="网络恢复";
                    line = waitingForPose ? $"断流中   {Mathf.Max(0,cutUntil-Time.unscaledTime):F1} 秒" :
                        peak>=1.5f ? "偏差过大，立即复位" : "已恢复同步";
                    if (waitingForPose) accent=Amber;
                }
                else if (!showMove && (ShowingCorrection || correctionTestPending || tourActive))
                {
                    topic="镜头校正   /   偏移慢放";
                    line=Smooth ? "位置已修正，镜头平滑跟进" : "位置和镜头同时跳回";
                    if (!Smooth) accent=Amber;
                    if (ShowingCorrection) { gold="偏差起点"; cyan="镜头位置"; }
                }
                else
                {
                    topic="本地移动   /   " + (Prediction ? "开启预测" : "关闭预测");
                    line=Prediction ? "输入后立即移动" : "等待服务器确认";
                    if (!Prediction) accent=Amber;
                }
            }
            else { topic = "血战回廊   /   双端演示"; line = "等待首个判定"; }
            if (!tourActive && toastUntil > Time.unscaledTime) { topic="演示设置"; line=toast; }
            float width = Mathf.Clamp(58 + Mathf.Max(topic.Length * 11,line.Length * 22),226,400);
            Bar(22,22,width,79,new Color(.018f,.045f,.068f,.82f));
            Bar(22,22,3,79,accent);
            Label(39,31,topic,accent,14,true);
            Label(38,57,line,Paper,21,true);
            if (gold != null)
            {
                Bar(22,101,width,31,new Color(.018f,.045f,.068f,.82f));
                Bar(40,112,8,8,page==4?Paper:Amber);
                Label(55,104,gold,Paper,14);
                if (cyan != null)
                {
                    Bar(136,112,8,8,Mint);
                    Label(151,104,cyan,Paper,14);
                }
            }
            if (tourActive) Bar(22,gold == null ? 100 : 131,width*Mathf.Clamp01(replayAge/77f),2,accent);
            else if (resumeTime>0)
            {
                Bar(22,gold == null ? 110 : 141,196,29,new Color(.018f,.045f,.068f,.62f));
                Label(32,gold == null ? 112 : 143,page==4 ? "Tab  详情       ← → 逐发查看" : "Tab  详情       F12  自动演示",Paper,13);
            }
        }
    }
}
