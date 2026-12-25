using System;

namespace AuthorityFishNet
{
    // Simulation-only. No Unity objects, framework clock, input polling or presentation callbacks.
    internal enum EquipmentPhase : byte { Inactive, Drawing, Ready, Cycling, Reloading }
    internal enum ActionDecision : byte
    {
        None, Accepted, Deferred, Duplicate, PreviousLife, Inactive, ChangedSlot, Invalid, Busy, Empty, Full, NoReserve
    }

    internal readonly struct ItemRules
    {
        internal readonly int Capacity, Reserve, Damage, Range;
        internal readonly float Interval, Reload, Draw;

        private ItemRules(int capacity, int reserve, int damage, float interval, float reload, float draw)
        {
            Capacity = capacity;
            Reserve = reserve;
            Damage = damage;
            Range = 100;
            Interval = interval;
            Reload = reload;
            Draw = draw;
        }

        internal const int Primary = 11, Secondary = 12;
        private static readonly ItemRules First = new(30, 60, 26, .12f, 3.23f, .22f);
        private static readonly ItemRules Second = new(10, 30, 20, .28f, 1.47f, .15f);
        internal static bool IsValid(int slot) => slot == Primary || slot == Secondary;
        internal static ItemRules At(int slot) => slot switch
        {
            Primary => First,
            Secondary => Second,
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        };
    }

    internal static class Sequence
    {
        // Zero is reserved. All active windows are far smaller than half the sequence space.
        internal static bool Newer(uint value, uint previous) =>
            value != 0 && (previous == 0 || unchecked((int)(value - previous)) > 0);

        internal static uint Next(uint previous) => previous == uint.MaxValue ? 1 : previous + 1;
        internal static bool Reached(uint now, uint deadline) => unchecked((int)(now - deadline)) >= 0;
    }

    internal sealed partial class BattleLoadout
    {
        private struct Stock
        {
            internal int Clip, Reserve;
            internal Stock(ItemRules rules) { Clip = rules.Capacity; Reserve = rules.Reserve; }
        }

        private readonly uint tickRate;
        private Stock first, second;
        private uint reloadRequest, actionRequest, cycleEnd;
        private ref Stock Current => ref (Slot == ItemRules.Primary ? ref first : ref second);
        internal int Generation { get; private set; }
        internal int Slot { get; private set; } = ItemRules.Primary;
        internal int Clip => Current.Clip;
        internal int Reserve => Current.Reserve;
        internal uint Revision { get; private set; }
        internal uint ReadyAt { get; private set; }
        internal uint ShotCount { get; private set; }
        internal uint Resolved { get; private set; }
        internal uint Pending { get; private set; }
        internal ActionDecision LastDecision { get; private set; }
        internal EquipmentPhase Phase { get; private set; }
        internal bool Reloading => Phase == EquipmentPhase.Reloading;
        internal const uint GraceTicks = 3;

        internal BattleLoadout(uint tickRate)
        {
            if (tickRate == 0) throw new ArgumentOutOfRangeException(nameof(tickRate));
            this.tickRate = tickRate;
        }

        private uint Duration(float seconds) => (uint)Math.Ceiling(seconds * tickRate);

        internal void Spawn(int generation, uint now)
        {
            Generation = generation;
            Slot = ItemRules.Primary;
            first = new Stock(ItemRules.At(ItemRules.Primary));
            second = new Stock(ItemRules.At(ItemRules.Secondary));
            Revision = reloadRequest = actionRequest = ShotCount = Resolved = Pending = cycleEnd = 0;
            LastDecision = ActionDecision.None;
            BeginDraw(now);
        }

        private void BeginDraw(uint now)
        {
            Phase = EquipmentPhase.Drawing;
            ReadyAt = unchecked(now + Duration(ItemRules.At(Slot).Draw));
            // A faster draw cannot erase a cooldown that already started on the other slot.
            if (ShotCount != 0 && !Sequence.Reached(ReadyAt, cycleEnd)) ReadyAt = cycleEnd;
        }

        internal void Deactivate()
        {
            CancelBuffered(ActionDecision.Inactive);
            Phase = EquipmentPhase.Inactive;
        }

