using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using FishNet.Managing.Timing;
using FishNet.Transporting.Tugboat;
using LiteNetLib;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        internal bool WeakSample { get; private set; }
        internal bool ShotTimingProbe { get; private set; }
        private string weakObserverEvidence;
        private bool weakSocketSimulation;
        private int weakSocketDelay, weakSocketLoss;

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long counter);

        [DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceFrequency(out long frequency);

        // All three local Windows players share the native counter. Unity's managed Stopwatch may use a process-local origin.
        internal static long ShotTimingClock()
        {
            QueryPerformanceCounter(out long counter);
            return counter;
        }

        private void ConfigureWeakSample(string[] args)
        {
            int flag = Array.IndexOf(args, "-fishWeakSample");
            if (flag < 0) return;
            if (!Debug.isDebugBuild || serverAddress != Loopback || bindAddress != Loopback || flag + 2 >= args.Length ||
                !int.TryParse(args[flag + 1], out int delay) || delay < 0 || delay > 300 ||
                !double.TryParse(args[flag + 2], NumberStyles.Number, CultureInfo.InvariantCulture, out double loss) ||
                !double.IsFinite(loss) || loss < 0 || loss > 50)
                throw new ArgumentException("弱网采样仅支持回环开发包，并需要单程延迟及丢包百分比。");

            WeakSample = true;
            ShotTimingProbe = Array.IndexOf(args, "-fishTraceShotTiming") >= 0;
            if (Array.IndexOf(args, "-fishFixedBufferTrial") >= 0)
                Buffer = BufferMode.Fixed;
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            weakSocketSimulation = Array.IndexOf(args, "-fishSocketSimulation") >= 0;
            bool trialTiming = Array.IndexOf(args, "-fishTimingTrial") >= 0;
            if (trialTiming)
            {
                var mode = typeof(TimeManager).GetField("_timingType", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("当前 FishNet 版本缺少收发时序字段。");
                bool fixedTiming = Array.IndexOf(args, "-fishTrialFixedTiming") >= 0;
                mode.SetValue(network.TimeManager, Enum.Parse(mode.FieldType, fixedTiming ? "Tick" : "Variable"));
                Debug.Log($"[CA Timing] transport={(fixedTiming ? "Tick" : "Variable")}");
            }
            if (weakSocketSimulation)
            {
                weakSocketDelay = delay;
                weakSocketLoss = (int)Math.Round(loss);
            }
            else
            {
                var simulator = network.TransportManager.LatencySimulator;
                simulator.SetLatency(delay);
                simulator.SetPacketLoss(loss / 100);
                simulator.SetEnabled(true);
            }
            Debug.Log($"[CA Weak] simulator oneWayMs={delay} lossPercent={loss:F2} layer={(weakSocketSimulation ? "socket" : "dispatch")}");
            if (ShotTimingProbe)
            {
                if (Application.platform != RuntimePlatform.WindowsPlayer || !QueryPerformanceFrequency(out long frequency))
                    throw new InvalidOperationException("射击分段采样需要 Windows 回环进程的共享计时器。");
                Debug.Log($"[CA Timing] clock frequency={frequency} poseDelayTicks={BloodstrikePlayer.RenderDelayTicks:F2} mode={ActiveBuffer}");
            }
        }

        private int LatencySpread => Demo && preset == 3 ? 35 : 0;

        private void StartWeakSocketSimulation()
        {
            if (!weakSocketSimulation) return;
            var tugboat = (Tugboat)network.TransportManager.Transport;
            CommonSocket socket = server ? tugboat.ServerSocket : tugboat.ClientSocket;
            var field = typeof(CommonSocket).GetField("NetManager", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field?.GetValue(socket) is not NetManager manager ||
                typeof(NetManager).GetMethod("DebugMessageReceived", BindingFlags.Instance | BindingFlags.NonPublic) == null)
            {
                Fail("无法启用 LiteNetLib 调试版的接收层模拟。");
                return;
            }
            // Apply delay on LiteNetLib's receive thread so game tick dispatch cannot quantize the injection itself.
            int spread = LatencySpread;
            manager.SimulationMinLatency = weakSocketDelay - spread;
            manager.SimulationMaxLatency = weakSocketDelay + spread + 1;
            manager.SimulationPacketLossChance = weakSocketLoss;
            manager.SimulateLatency = weakSocketDelay > 0;
            manager.SimulatePacketLoss = weakSocketLoss > 0;
            Debug.Log($"[CA Weak] socket simulation active oneWayMs={weakSocketDelay} lossPercent={weakSocketLoss}");
        }

        internal void CompleteWeakObservation(string evidence)
        {
            weakObserverEvidence = evidence;
            // Let the moving client finish its sample and the injected correction before the observer leaves.
            Invoke(nameof(FinishWeakObservation), 5f);
        }

        private void FinishWeakObservation() => Pass(weakObserverEvidence);
    }
}
