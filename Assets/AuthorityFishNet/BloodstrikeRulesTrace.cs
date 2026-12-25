#if UNITY_EDITOR || DEBUG
using System;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        internal bool CaptureRules => combatProbeServer || WeakSample;
    }

    public sealed partial class BloodstrikePlayer
    {
        private int ruleSequence;

        // One log line per state change or request. No per-tick allocations in steady state.
        partial void TraceRule(string op, int life, uint revision, uint request, int value, ActionDecision outcome)
        {
            if (!BloodstrikeSession.Instance.CaptureRules) return;
            Debug.Log(FormattableString.Invariant($"[CA Rules/1] {ObjectId},{++ruleSequence},{TimeManager.TickRate},{TimeManager.LocalTick},{op},{life},{revision},{request},{value},{outcome}|{equipment.TraceState()}"));
        }
    }
}
#endif
