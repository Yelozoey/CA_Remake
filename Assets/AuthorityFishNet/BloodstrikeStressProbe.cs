#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using AuthorityPilot;
using UnityEngine;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        internal sealed class PlaybackProbe
        {
            internal bool Down, Click, Authority;
            internal Action<string> Motion;
            internal KeyCode Key;
            internal int FireCount, DrawCount, ReloadCount, AckFire, AckDraw;
            internal int LastFrame;
        }

        internal PlaybackProbe ProbeInput { get; set; }
        internal (int Slot, string Text) MatchQaAmmo => (displayedAmmo.Slot, displayedAmmo.Label);
        internal int MatchQaShown => PresentedWeaponSlot;

        partial void SampleAutomation(ref FrameActions actions)
        {
            if (ProbeInput == null) return;
            actions = new FrameActions
            {
                Locked = true, Held = ProbeInput.Down, Pressed = ProbeInput.Click,
                Reload = ProbeInput.Key == KeyCode.R, Primary = ProbeInput.Key == KeyCode.Alpha1,
                Secondary = ProbeInput.Key == KeyCode.Alpha2
            };
            ProbeInput.Click = false;
            ProbeInput.Key = KeyCode.None;
        }

        partial void ObserveHandAction(string action, int item)
        {
            var probe = ProbeInput;
            if (probe == null) return;
            switch (action)
            {
                case "Fire": probe.FireCount++; if (probe.Authority) probe.AckFire++; break;
                case "TakeIn": probe.DrawCount++; if (probe.Authority) probe.AckDraw++; break;
                case "Reload": probe.ReloadCount++; break;
                default: return;
            }
            probe.LastFrame = Time.frameCount;
            probe.Motion?.Invoke(action);
            Debug.Log($"[CA Stress] motion={action} item={item} fromAuthority={probe.Authority} frame={Time.frameCount}");
        }

        internal void AssertPresentationActive()
        {
            int visible = 0;
            foreach (var rig in handRigs)
            {
                if (rig == null) continue;
                if (rig.Motion.enabled != (rig == activeRig)) throw new InvalidOperationException("Idle rig still animating");
                foreach (var renderer in rig.Renderers)
                {
                    if (renderer.forceRenderingOff == (rig == activeRig))
                        throw new InvalidOperationException("Renderer visibility leaked between slots");
                    if (renderer.enabled && !renderer.forceRenderingOff && renderer.gameObject.activeInHierarchy) visible++;
                }
            }
            if (visible == 0 || activeRig == null || renderedArms.vertexCount == 0)
                throw new InvalidOperationException("No active first-person presentation");
        }
    }
}

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private bool stressQa;
        private int stressAimCount;
        private float exposedYaw, exposedPitch;
        private PilotGame.PlaybackProbe Scripted => view.ProbeInput;

        partial void ConfigureStress(string[] args)
        {
            if (Array.IndexOf(args, "-qaStress") < 0) return;
            if (server || serverAddress != Loopback || bindAddress != Loopback || Application.isBatchMode ||
                Probe != null || Demo || Application.platform != RuntimePlatform.WindowsPlayer)
                throw new ArgumentException("Stress scenario requires a Windows graphical loopback client.");
            stressQa = true;
            CheckDelivery = Array.IndexOf(args, "-qaDelivery") >= 0;
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        }

        partial void StartStress(BloodstrikePlayer player)
        {
            if (!stressQa) return;
            view.ProbeInput = new PilotGame.PlaybackProbe();
            StartCoroutine(RunMatchQA(player));
        }

        partial void ObserveAuthority(bool active)
        {
            if (view.ProbeInput != null) Scripted.Authority = active;
        }

        partial void StressAim(float yaw, float pitch, ref bool handled)
        {
            if (!stressQa) return;
            handled = true;
            if (stressAimCount++ == 0) view.AimDirectProbe(yaw, pitch);
            else { exposedYaw = yaw; exposedPitch = pitch; }
        }

        private static void QaCheck(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        private IEnumerator RunMatchQA(BloodstrikePlayer player)
        {
            var routines=new Stack<IEnumerator>();
            routines.Push(RunStressQA(player));
            while(routines.Count>0)
            {
                object current=null;
                try
                {
                    var top=routines.Peek();
                    if(!top.MoveNext()){routines.Pop();continue;}
                    current=top.Current;
                }
                catch(Exception error)
                {
                    Debug.LogError("[CA Match QA] FAIL "+error.Message);
                    Application.Quit(1);
                    yield break;
                }
                if(current is IEnumerator nested) routines.Push(nested);
                else yield return current;
            }
            Application.Quit(0);
        }

        private static IEnumerator QaUntil(Func<bool> condition,string label,float seconds=12f)
        {
            double timeout=Time.realtimeSinceStartupAsDouble+seconds;
            while(!condition()&&Time.realtimeSinceStartupAsDouble<timeout) yield return null;
            QaCheck(condition(),label);
        }

        private IEnumerator RunStressQA(BloodstrikePlayer player)
        {
            yield return QaUntil(()=>stressAimCount>0 && player.Combat.Phase==BloodstrikeRoundPhase.Playing,"stress fixture was not ready");
            var other=ClientOpponent(player);
            QaCheck(other!=null&&other.Combat.Hp==100,"missing stress target");
            yield return new WaitForSecondsRealtime(.45f);
            int baselineDraw=Scripted.DrawCount;
            int baselineAckDraw=Scripted.AckDraw;
            Scripted.Down=true;
            yield return QaUntil(()=>player.Combat.Clip==0 && stressAimCount>=2,"held trigger did not empty the 30 round magazine",16);
            Scripted.Down=false;
            uint wallShots=player.Combat.ShotSerial;
            int wallAnimations=Scripted.FireCount;
            yield return new WaitForSecondsRealtime(.42f);
            QaCheck(wallShots==30 && player.Combat.ShotSerial==30 && other.Combat.Hp==100 &&
                player.Combat.LastShot==(byte)ShotResult.Wall && view.MatchQaAmmo==(11,"0/60"),"held trigger authority mismatch");
            QaCheck(wallAnimations==30 && Scripted.FireCount==wallAnimations && Scripted.AckFire==0,"unexpected opening fire count or late replay");
            Debug.Log($"[CA Stress] held AK accepted={wallShots} localFire={wallAnimations} extraLocalFire={wallAnimations-wallShots} ackFire={Scripted.AckFire} ammo=0/60 targetHp=100");
            
            Scripted.Key=KeyCode.R;
            yield return QaUntil(()=>player.Combat.Reloading,"R did not start reload");
            for(int i=0;i<4;i++)
            {
                Scripted.Key=KeyCode.R;
                yield return new WaitForSecondsRealtime(.12f);
            }
            yield return QaUntil(()=>!player.Combat.Reloading && view.MatchQaAmmo==(11,"30/30"),"reload refill mismatch");
            QaCheck(Scripted.ReloadCount==1,"repeat R duplicated reload animation");
            Debug.Log("[CA Stress] repeated R starts one reload, ammo=30/30");

            var rapid=new[]{KeyCode.Alpha2,KeyCode.Alpha1,KeyCode.Alpha2,KeyCode.Alpha1};
            for(int i=0;i<rapid.Length;i++)
            {
                Scripted.Key=rapid[i];
                int want=baselineDraw+i+1;
                yield return QaUntil(()=>Scripted.DrawCount>=want,"missing local draw");
                view.AssertPresentationActive();
                QaCheck(view.MatchQaShown==(i%2==0?12:11),"rapid local selection reverted");
            }
            yield return QaUntil(()=>player.Combat.WeaponSelection==4 && view.MatchQaAmmo==(11,"30/30"),"rapid switch state did not converge");
            yield return new WaitForSecondsRealtime(.32f);
            QaCheck(Scripted.DrawCount-baselineDraw==4 && Scripted.AckDraw==baselineAckDraw,"duplicate draw during rapid switch");
            Debug.Log("[CA Stress] rapid=2,1,2,1 localDraws=4 replayDraws=0 final=AK47 ammo=30/30");

            view.AimDirectProbe(exposedYaw,exposedPitch);
            for(int shot=1;shot<=2;shot++)
            {
                uint expected=30u+(uint)shot;
                int hp=100-27*shot;
                Scripted.Click=true;
                yield return QaUntil(()=>player.Combat.ShotSerial==expected && other.Combat.Hp==hp,"exposed AK damage");
                QaCheck(view.MatchQaAmmo==(11,$"{30-shot}/30") && player.Combat.LastShot==(byte)ShotResult.Hit,"exposed AK HUD");
                yield return new WaitForSecondsRealtime(.24f);
            }
            Scripted.Key=KeyCode.Alpha2;
            yield return QaUntil(()=>player.Combat.WeaponSelection==5 && view.MatchQaAmmo==(12,"10/30"),"G17 not confirmed");
            yield return new WaitForSecondsRealtime(.26f);
            Scripted.Click=true;
            yield return QaUntil(()=>player.Combat.ShotSerial==33 && other.Combat.Hp==26,"G17 hit inconsistent");
            QaCheck(view.MatchQaAmmo==(12,"9/30") && player.Combat.LastShot==(byte)ShotResult.Hit,"G17 HUD mismatch");

            Scripted.Key=KeyCode.R;
            yield return QaUntil(()=>player.Combat.Reloading,"pistol R did not start");
            Scripted.Key=KeyCode.Alpha1;
            yield return QaUntil(()=>player.Combat.WeaponSelection==6 && !player.Combat.Reloading && view.MatchQaAmmo==(11,"28/30"),"switch mid reload did not cancel");
            Scripted.Key=KeyCode.Alpha2;
            yield return QaUntil(()=>player.Combat.WeaponSelection==7 && view.MatchQaAmmo==(12,"9/30"),"cancelled reload changed pistol ammo");
            yield return new WaitForSecondsRealtime(1.65f);
            QaCheck(Scripted.AckFire==0 && Scripted.AckDraw==baselineAckDraw &&
                wallAnimations==30 && Scripted.FireCount==wallAnimations+3 && Scripted.DrawCount==baselineDraw+7 && Scripted.ReloadCount==2 &&
                view.MatchQaAmmo==(12,"9/30") && player.Combat.ShotSerial==33 && other.Combat.Hp==26,
                "animation replay or final ammo/HP mismatch");
            view.AssertPresentationActive();
            QaCheck(player.Combat.LastAccepted == player.Combat.ResolvedRequest, "unresolved input after final action");
            player.VerifyDelivery();
            Debug.Log($"[CA Stress] localFire={Scripted.FireCount} accepted=33 localDraw=7 ackFire=0 ackDraw=0 reloadStarts=2 cancelled=1");
            Debug.Log("[CA Stress] stress PASS wall=30 AKhits=2 G17hits=1 targetHp=26 AK47=28/30 G17=9/30");
        }
    }
}

#endif
