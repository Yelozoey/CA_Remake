using System.Collections.Generic;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeEchoView
    {
        private BloodstrikeRemoteVisual stageBody;
        private GameObject stagePrefab;

        internal Vector2 ProjectStage(Vector3 point)
        {
            var screen = lens.WorldToScreenPoint(point);
            return new Vector2(screen.x,Screen.height-screen.y)/Mathf.Min(Screen.width/1280f,Screen.height/720f);
        }

        internal void ShowStage(BloodstrikePlayer other, GameObject prefab, Vector3 center, bool remote,
            Vector3 feet, float yaw, byte motion, double tick, Vector3 marker, bool showMarker, bool close)
        {
            if (HasBody) replayBody.gameObject.SetActive(false);
            if (concealed!=other.EchoSource) SetConcealed(other.EchoSource);
            if (stageBody==null || stagePrefab!=prefab)
            {
                if (stageBody!=null) { stageBody.gameObject.SetActive(false); Destroy(stageBody.gameObject); }
                stagePrefab=prefab;
                stageBody=Instantiate(prefab).GetComponent<BloodstrikeRemoteVisual>();
                stageBody.UseLegacyLighting(room.LegacyProbes);
            }
            stageBody.gameObject.SetActive(true);
            Vector3 towards=remote ? Vector3.forward : Vector3.left;
            Vector3 camera=center-towards*(close?3.35f:4.22f)+Vector3.up*1.35f;
            lens.transform.SetPositionAndRotation(camera,Quaternion.LookRotation(center+Vector3.up-camera));
            stageBody.transform.SetPositionAndRotation(feet,Quaternion.Euler(0,yaw,0));
            stageBody.ShowReplay(motion,tick);
            if (showMarker && (marker-feet).sqrMagnitude>.0025f)
            {
                moving.Bake(stageBody);
                float intensity=Mathf.Clamp01(Vector3.Distance(marker,feet)*3);
                Emit(moving,marker,Quaternion.Euler(0,yaw,0),remote?Gold:Cyan,.72f*intensity,
                    1f,Mathf.Repeat(Time.unscaledTime,2)*1.3f);
            }
        }
    }

    public sealed partial class BloodstrikeSession
    {
        private struct StageSample
        {
            internal float At;
            internal Vector3 Feet, Reference;
            internal byte Motion;
            internal double Tick;
            internal float Yaw;
        }

        private readonly List<StageSample> track=new(160);
        private float sectionStart, largestSeparation, cutShift, cutResidual;
        private int stagedFrames;
        private Vector3 sectionFeet, correctionFrom, correctionTo, lostFeet, shownFeet, referenceFeet, cameraFeet;
        private bool OnStage => tourActive && replayAge>=20 && replayAge<73;
        private float SectionTime => replayAge-sectionStart;
        private bool movingKey, sampleReady;
        private float played;
        private bool RemoteChapter => replayAge<36;
        private bool PredictChapter => replayAge>=36 && replayAge<50;
        private bool CorrectChapter => replayAge>=50 && replayAge<64;

        // Hold raw packets at their actual arrival time. Smooth only continuously rendered samples.
        private StageSample ReplayTrack(float at,bool hold)
        {
            int j=0;
            while(j+1<track.Count && track[j+1].At<=at) j++;
            var a=track[j];
            if(hold || j+1==track.Count) return a;
            var b=track[j+1];
            float k=Mathf.InverseLerp(a.At,b.At,at);
            a.Feet=Vector3.Lerp(a.Feet,b.Feet,k);
            a.Tick+=(b.Tick-a.Tick)*k;
            return a;
        }

        private float CameraResidual(float t)
        {
            if(traceCount<1) return 0;
            int i=0;
            float x=35+248*Mathf.Clamp01(t);
            while(i+1<traceCount && trace[i+1].x<=x) i++;
            var a=trace[i]; var b=trace[Mathf.Min(i+1,traceCount-1)];
            float value=Mathf.Lerp(a.y,b.y,Mathf.InverseLerp(a.x,b.x,x));
            return Mathf.Clamp01((322-value)/46f);
        }

        private void RenderNetworkStage(BloodstrikeEchoView fx,BloodstrikePlayer other)
        {
            stagedFrames++;
            float t=SectionTime;
            bool remote=RemoteChapter;
            Vector3 center=sectionFeet+Vector3.forward*1.05f;
            var s=new StageSample { Feet=demoOwner.Motor.Position, Reference=authority, Tick=0, Motion=0 };
            bool ghost=false;
            if(remote)
            {
                center=new Vector3(-.62f,.02f,18.45f);
                var pose=other.PresentedPose;
                s=new StageSample { At=t-.5f,Feet=pose.Feet,Reference=other.LatestPose.Feet,
                    Motion=pose.Motion,Tick=other.PresentedView.Tick,Yaw=pose.Yaw };
                if(s.At>=0 && s.At<.82f) track.Add(s);
                sampleReady=t>=1.35f && track.Count>1;
                if(sampleReady)
                {
                    played=Mathf.Clamp01((t-1.35f)/(sectionStart==30 ? 4.3f : 3.48f))*.8f;
                    s=ReplayTrack(played,ActiveBuffer==BufferMode.Raw);
                    largestSeparation=Mathf.Max(largestSeparation,(s.Feet-s.Reference).magnitude);
                    ghost=ActiveBuffer!=BufferMode.Raw;
                }
                else s=track.Count>0 ? track[0] : s;
            }
            else if(PredictChapter)
            {
                center=sectionFeet+Vector3.forward*.5f;
                s.At=Time.unscaledTime-measureAt;
                if (t<.65f) track.Clear();
                if (t>=.65f && s.At>=0 && s.At<.98f && motionTests==(Prediction?2:1))
                {
                    if(track.Count==0) track.Add(new StageSample {At=-.01f,Feet=inputStart,Reference=inputStart});
                    s.Tick=s.At*30;
                    track.Add(s);
                }
                sampleReady=t>=1.78f && track.Count>1;
                played=Mathf.Clamp((t-1.9f)/5f,-.01f,.96f);
                movingKey=sampleReady && played>=0 && played<.28f;
                if(sampleReady)
                {
                    s=ReplayTrack(played,false);
                    Vector3 change=s.Feet-ReplayTrack(played-.045f,false).Feet;
                    s.Motion=BloodstrikeRemoteVisual.MotionFor(1,0,change/.045f,false);
                    ghost=Prediction && (s.Feet-s.Reference).magnitude>.12f;
                }
                else s.Feet=sectionFeet;
            }
            else if(CorrectChapter)
            {
                bool ready=!correctionTestPending && testCount==(Smooth?2:1);
                Vector3 origin=ready?correctionFrom:sectionFeet+Vector3.forward*.55f;
                Vector3 dest=ready?correctionTo:sectionFeet;
                center=(origin+dest)*.5f;
                s.Feet=t<2?origin:dest;
                cameraFeet=t<2?origin:Vector3.Lerp(dest,origin,CameraResidual((t-2)/3.8f));
                s.Reference=origin;
                ghost=t>=2 && t<5.5f;
            }
            else
            {
                bool back=!waitingForPose && cutShift>1.5f;
                s.Reference=back ? lostFeet : sectionFeet;
                ghost=!back || t<6.4f;
                s.Tick=t*30;
                if (t<.32f) s.Motion=6;
            }
            shownFeet=s.Feet; referenceFeet=s.Reference;
            fx.ShowStage(other,remote?other.EchoLocalModel:demoOwner.EchoLocalModel,center,remote,
                s.Feet,s.Yaw,s.Motion,s.Tick,s.Reference,ghost,CorrectChapter);
        }

        private void StageCaption()
        {
            float t=SectionTime;
            string chapter, line, detail, tag;
            Color accent=Mint;
            if(RemoteChapter)
            {
                bool raw=ActiveBuffer==BufferMode.Raw;
                chapter="02   /   远端插值     ·     "+(raw?"关闭":ActiveBuffer==BufferMode.Fixed?"固定缓冲":"自适应缓冲");
                line=raw?"新位置到了，人才往前跳":"两次更新之间，人物也在移动";
                detail=raw?"留意脚步停顿，再看下一段对照":ActiveBuffer==BufferMode.Fixed?
                    "橙色是最新快照，实体是屏幕位置":"网络抖动时，客户端会多等一点再播放";
                tag=sampleReady?"慢放中":"采样中";
                if(raw) accent=Amber;
            }
            else if(PredictChapter)
            {
                chapter="03   /   本地预测     ·     "+(Prediction?"开启":"关闭");
                float delay=Prediction?predictedMs:confirmedMs;
                line=Prediction?"按下移动键，角色先走":"等服务器确认，角色才走";
                detail=!sampleReady?"两次测试都向前移动同样长的时间":
                    Prediction?"青色是最近收到的服务器位置":"留意按键亮起到角色起步的间隔";
                if(delay>=0 && played>.76f && sampleReady) detail=delay<1?"本次按键与起步发生在同一帧":$"本次从输入到起步约 {delay:F0} 毫秒";
                tag=!sampleReady?"准备中":movingKey?"W 按下":"已松开";
                if(!Prediction) accent=Amber;
            }
            else if(CorrectChapter)
            {
                chapter="04   /   位置校正     ·     "+(Smooth?"平滑跟随":"立即跳回");
                line=t<2?"给本地角色加入 0.55 米偏差":Smooth?"角色已归位，镜头慢慢跟上":"角色和镜头同时跳回";
                detail=t<2?"观察脚下的镜头标记":t<5.5f?"青色是校正前的位置，白点跟随镜头":"两次测试的最终位置相同";
                tag=t<2?"有偏差":"已校正";
                if(!Smooth) accent=Amber;
            }
            else
            {
                chapter="05   /   断网恢复     ·     "+(waitingForPose?"双向断流":"数据恢复");
                line=waitingForPose?"收不到新消息，本地继续预测":cutShift>1.5f?"偏差过大，角色立即归位":"等待位置校正";
                detail=waitingForPose?"青色保留断流前的位置":t<6.4f?"青色保留恢复前的预测位置":"客户端已重新跟随服务器";
                tag=waitingForPose?"本地预测":"已恢复";
                if(waitingForPose) accent=Amber;
            }
            Bar(24,25,436,112,Ink);
            Label(41,34,chapter,accent,15,true);
            Label(40,62,line,Paper,22,true);
            Label(41,100,detail,Muted,16);
            Bar(24,135,436*Mathf.Clamp01(replayAge/77),2,accent);
            ActorTag(shownFeet,tag,PredictChapter && movingKey?Mint:Paper,0);
            if(CorrectChapter)
            {
                var p=echo.ProjectStage(cameraFeet);
                Ring(p,8,Paper);
                Bar(p.x-2,p.y-2,5,5,Color.white);
                Bar(p.x-30,p.y+17,60,31,Ink);
                Label(p.x-17,p.y+20,"镜头",Paper,16,true);
            }
            if(PredictChapter || replayAge>=64)
            {
                float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
                float x=Screen.width/scale*.5f;
                Bar(x-140,Screen.height/scale-86,280,51,Ink);
                string msg=PredictChapter?(!sampleReady?"采集移动输入":played<0?"准备按键":movingKey?"W   正在按下":"W   已松开"):
                    waitingForPose?$"断流剩余  {Mathf.Max(0,cutUntil-Time.unscaledTime):F1} 秒":$"恢复后校正了 {cutShift:F2} 米";
                Label(x-msg.Length*9,Screen.height/scale-75,msg,PredictChapter && movingKey?Mint:accent,19,true);
            }
        }
    }
}
