#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using AuthorityPilot;
using FishNet.Serializing;
using FishNet.Transporting;
using FishNet.Transporting.Tugboat;
using UnityEngine;
using Unity.Profiling;
using Debug = UnityEngine.Debug;

namespace AuthorityPilot
{
    public sealed partial class PilotGame
    {
        // The timed block ends before QA reads object IDs or allocates its own reports.
        internal (EntityId Instance, EntityId Mesh, long Elapsed) MeasurePresentation(int slot)
        {
            long start = Stopwatch.GetTimestamp();
            PreviewDirectWeapon(slot);
            long elapsed = Stopwatch.GetTimestamp() - start;
            if (originalWeapon == null || originalArms == null || renderedArms == null ||
                !originalWeapon.activeSelf || !weaponAnimation.IsPlaying("TakeIn") ||
                viewItem != spawnedLoadout.ItemAt(slot) || renderedArms.vertexCount == 0)
                throw new InvalidOperationException("Invalid first-person view after switch.");
            return (originalWeapon.GetEntityId(), renderedArms.GetEntityId(), elapsed);
        }
    }
}

namespace AuthorityFishNet
{
    // Local development build only. Uses the same presentation, prediction and transport as a normal room.
    public sealed partial class BloodstrikeSession
    {
        private RoundOutageLayer benchmarkLayer;
        private int motionSample;
        private const int MotionTicks = 180;

        partial void ConfigureBenchmark(string[] args, Transport transport)
        {
            if (Array.IndexOf(args, "-fishBenchmark") < 0) return;
            if (server || Application.isBatchMode || serverAddress != Loopback || bindAddress != Loopback ||
                Demo || WeakSample || Probe != null || transport is not Tugboat tugboat)
                throw new ArgumentException("Benchmark requires an isolated graphical loopback client.");
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            benchmarkLayer = new RoundOutageLayer();
            tugboat.SetPacketLayer(benchmarkLayer);
        }

        partial void StartBenchmark(BloodstrikePlayer player)
        {
            if (benchmarkLayer != null) StartCoroutine(RunBenchmark(player));
        }

        partial void BenchmarkInput(ref MoveInput input)
        {
            if (motionSample <= 0 || motionSample > MotionTicks) return;
            var axis = (motionSample - 1) / 30 % 2 == 0 ? Vector2.up : Vector2.down;
            input = new MoveInput(0, axis, 270, 4);
            motionSample++;
        }

        private int MeasureCommand(BloodstrikePlayer.MoveCommand cmd)
        {
            var writer = WriterPool.Retrieve(network);
            try
            {
                writer.Write(cmd);
                var reader = ReaderPool.Retrieve(writer.GetArraySegment(), network);
                try
                {
                    var copy = reader.Read<BloodstrikePlayer.MoveCommand>();
                    if (reader.Remaining != 0 || !cmd.Equals(copy))
                        throw new InvalidOperationException("MoveCommand round-trip mismatch.");
                    return writer.Length;
                }
                finally { ReaderPool.Store(reader); }
            }
            finally { WriterPool.Store(writer); }
        }

