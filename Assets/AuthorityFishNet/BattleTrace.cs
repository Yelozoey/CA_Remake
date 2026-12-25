#if UNITY_EDITOR || DEBUG || BLOODSTRIKE_REPLAY
using System;

namespace AuthorityFishNet
{
    internal sealed partial class BattleLoadout
    {
        // Versioned, culture-independent state. Include both stocks and the hidden deadlines:
        // matching the current HUD alone cannot prove that switching away and back is correct.
        internal string TraceState() => FormattableString.Invariant(
            $"{Generation},{Slot},{Revision},{Phase},{ReadyAt},{first.Clip},{first.Reserve},{second.Clip},{second.Reserve},{ShotCount},{Resolved},{Pending},{LastDecision},{reloadRequest},{actionRequest},{cycleEnd}");
    }
}
#endif
