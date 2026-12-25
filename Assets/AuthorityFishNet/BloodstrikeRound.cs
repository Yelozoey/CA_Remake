using System;
using System.Linq;
using UnityEngine;

namespace AuthorityFishNet
{
    public enum BloodstrikeRoundPhase : byte { Waiting, Playing, Finished }

    public sealed partial class BloodstrikeSession
    {
        // Map 1, mode 1 in GameRule.json. The native 40-kill rule scales by 2/8 for this two-slot room.
        private const int RoundLengthSeconds = 900;
        private const int KillTarget = 10;
        internal BloodstrikeRoundPhase Phase { get; private set; }
        internal int Winner { get; private set; } = -1;
        internal bool Playing => Phase == BloodstrikeRoundPhase.Playing;
        private bool shortRound, timedRoundProbe, fullRoundProbe;
        private int finishedSeconds;
        internal float RespawnDelay => shortRound ? 1f : 10f;
        internal float SpawnProtection => shortRound ? .25f : 5f;

        private void ConfigureRound(string[] args)
        {
            shortRound = server && Debug.isDebugBuild && args.Contains("-fishRoundVerify");
            timedRoundProbe = server && Debug.isDebugBuild && args.Contains("-fishRoundTimeVerify");
            fullRoundProbe = Debug.isDebugBuild && args.Contains("-fishFullRoundVerify");
            network.TimeManager.OnTick += OnRoundTick;
        }

        private void StartRoundIfReady()
        {
            if (Phase != BloodstrikeRoundPhase.Waiting || actors.Count != 2) return;
            Phase = BloodstrikeRoundPhase.Playing;
            int duration = timedRoundProbe ? 3 : RoundLengthSeconds;
            endTick = network.TimeManager.LocalTick + (uint)(duration * network.TimeManager.TickRate);
            Debug.Log($"[CA Round] started kills={RoundKillTarget} seconds={duration} respawnSeconds={RespawnDelay:F2} protectionSeconds={SpawnProtection:F2}");
        }

        private int RoundKillTarget => shortRound ? 2 : KillTarget;

        private void OnRoundTick()
        {
            if (server && Playing && RemainingSeconds == 0)
                EndRound(score[0] == score[1] ? -1 : score[0] > score[1] ? 0 : 1, "time");
        }

        private void EndRound(int winner, string reason)
        {
            finishedSeconds = RemainingSeconds;
            Phase = BloodstrikeRoundPhase.Finished;
            Winner = winner;
            Debug.Log($"[CA Round] ended reason={reason} winner={winner} score={score[0]}-{score[1]}");
        }

        private void RemovePlayerFromRound()
        {
            if (actors.Count == 0)
            {
                Phase = BloodstrikeRoundPhase.Waiting;
                Winner = -1;
                endTick = 0;
                Array.Clear(score, 0, score.Length);
                Debug.Log("[CA Round] lobby reset");
            }
            else if (Playing)
                EndRound(actors.Values.First().Team, "disconnect");
        }

        internal void AwardPoint(int side)
        {
            if (!Playing) return;
            score[side]++;
            if (score[side] >= RoundKillTarget)
                EndRound(side, "score");
        }
    }
}