        private ActionDecision Check(int generation, uint selection)
        {
            if (generation != Generation) return ActionDecision.PreviousLife;
            if (Phase == EquipmentPhase.Inactive) return ActionDecision.Inactive;
            if (selection != Revision) return ActionDecision.ChangedSlot;
            return ActionDecision.Accepted;
        }

        internal ActionDecision Select(int generation, uint request, int slot, uint now)
        {
            if (generation != Generation) return ActionDecision.PreviousLife;
            if (Phase == EquipmentPhase.Inactive) return ActionDecision.Inactive;
            if (!ItemRules.IsValid(slot)) return ActionDecision.Invalid;
            if (!Sequence.Newer(request, Revision)) return ActionDecision.Duplicate;
            CancelBuffered(ActionDecision.ChangedSlot);
            Revision = request;
            if (slot != Slot)
            {
                Slot = slot;
                BeginDraw(now);
            }
            return ActionDecision.Accepted;
        }

        internal ActionDecision BeginReload(int generation, uint selection, uint request, uint now)
        {
            var check = Check(generation, selection);
            if (check != ActionDecision.Accepted) return check;
            if (!Sequence.Newer(request, reloadRequest)) return ActionDecision.Duplicate;
            reloadRequest = request;
            if (Reloading) return ActionDecision.Busy;
            var rules = ItemRules.At(Slot);
            if (Clip >= rules.Capacity) return ActionDecision.Full;
            if (Reserve <= 0) return ActionDecision.NoReserve;
            CancelBuffered(ActionDecision.Busy);
            Phase = EquipmentPhase.Reloading;
            ReadyAt = unchecked(now + Duration(rules.Reload));
            return ActionDecision.Accepted;
        }

        // Returns true only when a reload has actually transferred ammunition.
        internal bool Advance(uint now)
        {
            if (Phase == EquipmentPhase.Ready || Phase == EquipmentPhase.Inactive ||
                !Sequence.Reached(now, ReadyAt)) return false;
            bool refill = Reloading;
            if (refill)
            {
                int amount = Math.Min(ItemRules.At(Slot).Capacity - Clip, Reserve);
                Current.Clip += amount;
                Current.Reserve -= amount;
            }
            Phase = EquipmentPhase.Ready;
            return refill;
        }

        private ActionDecision Resolve(ActionDecision decision)
        {
            Pending = 0;
            Resolved = actionRequest;
            return LastDecision = decision;
        }

        private void CancelBuffered(ActionDecision reason)
        {
            if (Pending != 0) Resolve(reason);
        }

        // Never shorten the server cooldown. A single slightly early input can wait for the ready tick.
        // Superseded inputs close with the same cumulative receipt when the buffered one retires.
        internal ActionDecision Offer(int generation, uint selection, uint sequence, uint now, bool validAim)
        {
            if (generation != Generation) return ActionDecision.PreviousLife;
            if (!Sequence.Newer(sequence, actionRequest)) return ActionDecision.Duplicate;
            actionRequest = sequence;
            if (Pending != 0) return ActionDecision.Busy;
            var check = Check(generation, selection);
            if (check != ActionDecision.Accepted) return Resolve(check);
            if (!validAim) return Resolve(ActionDecision.Invalid);
            if (Reloading) return Resolve(ActionDecision.Busy);
            if (Clip <= 0) return Resolve(ActionDecision.Empty);
            if (Phase != EquipmentPhase.Ready && !Sequence.Reached(now, ReadyAt))
            {
                if (unchecked(ReadyAt - now) > GraceTicks) return Resolve(ActionDecision.Busy);
                Pending = sequence;
                return ActionDecision.Deferred;
            }
            return Commit(now);
        }

        internal bool CommitBuffered(uint now)
        {
            if (Pending == 0 || !Sequence.Reached(now, ReadyAt)) return false;
            if (unchecked(now - ReadyAt) > GraceTicks) { Resolve(ActionDecision.Busy); return false; }
            return Commit(now) == ActionDecision.Accepted;
        }

        private ActionDecision Commit(uint now)
        {
            Current.Clip--;
            ShotCount++;
            Phase = EquipmentPhase.Cycling;
            cycleEnd = ReadyAt = unchecked(now + Duration(ItemRules.At(Slot).Interval));
            return Resolve(ActionDecision.Accepted);
        }
    }
}
