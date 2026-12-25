#if UNITY_EDITOR || DEBUG
using System;
using UnityEngine;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        internal bool CheckDelivery { get; private set; }
    }

    public sealed partial class BloodstrikePlayer
    {
        private CombatFrame delayed;
        private bool dropped, sawRecovery, rapidSecond, injected;
        private int acceptedFast, acceptedSync, duplicate, stale;

        // Deterministic receiver test at the transport/application boundary. No socket loss is
        // needed to exercise either fallback, duplicate suppression or out-of-order delivery.
        partial void FilterDelivery(CombatFrame current, bool expedited, ref bool consumed)
        {
            if (!IsOwner || !BloodstrikeSession.Instance.CheckDelivery || injected) return;
            if (current.LastAccepted == 1 && expedited)
            {
                dropped = consumed = true;
                Debug.Log($"[CA Delivery] skip early copy revision={current.Revision} request=1");
            }
            if (current.LastAccepted == 2 && !expedited)
            {
                delayed = current;
                consumed = true;
                Debug.Log($"[CA Delivery] hold reliable copy revision={current.Revision} request=2");
            }
        }

        partial void ObserveDelivery(CombatFrame current, bool expedited, bool accepted)
        {
            if (!IsOwner || !BloodstrikeSession.Instance.WeakSample) return;
            if (!accepted)
            {
                if (current.Revision == clientState.Revision) duplicate++;
                else stale++;
                return;
            }
            if (current.ShotSerial == clientState.ShotSerial || current.Generation != clientState.Generation) return;
            if (expedited) acceptedFast++;
            else acceptedSync++;
            if (current.LastAccepted == 1) sawRecovery = !expedited;
            if (current.LastAccepted == 2) rapidSecond = expedited;
            string route = expedited ? "early" : "reliable";
            Debug.Log($"[CA Delivery] applied request={current.LastAccepted} revision={current.Revision} path={route} serial={current.ShotSerial} ammo={current.Clip}/{current.Reserve}");
        }

        partial void AfterDelivery(CombatFrame frame)
        {
            if (!IsOwner || injected || !BloodstrikeSession.Instance.CheckDelivery || frame.LastAccepted < 3 ||
                delayed.Revision == 0) return;
            injected = true;
            if (ApplyCombat(delayed, false) || ApplyCombat(frame, true) || clientState.Revision != frame.Revision)
                throw new InvalidOperationException("A stale or duplicate state changed the accepted frame.");
            Debug.Log($"[CA Delivery] ignored late={delayed.Revision} duplicate={frame.Revision} kept={clientState.Revision}");
        }

        internal void VerifyDelivery()
        {
            Debug.Log($"[CA Delivery] shots early={acceptedFast} reliable={acceptedSync} duplicates={duplicate} stale={stale}");
            if (!BloodstrikeSession.Instance.CheckDelivery) return;
            if (!dropped || !sawRecovery || !rapidSecond || !injected || duplicate < 1 || stale < 1 ||
                acceptedFast + acceptedSync != 33)
                throw new InvalidOperationException("An expected delivery path was not exercised.");
            Debug.Log("[CA Delivery] PASS early lost, reliable delayed, stale and duplicate ignored.");
        }
    }
}
#endif
