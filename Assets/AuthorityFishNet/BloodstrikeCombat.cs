using System;
using AuthorityPilot;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikePlayer
    {
        internal enum ShotResult : byte { None, Miss, Wall, Hit, Protected }
        private const int RifleSlot = ItemRules.Primary, PistolSlot = ItemRules.Secondary;

        public struct CombatFrame
        {
            public int Generation, Team, Slot, Clip, Reserve, Hp, Team0, Team1, Seconds;
            public uint Revision, ShotSerial, WeaponSelection, ResolvedRequest, LastAccepted;
            public byte Decision;
            public byte LastShot;
            public bool Reloading;
            public BloodstrikeRoundPhase Phase;
            public int Winner;
        }

        private readonly SyncVar<CombatFrame> combat = new(new SyncTypeSettings(0f));
        private BattleLoadout equipment;
        private int team, hp, generation;
        private uint respawnAt, protectedUntil, lastAccepted;
        private uint localShotGate, requestedShot, requestedWeaponSelection, requestedReload;
        private int localPreviewSlot;
        private float localDrawUntil;
        private readonly PendingActions reservations = new();
        private MoveCommand waitingAction;
        private Vector3 waitingOrigin;
        private (uint Tick, double ReceivedAt) waitingAdmission;
        private MoveCommand pendingShot;
        private struct ShotArrival
        {
            internal int Generation;
            internal uint Sequence, Tick;
            internal double ReceivedAt;
            internal BloodstrikeShotView View;
        }
        private readonly ShotArrival[] shotArrivals = new ShotArrival[16];
        private ShotResult lastShot;
        private Vector3 spawn;
        private float spawnYaw;

        internal int Team { get => team; set => team = value; }
        private CombatFrame clientState;
        internal CombatFrame Combat => IsServerInitialized ? combat.Value : clientState;
        internal bool IsCombatAlive => Combat.Generation == 0 || Combat.Hp > 0;
        private bool MayMove => IsCombatAlive && Combat.Phase != BloodstrikeRoundPhase.Finished;
        internal Vector3 CombatEye => Motor.Position + Vector3.up *
            Mathf.Lerp(1f, 1.5236f, Mathf.InverseLerp(PilotAvatar.CrouchHeight, PilotAvatar.StandHeight, Motor.BodyHeight));

        private uint Delay(float seconds) => (uint)Mathf.CeilToInt(seconds * TimeManager.TickRate);

        partial void TraceRule(string op, int life = 0, uint revision = 0, uint request = 0, int value = 0,
            ActionDecision outcome = ActionDecision.None);

        private void StartServerCombat()
        {
            equipment = new BattleLoadout(TimeManager.TickRate);
            spawn = Motor.Position;
            spawnYaw = facing;
            ResetCombat();
        }

        private void ResetCombat()
        {
            generation++;
            hp = 100;
            equipment.Spawn(generation, TimeManager.LocalTick);
            TraceRule("spawn", generation);
            respawnAt = lastAccepted = 0;
            waitingAction = default;
            lastShot = ShotResult.None;
            protectedUntil = generation > 1 ? TimeManager.LocalTick + Delay(BloodstrikeSession.Instance.SpawnProtection) : 0;
            PublishCombat();
        }

        internal void PlaceServerPlayer(Vector3 position, float yaw)
        {
            Motor.Restore(position, 0f, 1, PilotAvatar.StandHeight);
            facing = yaw;
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            AdvancePoseEpoch();
            if (Regions != null) UpdateRegions();
        }

        private void PublishCombat()
        {
            var room = BloodstrikeSession.Instance;
            var prior = combat.Value;
            var snapshot = new CombatFrame
            {
                Revision = Sequence.Next(prior.Revision),
                Generation = generation, Team = team, Slot = equipment.Slot, Clip = equipment.Clip, Reserve = equipment.Reserve,
                Hp = hp, Team0 = room.Score(0), Team1 = room.Score(1), Seconds = room.RemainingSeconds,
                ShotSerial = equipment.ShotCount, WeaponSelection = equipment.Revision, LastShot = (byte)lastShot,
                Reloading = equipment.Reloading, ResolvedRequest = equipment.Resolved, LastAccepted = lastAccepted,
                Decision = (byte)equipment.LastDecision,
                Phase = room.Phase, Winner = room.Winner
            };
            // The reliable SyncVar is the source of truth, including initial state for a new observer.
            // Only latency-sensitive changes get a second, self-contained, unordered notification.
            combat.Value = snapshot;
            if (prior.Generation == snapshot.Generation && prior.Phase == BloodstrikeRoundPhase.Playing &&
                snapshot.Phase == BloodstrikeRoundPhase.Playing &&
                (prior.ResolvedRequest != snapshot.ResolvedRequest || prior.Hp != snapshot.Hp ||
                 prior.WeaponSelection != snapshot.WeaponSelection || prior.Reloading != snapshot.Reloading))
                PushCombat(snapshot, Channel.Unreliable);
        }

        private void TickServerCombat()
        {
            uint now = TimeManager.LocalTick;
            var room = BloodstrikeSession.Instance;
            if (room.Playing && respawnAt != 0 && now >= respawnAt)
            {
                PlaceServerPlayer(spawn, spawnYaw);
                ResetCombat();
                room.MoveRoundProbeAfterRespawn(this, now, protectedUntil);
                return;
            }
            var state = Combat;
            bool publish = room.Score(0) != state.Team0 || room.Score(1) != state.Team1 ||
                room.RemainingSeconds != state.Seconds || room.Phase != state.Phase;
            if (!room.Playing && room.Phase == BloodstrikeRoundPhase.Finished && equipment.Phase != EquipmentPhase.Inactive)
            {
                equipment.Deactivate();
                TraceRule("stop");
            }
            if (room.Playing && hp > 0)
            {
                var oldPhase = equipment.Phase;
                publish |= equipment.Advance(now);
                if (oldPhase != equipment.Phase) TraceRule("advance");
                if (equipment.Pending != 0)
                {
                    bool accepted = equipment.CommitBuffered(now);
                    if (equipment.Pending == 0)
                        TraceRule("commit", outcome: accepted ? ActionDecision.Accepted : ActionDecision.Busy);
                    if (accepted)
                    {
                        CommitFire(waitingAction, waitingOrigin, waitingAdmission);
                        waitingAction = default;
                        return;
                    }
                    publish |= equipment.Pending == 0;
                }
            }
            if (publish)
                PublishCombat();
        }

        private void TickClientCombat()
        {
            var room = BloodstrikeSession.Instance;
            if (room.TickVisualProbe(this) || room.TickRoundProbe(this) || room.TickRewindProbe(this) || room.TickCombatProbe(this) ||
                room.ImmediateWeaponFeedback)
                return;
            QueueInputShot(room);
        }

        internal void ReadWindowsFire() => QueueInputShot(BloodstrikeSession.Instance);

        private void QueueInputShot(BloodstrikeSession room)
        {
            var state = Combat;
            bool immediate = room.ImmediateWeaponFeedback;
            if (state.Hp <= 0 || state.Phase != BloodstrikeRoundPhase.Playing || pendingShot.Shot != 0 ||
                !Sequence.Reached(TimeManager.LocalTick, localShotGate) ||
                immediate && (localPreviewSlot != 0 || Time.unscaledTime < localDrawUntil))
                return;
            if (!room.ReadFire(out float yaw, out float pitch)) return;
            if (state.Reloading || state.Clip <= 0) return;
            if (immediate && !reservations.Reserve(state.Generation, state.WeaponSelection, state.Clip,
                    Sequence.Next(requestedShot), Time.unscaledTimeAsDouble)) return;
            localShotGate = TimeManager.LocalTick + Delay(ItemRules.At(state.Slot).Interval);
            var target = room.ClientOpponent(this);
            if (room.ShotTimingProbe && target != null)
            {
                var stamp = target.PresentedView;
                Debug.Log($"[CA Timing] view target={target.ObjectId} earlier={stamp.Earlier} later={stamp.Later} blend={stamp.Blend} clock={target.ProbePresentedAt} mode={room.ActiveBuffer} delay={target.Playback.DelayTicks:F2} jitter={target.Playback.JitterMs:F1} rtt={TimeManager.RoundTripTime}");
            }
            FireAt(yaw, pitch, target != null ? target.PresentedView : default);
            if (immediate) room.PresentLocalFire();
        }

        internal void SelectGun(int weaponSlot)
        {
            var state = Combat;
            int shownSlot = localPreviewSlot != 0 ? localPreviewSlot : state.Slot;
            if (state.Hp <= 0 || state.Phase != BloodstrikeRoundPhase.Playing || weaponSlot == shownSlot ||
                (weaponSlot != RifleSlot && weaponSlot != PistolSlot))
                return;
            var room = BloodstrikeSession.Instance;
            uint request = requestedWeaponSelection = Sequence.Next(requestedWeaponSelection);
            if (room.ImmediateWeaponFeedback)
            {
                localPreviewSlot = weaponSlot;
                localDrawUntil = Time.unscaledTime + ItemRules.At(weaponSlot).Draw;
                room.PreviewLocalWeapon(weaponSlot);
            }
            SelectGunForLife(weaponSlot, state.Generation, request);
        }

        [ServerRpc]
        private void SelectGunForLife(int weaponSlot, int life, uint request)
        {
            if (!BloodstrikeSession.Instance.Playing || hp <= 0) return;
            var result = equipment.Select(life, request, weaponSlot, TimeManager.LocalTick);
            TraceRule("select", life, 0, request, weaponSlot, result);
            if (result == ActionDecision.Accepted) PublishCombat();
        }

        internal void Reload()
        {
            var state = Combat;
            if (!IsOwner || state.Hp <= 0 || state.Phase != BloodstrikeRoundPhase.Playing || state.Reloading) return;
            requestedReload = Sequence.Next(requestedReload);
            ReloadForLife(state.Generation, requestedWeaponSelection, requestedReload);
        }

        [ServerRpc]
        private void ReloadForLife(int life, uint revision, uint request)
        {
            if (!BloodstrikeSession.Instance.Playing || hp <= 0) return;
            var result = equipment.BeginReload(life, revision, request, TimeManager.LocalTick);
            TraceRule("reload", life, revision, request, 0, result);
            if (result == ActionDecision.Accepted) PublishCombat();
        }

        internal void Fire(float yaw, float pitch) => FireAt(yaw, pitch, default);

        internal void FireAt(float yaw, float pitch, BloodstrikeShotView view)
        {
            if (!IsOwner) return;
            requestedShot = Sequence.Next(requestedShot);
            // Stamp the rendered reference on the input frame. It has no gameplay effect by itself.
            // Execution still needs the matching command through prediction, including its selection.
            if (view.Earlier != 0)
            {
                MarkShotArrival(Combat.Generation, requestedShot, view, Channel.Unreliable);
                if (BloodstrikeSession.Instance.ShotTimingProbe)
                    Debug.Log($"[CA Timing] preview shot={requestedShot} clock={BloodstrikeSession.ShotTimingClock()}");
            }
            BloodstrikeSession.Instance.CaptureEcho(this, requestedShot);
            pendingShot = new MoveCommand
            {
                DemoLiveOnly = !BloodstrikeSession.Instance.AllowRewind,
                Shot = requestedShot, ShotWeaponSelection = Combat.WeaponSelection,
                ShotYaw = yaw, ShotPitch = pitch, ShotView = view
            };
        }

        [ServerRpc]
        private void MarkShotArrival(int life, uint sequence, BloodstrikeShotView view, Channel channel = Channel.Unreliable)
        {
            if (life != generation || !Sequence.Newer(sequence, equipment.Resolved) || view.Earlier == 0) return;
            ref var arrival = ref shotArrivals[sequence % (uint)shotArrivals.Length];
            if (arrival.Generation == life && arrival.Sequence == sequence) return;
            arrival = new ShotArrival
            {
                Generation = life, Sequence = sequence, Tick = TimeManager.LocalTick,
                ReceivedAt = Time.realtimeSinceStartupAsDouble, View = view
            };
            if (BloodstrikeSession.Instance.ShotTimingProbe)
                Debug.Log($"[CA Timing] marker shot={sequence} tick={arrival.Tick} clock={BloodstrikeSession.ShotTimingClock()}");
            if (BloodstrikeSession.Instance.RewindProbeServer)
                Debug.Log($"[CA Rewind] received shot marker sequence={sequence} tick={arrival.Tick} view={view.Tick:F2}");
        }

        private (uint Tick, double ReceivedAt) ShotAdmission(MoveCommand command, uint now, double executedAt)
        {
            var arrival = shotArrivals[command.Shot % (uint)shotArrivals.Length];
            if (arrival.Generation != command.Generation || arrival.Sequence != command.Shot ||
                !SnapshotWindow.MatchesArrival(arrival.Tick, now, arrival.ReceivedAt, executedAt))
                return (now, executedAt);
            var view = command.ShotView;
            return view.TargetId == arrival.View.TargetId && view.Earlier == arrival.View.Earlier &&
                view.Later == arrival.View.Later && view.Blend == arrival.View.Blend
                ? (arrival.Tick, arrival.ReceivedAt) : (now, executedAt);
        }

        private void ResolveFire(MoveCommand command, Vector3 origin)
        {
            uint now = TimeManager.LocalTick;
            var room = BloodstrikeSession.Instance;
            if (!room.Playing || hp <= 0 || room.RemainingSeconds == 0) return;
            var admission = ShotAdmission(command, now, Time.realtimeSinceStartupAsDouble);
            bool validAim = float.IsFinite(command.ShotYaw) && float.IsFinite(command.ShotPitch);
            var verdict = equipment.Offer(command.Generation, command.ShotWeaponSelection, command.Shot, now, validAim);
            TraceRule("offer", command.Generation, command.ShotWeaponSelection, command.Shot, validAim ? 1 : 0, verdict);
            if (verdict == ActionDecision.Accepted)
            {
                CommitFire(command, origin, admission);
                return;
            }
            if (verdict == ActionDecision.Deferred)
            {
                waitingAction = command;
                waitingOrigin = origin;
                waitingAdmission = admission;
            }
            else if (combat.Value.ResolvedRequest != equipment.Resolved) PublishCombat();
            if (Debug.isDebugBuild && room.WeakSample)
                Debug.Log($"[CA Action] request={command.Shot} tick={now} status={verdict} ready={equipment.ReadyAt}");
        }

        private void CommitFire(MoveCommand command, Vector3 origin, (uint Tick, double ReceivedAt) admission)
        {
            uint now = TimeManager.LocalTick;
            var room = BloodstrikeSession.Instance;
            float yaw = command.ShotYaw, pitch = command.ShotPitch;
            var view = command.ShotView;
            if (room.ShotTimingProbe)
                Debug.Log($"[CA Timing] execute shot={command.Shot} admitTick={admission.Tick} tick={now} clock={BloodstrikeSession.ShotTimingClock()}");
            var gun = ItemRules.At(equipment.Slot);
            var direction = Quaternion.Euler(-Mathf.Clamp(pitch, -89f, 89f), yaw % 360f, 0f) * Vector3.forward;
            var ray = new Ray(origin, direction);
            var physics = gameObject.scene.GetPhysicsScene();
            bool wall = physics.Raycast(ray.origin, ray.direction, out var obstruction, gun.Range,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float maxDistance = wall ? obstruction.distance : gun.Range;
            lastShot = wall ? ShotResult.Wall : ShotResult.Miss;
            var target = room.OtherPlayer(this);
            var historicalPose = default(BloodstrikePose);
            double viewAgeSeconds = double.NaN;
            var history = target != null && target.hp > 0 && target.team != team
                ? target.Rewind(view, admission.Tick, admission.ReceivedAt, out historicalPose, out viewAgeSeconds)
                : HistoryDecision.TargetChanged;
            if (Debug.isDebugBuild && room.WeakSample)
                Debug.Log(FormattableString.Invariant($"[CA History] request={command.Shot} decision={history} ageMs={viewAgeSeconds * 1000:F1} queueTicks={now - admission.Tick} tick={now}"));
            bool historyValid = history == HistoryDecision.Valid;
            bool liveOnly = room.Demo && command.DemoLiveOnly;
            bool rewound = historyValid && !liveOnly;
            var contact = target != null && target.hp > 0 && target.team != team
                ? target.Regions.Trace(ray,maxDistance,rewound ? view : default) : default;
            bool hit = contact.Hit;
            if (hit && target.protectedUntil <= now)
            {
                int damage = contact.Damage(gun.Damage);
                target.TakeDamage(damage);
                lastShot = ShotResult.Hit;
                if (Debug.isDebugBuild) Debug.Log($"[CA Regions] part={contact.Part} base={gun.Damage} multiplier={contact.Multiplier:F2} damage={damage} hp={target.hp} rewind={rewound}");
            }
            else if (hit) lastShot = ShotResult.Protected;
            lastAccepted = command.Shot;
            PublishCombat();
            room.RecordRewindShot(this, target, lastShot, rewound, historicalPose, admission.Tick, now, viewAgeSeconds, view, ray,
                maxDistance, command.GetTick(), historyValid, liveOnly, command.Shot,contact.Part);
            room.RecordCombatShot(this, lastShot, target?.hp ?? -1, ray, maxDistance);
            if (hit) room.RecordFullRoundHit(this, target, now, target.protectedUntil);
        }

        private void TakeDamage(int amount)
        {
            hp = Math.Max(0, hp - amount);
            if (hp == 0)
            {
                equipment.Deactivate();
                TraceRule("stop");
                respawnAt = TimeManager.LocalTick + Delay(BloodstrikeSession.Instance.RespawnDelay);
                BloodstrikeSession.Instance.AwardPoint(1 - team);
            }
            PublishCombat();
        }

        partial void FilterDelivery(CombatFrame frame, bool expedited, ref bool consumed);
        partial void ObserveDelivery(CombatFrame frame, bool expedited, bool accepted);
        partial void AfterDelivery(CombatFrame frame);

        [ObserversRpc]
        private void PushCombat(CombatFrame frame, Channel channel = Channel.Unreliable)
        {
            if (IsClientInitialized && !IsServerInitialized)
                ReceiveCombat(frame, channel == Channel.Unreliable);
        }

        private void OnCombatChanged(CombatFrame previous, CombatFrame current, bool asServer)
        {
            if (!asServer) ReceiveCombat(current, false);
        }

        private void ReceiveCombat(CombatFrame current, bool expedited)
        {
            bool consumed = false;
            FilterDelivery(current, expedited, ref consumed);
            if (!consumed) ApplyCombat(current, expedited);
        }

        private bool ApplyCombat(CombatFrame current, bool expedited)
        {
            CombatFrame previous = clientState;
            bool accepted = Sequence.Newer(current.Revision, previous.Revision);
            ObserveDelivery(current, expedited, accepted);
            if (!accepted) return false;
            clientState = current;
            if (IsOwner)
            {
                bool newLife = previous.Generation != current.Generation;
                bool inactive = current.Hp <= 0 || current.Phase != BloodstrikeRoundPhase.Playing;
                if (newLife || inactive)
                {
                    localPreviewSlot = 0;
                    localDrawUntil = 0f;
                    pendingShot = default;
                    localShotGate = TimeManager.LocalTick;
                }
                if (newLife)
                {
                    requestedShot = current.ResolvedRequest;
                    requestedReload = 0;
                    requestedWeaponSelection = current.WeaponSelection;
                }
                if (current.WeaponSelection == requestedWeaponSelection) localPreviewSlot = 0;
                if (newLife || inactive || current.WeaponSelection != previous.WeaponSelection || current.Reloading)
                    reservations.Reset(current.Generation, current.WeaponSelection);
                else
                    reservations.Synchronize(current.Generation, current.WeaponSelection, current.ResolvedRequest,
                        Time.unscaledTimeAsDouble);
                BloodstrikeSession.Instance.PresentCombat(previous, current, localPreviewSlot);
            }
            else if (!Application.isBatchMode && (previous.Team != current.Team || previous.Slot != current.Slot ||
                     (previous.Hp > 0) != (current.Hp > 0)))
                ApplyRemoteAppearance(current);
            AfterDelivery(current);
            return true;
        }

        [TargetRpc]
        internal void SendProbeAim(NetworkConnection connection, float yaw, float pitch)
        {
            BloodstrikeSession.Instance.StartProbeShots(this, yaw, pitch);
        }

        [TargetRpc]
        internal void SendProbeMotion(NetworkConnection connection, float yaw)
        {
            BloodstrikeSession.Instance.PrimeRewindMotion(yaw);
        }

        [TargetRpc]
        internal void SendWeakRewindSampleResult(NetworkConnection connection, int expectedHp) =>
            BloodstrikeSession.Instance.FinishWeakRewindSample(expectedHp);

        [TargetRpc]
        internal void SendVisualMotion(NetworkConnection connection, float yaw)
        {
            BloodstrikeSession.Instance.PrimeVisualMotion(yaw);
        }
    }
}
