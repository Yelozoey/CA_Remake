using System;
using AuthorityPilot;
using FishNet.Managing.Predicting;
using FishNet.Object;
using FishNet.Object.Prediction;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer : NetworkBehaviour
    {
        public struct MoveCommand : IReplicateData
        {
            public Vector2 Axis;
            public float Yaw;
            public byte Buttons;
            public bool HasInput, DemoLiveOnly;
            public int Generation;
            public uint Shot, ShotWeaponSelection;
            public float ShotYaw, ShotPitch;
            public BloodstrikeShotView ShotView;
            private uint tick;
            public uint GetTick() => tick;
            public void SetTick(uint value) => tick = value;
            public void Dispose() { }
        }

        public struct MotorState : IReconcileData
        {
            public Vector3 Position;
            public float Facing, Vertical, Height;
            public byte Flags;
            public bool ServerIssued;
            private uint tick;
            public uint GetTick() => tick;
            public void SetTick(uint value) => tick = value;
            public void Dispose() { }
        }

        private float facing;
        [SerializeField] private GameObject remoteTeam0, remoteTeam1;
        private BloodstrikeRemoteVisual remoteVisual;
        private Vector3 testCorrectionOrigin, firstRemote;
        private float startedAt, probeYaw, correctedBy;
        private bool probeStarted, perturbation, corrected, remoteOriginSet;
        private uint lastInterpolatedSegment;
        private int interpolatedSegments;
        private Vector3 beforeReplay, weakRemoteOrigin, weakRemoteLast;
        private double weakRemoteStart, weakLastChange, weakLastFrame, weakLongestGap, weakLongestFrame, weakInjectedAt;
        private int weakHolds, weakFrames;
        private bool weakCorrectionSample, weakAppliedAuthority, weakObservationComplete;
        private PredictionManager weakCorrectionManager;

        internal PilotAvatar Motor { get; private set; }

        public override void OnStartNetwork() => TimeManager.OnTick += OnTick;
        public override void OnStopNetwork() => TimeManager.OnTick -= OnTick;
        public override void OnStartServer()
        {
            CreateMotor();
            StartServerCombat();
            StartRegions();
        }

        public override void OnStartClient()
        {
            if (IsOwner)
            {
                CreateMotor();
                probeYaw = BestOpenHeading();
                if (BloodstrikeSession.Instance.TrackCorrection || (BloodstrikeSession.Instance.WeakSample && BloodstrikeSession.Instance.Probe == "actor"))
                {
                    weakCorrectionManager = NetworkManager.GetComponent<PredictionManager>();
                    weakCorrectionManager.OnPreReconcile += BeginWeakCorrectionSample;
                    weakCorrectionManager.OnPostReconcile += EndWeakCorrectionSample;
                }
                BloodstrikeSession.Instance.AttachView(this);
                combat.OnChange += OnCombatChanged;
                OnCombatChanged(default, combat.Value, false);
                Debug.Log($"[CA FishNet] local ready object={ObjectId} feet={transform.position}");
                return;
            }

            combat.OnChange += OnCombatChanged;
            OnCombatChanged(default, combat.Value, false);
        }

        public override void OnStopClient()
        {
            combat.OnChange -= OnCombatChanged;
            clientState = default;
            if (weakCorrectionManager != null)
            {
                weakCorrectionManager.OnPreReconcile -= BeginWeakCorrectionSample;
                weakCorrectionManager.OnPostReconcile -= EndWeakCorrectionSample;
                weakCorrectionManager = null;
            }
        }

        private void ApplyRemoteAppearance(CombatFrame state)
        {
            if (Application.isBatchMode || state.Generation == 0) return;
            if (remoteVisual == null)
            {
                var model = state.Team == 0 ? remoteTeam0 : remoteTeam1;
                remoteVisual = Instantiate(model, transform, false).GetComponent<BloodstrikeRemoteVisual>();
                remoteVisual.UseLegacyLighting(BloodstrikeSession.Instance.LegacyProbes);
                Debug.Log($"[CA Remote] model={model.name} side={state.Team}");
            }
            remoteVisual.SelectPistol(state.Slot == PistolSlot);
            remoteVisual.gameObject.SetActive(state.Hp > 0);
        }

        private void CreateMotor()
        {
            if (Motor != null) return;
            const int playerLayer = 2;
            facing = transform.eulerAngles.y;
            gameObject.layer = playerLayer;
            Motor = new PilotAvatar(gameObject, 1 << playerLayer);
            Motor.StartMovementReview(transform.position, lowerStance: false);
        }

        partial void ObserveOutgoing(MoveCommand command);

        private void OnTick()
        {
            if (Motor == null) return;
            if (IsServerInitialized)
                TickServerCombat();
            MoveCommand command = default;
            if (IsOwner)
            {
                var session = BloodstrikeSession.Instance;
                var input = session.ReadInput(facing);
                if (session.Probe == "actor")
                {
                    if (!probeStarted && ClientManager.Objects.Spawned.Count >= 2)
                    {
                        probeStarted = true;
                        startedAt = Time.unscaledTime;
                        Debug.Log("[CA FishNet] movement probe saw both network actors");
                    }
                    float age = Time.unscaledTime - startedAt;
                    input = new MoveInput(0, probeStarted && age >= 1.5f && age < 5.5f ? Vector2.up : Vector2.zero,
                        probeYaw, 4);
                }
                TickClientCombat();
                session.ReadRoundOutageInput(ref input, facing);
                session.ReadRewindProbeInput(ref input);
                session.ReadVisualMotion(ref input);
                if (session.Demo) session.MoveDuringTour(ref input);
                command = new MoveCommand
                {
                    Axis = input.Axis, Yaw = input.Yaw, Buttons = input.Flags, HasInput = true,
                    Generation = Combat.Generation, Shot = pendingShot.Shot,
                    ShotWeaponSelection = pendingShot.ShotWeaponSelection,
                    DemoLiveOnly = pendingShot.DemoLiveOnly, ShotYaw = pendingShot.ShotYaw, ShotPitch = pendingShot.ShotPitch, ShotView = pendingShot.ShotView
                };
                ObserveOutgoing(command);
                pendingShot = default;
            }
            if (command.HasInput && command.Shot != 0 && BloodstrikeSession.Instance.ShotTimingProbe)
                Debug.Log($"[CA Timing] submit shot={command.Shot} clock={BloodstrikeSession.ShotTimingClock()}");
            Simulate(command);
            CreateReconcile();
            if (IsServerInitialized)
                PublishPose();
        }

        [Replicate]
        private void Simulate(MoveCommand command, ReplicateState state = ReplicateState.Invalid, Channel channel = Channel.Unreliable)
        {
            if (!MayMove) return;
            // Keep replicating inputs even when the demo owner waits for the server.
            if (!IsServerInitialized && IsOwner && !BloodstrikeSession.Instance.Prediction) return;
            bool accepted = command.HasInput && command.Generation == Combat.Generation;
            bool shoot = IsServerInitialized && accepted && command.Shot != 0 && Sequence.Newer(command.Shot, equipment.Resolved);
            Vector3 fireOrigin = shoot ? CombatEye : default;
            var axis = accepted && float.IsFinite(command.Axis.x) && float.IsFinite(command.Axis.y)
                ? Vector2.ClampMagnitude(new Vector2(Mathf.Clamp(command.Axis.x, -1f, 1f), Mathf.Clamp(command.Axis.y, -1f, 1f)), 1f)
                : Vector2.zero;
            if (accepted && float.IsFinite(command.Yaw)) facing = Mathf.Repeat(command.Yaw % 360f, 360f);
            byte buttons = accepted ? (byte)(command.Buttons & 7)
                : (byte)((Motor.MovementFlags & 2) | ((Motor.MovementFlags & 4) >> 2));
            Motor.StepInput(new MoveInput(0, axis, facing, buttons));
            transform.rotation = Quaternion.Euler(0f, facing, 0f);
            if (shoot) ResolveFire(command, fireOrigin);
        }

        public override void CreateReconcile()
        {
            ApplyAuthoritative(new MotorState
            {
                Position = Motor.Position, Vertical = Motor.VerticalVelocity, Height = Motor.BodyHeight,
                Flags = Motor.MovementFlags, Facing = facing, ServerIssued = IsServerInitialized
            });
        }

        [Reconcile]
        private void ApplyAuthoritative(MotorState state, Channel channel = Channel.Unreliable)
        {
            if (Motor == null || (!state.ServerIssued && IsOwner && !BloodstrikeSession.Instance.Prediction)) return;
            float displacement = Vector3.Distance(Motor.Position, state.Position);
            Motor.Restore(state.Position, state.Vertical, state.Flags, state.Height);
            facing = state.Facing;
            if (state.ServerIssued)
            {
                if (weakCorrectionSample) { weakAppliedAuthority = true; demoAuthority = state.Position; }
                BloodstrikeSession.Instance?.ObserveRoundOutageCorrection(displacement, state.Position);
            }
            if (perturbation && state.ServerIssued && displacement > 1f &&
                Vector3.Distance(state.Position, testCorrectionOrigin) < .20f)
            {
                corrected = true;
                correctedBy = displacement;
            }
        }

        private void LateUpdate()
        {
            var session = BloodstrikeSession.Instance;
            if (session == null || !IsClientInitialized) return;
            if (IsOwner && session.Probe == "actor" && probeStarted && Time.unscaledTime - startedAt >= 7f)
            {
                if (!perturbation)
                {
                    weakInjectedAt = Time.unscaledTimeAsDouble;
                    testCorrectionOrigin = Motor.Position;
                    Motor.Restore(Motor.Position + Vector3.right * 1.25f, Motor.VerticalVelocity, Motor.MovementFlags, Motor.BodyHeight);
                    perturbation = true;
                    Debug.Log("[CA FishNet] injected local prediction error metres=1.25");
                }
                else if (corrected && Vector3.Distance(Motor.Position, testCorrectionOrigin) < .20f)
                    session.Pass($"owner correction PASS applied={correctedBy:F3} residual={Vector3.Distance(Motor.Position, testCorrectionOrigin):F3} " +
                        $"recoveryMs={(Time.unscaledTimeAsDouble - weakInjectedAt) * 1000:F1} rttMs={TimeManager.RoundTripTime}");
            }
            if (IsOwner || IsServerInitialized || !PresentPose(out var earlier, out var later)) return;
            if (remoteVisual != null && remoteVisual.isActiveAndEnabled)
            {
                remoteVisual.Show(PresentedPose, earlier, later, (float)TimeManager.TickDelta);
                session.ObserveRemoteMotion(remoteVisual);
            }
            if (session.Probe != "observer") return;
            if (session.WeakSample) SampleWeakRemoteMotion(session);
            else VerifyInterpolation(session, earlier, later);
        }

        private void BeginWeakCorrectionSample(uint clientTick, uint serverTick)
        {
            float age = Time.unscaledTime - startedAt;
            weakCorrectionSample = BloodstrikeSession.Instance.TrackCorrection || (probeStarted && age >= 1.5f && age < 4f);
            weakAppliedAuthority = false;
            if (weakCorrectionSample) beforeReplay = Motor.Position;
        }

        private void EndWeakCorrectionSample(uint clientTick, uint serverTick)
        {
            if (weakCorrectionSample && weakAppliedAuthority && BloodstrikeSession.Instance.TrackCorrection)
                BloodstrikeSession.Instance.InspectReplay(beforeReplay, Motor.Position, demoAuthority, serverTick);
            else if (weakCorrectionSample && weakAppliedAuthority)
                Debug.Log($"[CA Weak] reconcile delta={Vector3.Distance(beforeReplay, Motor.Position):F4} serverTick={serverTick}");
            weakCorrectionSample = false;
        }

        private void SampleWeakRemoteMotion(BloodstrikeSession session)
        {
            if (weakObservationComplete) return;
            var feet = Horizontal(PresentedPose.Feet);
            double now = Time.unscaledTimeAsDouble;
            if (!remoteOriginSet)
            {
                remoteOriginSet = true;
                weakRemoteOrigin = weakRemoteLast = feet;
            }
            if (weakRemoteStart == 0)
            {
                if ((feet - weakRemoteOrigin).sqrMagnitude < .04f * .04f) return;
                weakRemoteStart = weakLastChange = weakLastFrame = now;
                weakRemoteOrigin = weakRemoteLast = feet;
                return;
            }

            weakFrames++;
            weakLongestFrame = Math.Max(weakLongestFrame, now - weakLastFrame);
            weakLastFrame = now;
            double gap = now - weakLastChange;
            bool moved = (feet - weakRemoteLast).sqrMagnitude >= .001f * .001f;
            bool done = now - weakRemoteStart >= 2.0;
            if (moved || done)
            {
                weakLongestGap = Math.Max(weakLongestGap, gap);
                if (gap >= 2.0 / 30.0) weakHolds++;
                weakRemoteLast = feet;
                weakLastChange = now;
            }
            if (!done) return;
            float distance = Vector3.Distance(weakRemoteOrigin, feet);
            if (distance < 3f || weakFrames < 10)
            {
                session.Fail($"远端移动采样不足。distance={distance:F2} frames={weakFrames}");
                return;
            }
            weakObservationComplete = true;
            session.CompleteWeakObservation($"remote interpolation PASS travel={distance:F3} frames={weakFrames} " +
                $"holdCount={weakHolds} longestGapMs={weakLongestGap * 1000:F1} longestFrameMs={weakLongestFrame * 1000:F1}");
        }

        private void VerifyInterpolation(BloodstrikeSession session, BloodstrikePose earlier, BloodstrikePose later)
        {
            if (!remoteOriginSet)
            {
                firstRemote = Horizontal(PresentedPose.Feet);
                remoteOriginSet = true;
            }
            float fraction = PresentedView.Blend / (float)ushort.MaxValue;
            if (earlier.Tick == lastInterpolatedSegment || earlier.Tick == later.Tick ||
                fraction < .12f || fraction > .88f || (Horizontal(later.Feet - earlier.Feet)).sqrMagnitude < .0121f)
                return;
            lastInterpolatedSegment = earlier.Tick;
            interpolatedSegments++;
            float distance = Vector3.Distance(firstRemote, Horizontal(PresentedPose.Feet));
            if (interpolatedSegments >= 4 && distance >= 1f)
                session.Pass($"remote interpolation PASS intermediateSegments={interpolatedSegments} horizontalMetres={distance:F3}");
        }

        private float BestOpenHeading()
        {
            if (BloodstrikeSession.Instance.Probe != "actor") return facing;
            float open = -1, yaw = facing;
            var physics = gameObject.scene.GetPhysicsScene();
            for (int angle = 0; angle < 360; angle += 15)
            {
                var direction = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;
                float clearance = physics.Raycast(transform.position + Vector3.up * .75f, direction,
                    out var hit, 9f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? hit.distance : 9f;
                if (clearance <= open) continue;
                open = clearance;
                yaw = angle;
            }
            return yaw;
        }

        private static Vector3 Horizontal(Vector3 position) => new(position.x, 0f, position.z);
    }
}

