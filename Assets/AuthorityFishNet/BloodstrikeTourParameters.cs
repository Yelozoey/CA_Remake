using AuthorityPilot;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        // Show the policy being illustrated separately from the conditions and the observation.
        // In particular, switching F9 during playback never changes the original shot.
        private void DrawTourParameters(int index, float screenWidth, bool expanded=false)
        {
            if (index<0 && !OnStage) return;
            string title, key1, value1, key2, value2, key3, value3;
            bool standard;
            float tickMs=1000f/network.TimeManager.TickRate;
            if (!OnStage)
            {
                var s=shots[index];
                standard=AllowRewind && s.Rewound;
                title=standard ? "历史命中判定" : "只查当前姿态";
                key1="默认规则"; value1=$"回溯上限 {BloodstrikePlayer.MaxRewindSeconds*1000:F0} ms";
                key2="采样条件"; value2="自适应插值";
                key3=standard?"本发实测":"同一发";
                value3=standard ? $"画面年龄 {s.Age:F1} ms" : "仅作对照，不再扣血";
            }
            else if (RemoteChapter)
            {
                standard=ActiveBuffer==BufferMode.Adaptive;
                title=standard?"自适应插值":ActiveBuffer==BufferMode.Raw?"关闭插值":"固定缓冲";
                key1="默认范围"; value1=$"{BloodstrikePlayer.RenderDelayTicks-PoseClock.MaxFrameCredit:F1}–{BloodstrikePlayer.RenderDelayTicks+PoseClock.ExtraTicks:F1} tick";
                key2="模拟单程"; value2=$"{weakSocketDelay-LatencySpread}–{weakSocketDelay+LatencySpread} ms";
                key3=standard?"缓冲峰值":"当前缓冲";
                value3=standard ? (maxDelay>0?$"{maxDelay:F2} tick":"采集中") :
                    ActiveBuffer==BufferMode.Fixed?$"{BloodstrikePlayer.RenderDelayTicks:0} tick  /  {BloodstrikePlayer.RenderDelayTicks*tickMs:F1} ms":"0 tick";
            }
            else if (PredictChapter)
            {
                standard=Prediction;
                title=Prediction?"本地预测与重放":"等待服务器确认";
                key1="默认策略"; value1="先预测，再对账";
                key2="模拟单程"; value2=$"{weakSocketDelay} ms  /  丢包 {weakSocketLoss}%";
                float delay=Prediction?predictedMs:confirmedMs;
                key3="起步实测";
                value3=delay<0 || !sampleReady ? "采集中" : delay<1?"同一采样帧":$"{delay:F1} ms";
            }
            else if (CorrectChapter)
            {
                standard=Smooth;
                title=Smooth?"镜头平滑校正":"强制立即跳回";
                key1="默认规则"; value1=$"偏移 ≥ {PilotGame.SnapDistance:F1} m 跳回";
                key2="注入偏差"; value2=$"{ProbeError:F2} m";
                key3="镜头瞬跳"; value3=SectionTime<2 || correctionTestPending || testCount!=(Smooth?2:1) ?
                    "等待校正" : $"{lastCameraJump:F2} m";
            }
            else
            {
                standard=true;
                title="大偏差立即归位";
                key1="跳回阈值"; value1=$"{PilotGame.SnapDistance:F1} m";
                key2="模拟断流"; value2=$"双向 {RoundOutageSeconds:F0} 秒，保留连接";
                key3="首帧恢复"; value3=waitingForPose || recovery<=0?"等待收包":$"恢复后 {recovery:F0} ms";
            }
            Color color=standard?Mint:Amber;
            float x=screenWidth-341, y=expanded?544:OnStage?25:87;
            Bar(x,y,317,132,Ink);
            Bar(x,y,317,2,color);
            Bar(x+13,y+12,83,26,new Color(color.r,color.g,color.b,.14f));
            Label(x+22,y+12,standard?"项目默认":"对照测试",color,16,true);
            Label(x+108,y+11,title,Paper,17,true);
            Bar(x+15,y+45,287,1,Grid);
            Label(x+17,y+50,key1,Muted,15); Label(x+116,y+50,value1,Paper,16);
            Label(x+17,y+75,key2,Muted,15); Label(x+116,y+75,value2,Paper,16);
            Label(x+17,y+100,key3,Muted,15); Label(x+116,y+100,value3,color,16,true);
        }
    }
}
