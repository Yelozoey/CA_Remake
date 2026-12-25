using System;

namespace AuthorityFishNet
{
    internal enum HistoryDecision : byte
    {
        Valid, NoReference, TargetChanged, InvalidOrder, Gap, Missing, EpochChanged, Future, Expired
    }

    // A view sent by a client must be reconstructible from two server-owned publications.
    // This same span limit governs interpolation after packet loss and history validation.
    internal static class SnapshotWindow
    {
        internal const int PublishInterval = 2;
        internal const uint MaxSpan = PublishInterval * 2;
        internal const double MaximumSeconds = .200;

        // A marker can precede the next input tick plus the prediction queue (up to three ticks).
        // Also bound wall time so a stalled room cannot use a stale receipt with a small tick gap.
        internal static bool MatchesArrival(uint arrived, uint executing, double stamp, double now) =>
            unchecked(executing - arrived) <= 4 && double.IsFinite(stamp) && stamp >= 0 &&
            now >= stamp && now - stamp <= .150001;

        internal static HistoryDecision CheckReference(int target, int expectedTarget, uint earlier, uint later, uint now)
        {
            if (earlier == 0) return HistoryDecision.NoReference;
            if (target != expectedTarget) return HistoryDecision.TargetChanged;
            if (earlier > later) return HistoryDecision.InvalidOrder;
            if (later > now) return HistoryDecision.Future;
            if (later - earlier > MaxSpan) return HistoryDecision.Gap;
            return HistoryDecision.Valid;
        }

        internal static HistoryDecision CheckTimes(uint firstEpoch, uint secondEpoch, uint currentEpoch,
            double first, double second, ushort blend, double received, out double age)
        {
            age = double.NaN;
            if (firstEpoch != currentEpoch || secondEpoch != currentEpoch) return HistoryDecision.EpochChanged;
            if (!double.IsFinite(first) || !double.IsFinite(second) || !double.IsFinite(received) ||
                first < 0 || second < first) return HistoryDecision.InvalidOrder;
            if (second > received) return HistoryDecision.Future;
            age = received - (first + (second - first) * blend / ushort.MaxValue);
            return age <= MaximumSeconds + .000001 ? HistoryDecision.Valid : HistoryDecision.Expired;
        }
    }
}
