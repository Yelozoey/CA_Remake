using System;
using System.Collections;
using System.IO;
using AuthorityPilot;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private string recordPath;
        private int tourStep;

        private void ConfigureRecording(string[] args, Func<bool> readyForCapture = null, Func<bool> stopCapture = null,
            Func<double> timeline = null)
        {
            int i = Array.IndexOf(args, "-fishRecord");
            if (i < 0 || i + 1 >= args.Length) return;
            recordPath = Path.GetFullPath(args[i+1]);
            Directory.CreateDirectory(recordPath);
            StartCoroutine(CaptureTour(readyForCapture ?? (() => tourActive), stopCapture ?? (() => verifyingLive),
                timeline ?? (() => Time.unscaledTimeAsDouble - tourStart)));
        }

        private bool tourActive, measuringInput, verifyingLive;
        private int beforeLiveCheck;
        private float replayAge;
        private float tourStart, tourAge, measureAt, predictedMs = -1, confirmedMs = -1;
        private Vector3 inputStart;
        private string lesson, explanation;
        private float maxJitter, maxDelay, onResidual, offResidual;
        private int rawCount, fixedCount, adaptiveCount, motionTests;
        private static readonly float[] Steps = {0, 8, 12.5f, 20, 25, 30, 36, 43, 50, 57, 64, 73, 77};

        private bool openingReplay;
        private void BeginTour(bool opening=false)
        {
            if (tourActive || waitingForPose || shots.Count < 3) return;
            if (opening && recordPath==null && (!shots[1].HistoryHit || shots[1].LiveHit || !shots[1].Rewound))
            {
                toast = "本次没有命中差异，可查看详情";
                toastUntil=Time.unscaledTime+3;
                return;
            }
            openingReplay = opening && recordPath == null;
            replayAge = tourAge = 0;
            if(recordPath != null && (!shots[1].HistoryHit || shots[1].LiveHit || !shots[1].Rewound ||
                shots[1].Outcome != (byte)BloodstrikePlayer.ShotResult.Hit))
            {
                Debug.LogError("[CA Stage] No contrasting sample. Discard this capture.");
                Application.Quit(1);
                return;
            }
            tourActive = true;
            track.Clear();
            stagedFrames=0;
            largestSeparation=0;
            cutShift=0;
            view.DemoSpectator=false;
            details = false;
            recovery = 0;
            visible = Prediction = Smooth = AllowRewind = true;
            view.PauseDirectInput();
            view.ClearVisualError();
            tourStart = Time.unscaledTime;
            tourStep = testCount = motionTests = rawCount = fixedCount = adaptiveCount = 0;
            maxJitter = maxDelay = onResidual = offResidual = 0;
            predictedMs = confirmedMs = -1;
            demoOwner.SetDemoNetwork(0);
            Debug.Log("[CA Compare] guided tour started");
        }

        private void StopTour()
        {
            tourActive = measuringInput = false;
            view.DemoSpectator=false;
            echo?.ResetEcho();
            lesson = explanation = null;
            Prediction = Smooth = AllowRewind = true;
            Buffer = BufferMode.Adaptive;
            demoOwner.SetDemoNetwork(0);
            view.ResumeDirectInput();
            selected = -1;
        }

        private void UpdateTour(float now)
        {
            if (!tourActive) return;
            replayAge = now - tourStart;
            if (openingReplay && replayAge >= 20f)
            {
                StopTour();
                page=4;
                toast="F4 回看开火    F12 完整演示";
                toastUntil=now+3f;
                return;
            }
            tourAge = replayAge;
            view.DemoSpectator=OnStage;
            var other = ClientOpponent(demoOwner);
            if (other == null) return;
            if (measuringInput && Vector3.ProjectOnPlane(demoOwner.Motor.Position-inputStart, Vector3.up).magnitude > .03f)
            {
                float ms = (now-measureAt)*1000;
                if (Prediction) predictedMs = ms;
                else confirmedMs = ms;
                Debug.Log($"[CA Compare] motor response prediction={Prediction} elapsedMs={ms:F1}");
                measuringInput = false;
            }
            if (page == 3)
            {
                if (Buffer == BufferMode.Raw && other.PresentedView.Earlier == other.PresentedView.Later) rawCount++;
                else if (other.PresentedView.Earlier != other.PresentedView.Later)
                {
                    if (Buffer == BufferMode.Fixed) fixedCount++;
                    if (Buffer == BufferMode.Adaptive)
                    {
                        adaptiveCount++;
                        maxJitter = Mathf.Max(maxJitter, (float)other.Playback.JitterMs);
                        maxDelay = Mathf.Max(maxDelay, (float)other.Playback.DelayTicks);
                    }
                }
            }
            // Recording-only integration check after the last video frame. Send a fresh real
            // request with F9 disabled and require the server to return its chosen path.
            if (verifyingLive)
            {
                if (shots.Count == beforeLiveCheck && tourAge < 80) return;
                var last = shots[shots.Count - 1];
                bool ok = shots.Count > beforeLiveCheck && last.LiveOnly && !last.Rewound && last.HistoryValid;
                Debug.Log($"[CA Compare] serverLiveOnly={ok} historyValid={last.HistoryValid} result={last.Outcome}");
                FinishTour(ok);
                return;
            }
            if (tourStep >= Steps.Length || tourAge < Steps[tourStep]) return;
            track.Clear();
            sectionStart=Steps[tourStep];
            sectionFeet=demoOwner.Motor.Position;
            switch (tourStep)
            {
                case 0:
                    DemoKey(4); selected = 1;
                    lesson = "01   /   开火时刻";
                    explanation = "瞄准正在横穿空地的对手。";
                    break;
                case 1:
                    selected = 1; DemoKey(9);
                    lesson = "02   /   同一发 · 关闭回溯";
                    explanation = "只查询当前姿态，保留原判定，不重复扣血。";
                    break;
                case 2:
                    DemoKey(9);
                    lesson = "02   /   同一发 · 开启回溯";
                    explanation = "青色还原开火时的位置，按骨骼受击体判定。";
                    break;
                case 3:
                    demoOwner.SetDemoNetwork(3); Buffer = BufferMode.Adaptive; DemoKey(8);
                    lesson = "03   /   关闭插值 · 直接跳到最新快照";
                    explanation = "位置随数据包跳变。现在加入 5 至 75 ms 延迟。";
                    break;
                case 4:
                    DemoKey(8);
                    lesson = "03   /   固定缓冲 · 约 67 ms";
                    explanation = "实体是当前画面，橙色是最新快照。";
                    break;
                case 5:
                    DemoKey(8);
                    lesson = "03   /   自适应缓冲";
                    explanation = "抖动增大时多留一点余量，稳定后缓慢缩短。";
                    break;
                case 6:
                    demoOwner.SetDemoNetwork(1); DemoKey(7);
                    lesson = "04   /   关闭预测 · 等待服务器";
                    explanation = "相同的往返移动，观察输入到角色起步的时间。";
                    break;
                case 7:
                    DemoKey(7);
                    lesson = "04   /   开启预测 · 先在本地移动";
                    explanation = "输入立即参与模拟，之后仍由服务器纠正。";
                    break;
                case 8:
                    demoOwner.SetDemoNetwork(0); DemoKey(10); DemoKey(11);
                    lesson = "05   /   硬校正 · 注入 0.55 m 偏差";
                    explanation = "逻辑和镜头同时回到正确位置。";
                    break;
                case 9:
                    DemoKey(10); DemoKey(11);
                    lesson = "05   /   平滑校正 · 同样的偏差";
                    explanation = "碰撞立即恢复，镜头保留偏移并逐渐消除。";
                    break;
                case 10:
                    DemoKey(6);
                    cutShift = 0;
                    lesson = "06   /   双向断流 3 秒";
                    explanation = "断流时继续预测，偏差过大时直接校正。";
                    break;
                case 11:
                    DemoKey(4); selected = 1;
                    lesson = "回看第二发   /   只有一次实际结算";
                    explanation = "切换判定时刻只做对照，不重复扣血。";
                    Debug.Log($"[CA Compare] rawFrames={rawCount} fixedBlends={fixedCount} adaptiveBlends={adaptiveCount} jitterMax={maxJitter:F1} delayMax={maxDelay:F2} tests={testCount} cameraResidual={view.VisualError.magnitude:F4}");
                    break;
                case 12:
                    if (recordPath == null) { FinishTour(true); return; }
                    verifyingLive = true;
                    beforeLiveCheck = shots.Count;
                    DemoKey(9);
                    demoOwner.FireAt(testYaw, testPitch, other.PresentedView);
                    return;
            }
            Debug.Log($"[CA Demo] tour step={tourStep} page={page} time={tourAge:F2}");
            tourStep++;
        }

        private void FinishTour(bool liveOk)
        {
            Debug.Log($"[CA Stage] frames={stagedFrames} snapshotGap={largestSeparation:F3} outageShift={cutShift:F3} residual={cutResidual:F3}");
            bool pass = stagedFrames>80 && largestSeparation>.08f && cutShift>1.5f && cutResidual<.15f && liveOk && shots.Count >= 3 && recovery > 0 && testCount == 2 && rawCount > 0 &&
                fixedCount > 0 && adaptiveCount > 0 && maxDelay > 2.05f && predictedMs >= 0 &&
                confirmedMs > predictedMs && offResidual < .01f && onResidual > .25f && view.VisualError.magnitude < .01f;
            Debug.Log($"[CA Demo] tour complete shots={shots.Count} peak={peak:F3} recoveryMs={recovery:F0} compare={pass}");
            StopTour();
            if (recordPath != null) Application.Quit(pass ? 0 : 1);
        }

        internal void MoveDuringTour(ref MoveInput input)
        {
            if (!tourActive) return;
            float time = Time.unscaledTime-tourStart;
            if (time >= 36f && time < 50f)
            {
                float phase = time >= 43 ? time - 43.65f : time - 36.65f;
                if (phase >= 0 && phase < .28f && motionTests == (Prediction ? 1 : 0))
                {
                    motionTests++;
                    measureAt = Time.unscaledTime;
                    inputStart = demoOwner.Motor.Position;
                    measuringInput = true;
                }
                var axis = phase >= 0 && phase < .28f ? Vector2.up :
                    phase >= 1.15f && phase < 1.43f ? Vector2.down : Vector2.zero;
                input = new MoveInput(0, axis, testYaw, 4);
            }
            if (waitingForPose && cutUntil - Time.unscaledTime > 2.68f)
                input = new MoveInput(0, Vector2.up, testYaw, 0);
        }

        private IEnumerator CaptureTour(Func<bool> readyForCapture, Func<bool> stopCapture, Func<double> timeline)
        {
#if UNITY_EDITOR || DEBUG
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var wait = new WaitForEndOfFrame();
                using var recorder = new BloodstrikeFrameRecorder(recordPath);
                yield return new WaitUntil(readyForCapture);
                while (true)
                {
                    yield return wait;
                    if (stopCapture()) yield break;
                    recorder.Capture(timeline());
                }
            }
#endif
            yield return new WaitUntil(readyForCapture);
            double next = 0;
            int frame = 0;
            var end = new WaitForEndOfFrame();
            while (true)
            {
                yield return end;
                if (stopCapture()) yield break;
                double now = Time.realtimeSinceStartupAsDouble;
                if (now < next) continue;
                next = now + 1.0/24;
                var texture = ScreenCapture.CaptureScreenshotAsTexture();
                string file = Path.Combine(recordPath, $"{frame++:D4}.jpg");
                File.WriteAllBytes(file, texture.EncodeToJPG(90));
                Destroy(texture);
                File.AppendAllText(Path.Combine(recordPath, "timing.txt"), now.ToString("F5", System.Globalization.CultureInfo.InvariantCulture) + "\n");
            }
        }
    }
}