        private void VerifyCodecs()
        {
            // Run through FishNet's registered readers and writers (including IL post-processing).
            // One command with no input, 72 keyboard states, then a deterministic mixed stream.
            MeasureCommand(default);
            for (int i = 0; i < 72; i++)
            {
                var command = new BloodstrikePlayer.MoveCommand
                {
                    HasInput = true, Generation = 1, Buttons = (byte)(i & 7),
                    Axis = new Vector2(i/8%3 - 1, i/24 - 1), Yaw = 10 * i
                };
                MeasureCommand(command);
            }
            for (int i = 0; i < 32; i++)
            {
                var diagonal = new Vector2((i & 8) == 0 ? -1 : 1, (i & 16) == 0 ? -1 : 1).normalized;
                MeasureCommand(new BloodstrikePlayer.MoveCommand
                {
                    HasInput = true, Generation = 1, Axis = diagonal, Buttons = (byte)(i & 7), Yaw = 180
                });
            }
            var random = new System.Random(7347);
            for (int i = 0; i < 2048; i++)
            {
                bool shoot = (i & 1) == 1;
                var command = new BloodstrikePlayer.MoveCommand
                {
                    HasInput = true, Buttons = (byte)(i & 7), Generation = i % 320 + 1,
                    Axis = new Vector2((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1),
                    Yaw = (float)random.NextDouble() * 720f - 360f
                };
                if (shoot)
                {
                    command.Shot = i == 1 ? uint.MaxValue : (uint)i;
                    command.ShotWeaponSelection = (uint)random.Next();
                    command.ShotYaw = command.Yaw;
                    command.ShotPitch = -60f + 120f * (float)random.NextDouble();
                    command.DemoLiveOnly = i % 3 == 0;
                    command.ShotView = new BloodstrikeShotView
                    {
                        TargetId = i, Earlier = (uint)i * 700, Later = (uint)i * 700 + 2,
                        Blend = i == 1 ? ushort.MaxValue : (ushort)random.Next(65536)
                    };
                }
                MeasureCommand(command);
            }
            Debug.Log("[CA Bench] roundtrip PASS records=2153");
        }

        private IEnumerator RunBenchmark(BloodstrikePlayer player)
        {
            while (player.Combat.Phase != BloodstrikeRoundPhase.Playing || ClientOpponent(player) == null)
                yield return null;
            yield return new WaitForSecondsRealtime(.8f);
            VerifyCodecs();
            var cmd = new BloodstrikePlayer.MoveCommand { HasInput = true, Generation = 1, Yaw = 270 };
            int idle = MeasureCommand(cmd);
            cmd.Axis = Vector2.up;
            cmd.Buttons = 4;
            int moving = MeasureCommand(cmd);
            cmd.Axis = new Vector2(.24f, -.617f);
            int analog = MeasureCommand(cmd);
            cmd.Shot = 2;
            cmd.ShotYaw = 265.25f;
            cmd.ShotPitch = -7.5f;
            cmd.ShotWeaponSelection = 1;
            cmd.ShotView = new BloodstrikeShotView { TargetId = 1, Earlier = 214, Later = 216, Blend = 25791 };
            int action = MeasureCommand(cmd);
            Debug.Log($"[CA Bench] codec idle={idle} move={moving} analog={analog} action={action}");
            const int swaps = 120;
            var times = new long[swaps];
            var events = new long[swaps];
            var instances = new HashSet<EntityId>();
            var meshes = new HashSet<EntityId>();
            long allocated = 0;
            var recorder = new ProfilerRecorder(ProfilerCategory.Memory, "GC.Alloc", 2048,
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            if (recorder.Valid) recorder.Start();
            var calibration = new byte[1024];
            if (recorder.Valid) recorder.Stop();
            GC.KeepAlive(calibration);
            bool trackAlloc = recorder.Valid && recorder.Count > 0;
            Debug.Log($"[CA Bench] GC.Alloc valid={recorder.Valid} unit={recorder.UnitType} sampleCount={recorder.Count} value={(trackAlloc ? recorder.GetSample(0).Value : -1)}");
            for (int i = -8; i < swaps; i += 2)
            {
                // Always return to the authoritative slot within the same frame.
                for (int j = 0; j < 2; j++)
                {
                    if (trackAlloc) { recorder.Reset(); recorder.Start(); }
                    var sample = view.MeasurePresentation(j == 0 ? PilotSession.Secondary : PilotSession.Primary);
                    if (trackAlloc) recorder.Stop();
                    if (i < 0) continue;
                    times[i+j] = sample.Elapsed;
                    if (trackAlloc)
                    {
                        if (recorder.Count == recorder.Capacity) throw new InvalidOperationException("GC recorder overflow");
                        events[i+j] = recorder.Count;
                    }
                    allocated += events[i+j];
                    instances.Add(sample.Instance);
                    meshes.Add(sample.Mesh);
                }
                yield return null;
            }
            recorder.Dispose();
            Array.Sort(times);
            Array.Sort(events);
            double us = 1000000.0 / Stopwatch.Frequency;
            Debug.Log(FormattableString.Invariant($"[CA Bench] view n={swaps} instances={instances.Count} meshes={meshes.Count} allocValid={(trackAlloc ? 1 : 0)} allocEvents={allocated} eventsP50={events[59]} usP50={times[59]*us:F2} usP95={times[113]*us:F2}"));
            yield return new WaitForSecondsRealtime(.5f);
            long tx = benchmarkLayer.Sent, rx = benchmarkLayer.Received;
            double time = Time.realtimeSinceStartupAsDouble;
            Vector3 origin = player.Motor.Position;
            float travel = 0;
            motionSample = 1;
            while (motionSample <= MotionTicks)
            {
                travel = Mathf.Max(travel, Vector3.Distance(player.Motor.Position, origin));
                yield return null;
            }
            motionSample = 0;
            double duration = Time.realtimeSinceStartupAsDouble - time;
            long outbound = benchmarkLayer.Sent - tx, inbound = benchmarkLayer.Received - rx;
            if (outbound <= 0 || inbound <= 0 || travel < 1f || duration < 5 || duration > 7)
                throw new InvalidOperationException("Not enough movement or network samples.");
            Debug.Log(FormattableString.Invariant($"[CA Bench] wire ticks={MotionTicks} seconds={duration:F3} travel={travel:F3} txBytes={outbound} rxBytes={inbound}"));
            Pass("benchmark PASS");
        }
    }
}
#endif
