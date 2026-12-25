using UnityEngine;
using static AuthorityFishNet.BloodstrikePlayer;

namespace AuthorityFishNet
{
    public sealed partial class BloodstrikeSession
    {
        private bool roundProbeAim, roundProbeSawDeath, roundProbeSawRespawn, roundProbeReturning;
        private bool roundProbeRejoining;
        private float roundProbeFireAt, roundProbeExitAt, roundProbeAimAt;
        private int roundProbeAimLife, roundProbeRespawns;
        private bool IsRoundProbe => Probe == "round-shooter" || Probe == "round-target" ||
            Probe == "round-time" || Probe == "round-disconnect";

        private bool RejoinAfterDisconnectProbe()
        {
            if (Probe != "round-disconnect" || !roundProbeReturning || roundProbeRejoining) return false;
            roundProbeRejoining = true;
            roundProbeReturning = false;
            roundProbeExitAt = 0;
            Debug.Log("[CA Round] disconnect probe returned-to-lobby, joining again");
            Invoke(nameof(Join), 1f);
            return true;
        }

        internal void MoveRoundProbeAfterRespawn(BloodstrikePlayer player, uint tick, uint protectedUntil)
        {
            if (Demo && player == testTarget) { StartPatrol(); return; }
            if ((!shortRound && !fullRoundProbe) || player != testTarget) return;
            var state = player.Combat;
            Debug.Log($"[CA Round] respawn side={player.Team} generation={state.Generation} hp={state.Hp} at={player.Motor.Position} ammo={state.Clip}/{state.Reserve} tick={tick} protectedUntil={protectedUntil}");
            if (!PlaceExposedTarget())
                Fail("无法安排团竞复活后的对射。");
        }

        internal void RecordFullRoundHit(BloodstrikePlayer attacker, BloodstrikePlayer target, uint tick, uint protectedUntil)
        {
            if (!fullRoundProbe || !server || attacker != testShooter || target != testTarget) return;
            var state = target.Combat;
            if (tick < protectedUntil)
                Debug.Log($"[CA Round] spawn protection blocked hit generation={state.Generation} hp={state.Hp} tick={tick} protectedUntil={protectedUntil}");
            else if (state.Hp == 0)
                Debug.Log($"[CA Round] kill generation={state.Generation} score={state.Team0}-{state.Team1} tick={tick}");
        }

        private void ObserveRoundProbe(CombatFrame previous, CombatFrame current)
        {
            if (!IsRoundProbe) return;
            if (Probe == "round-disconnect" && roundProbeRejoining)
            {
                if (current.Phase != BloodstrikeRoundPhase.Playing) return;
                if (current.Team == 0 && current.Hp == 100 && current.Clip == 30 && current.Reserve == 60 &&
                    current.Team0 == 0 && current.Team1 == 0 && current.Seconds > 0)
                    Pass("round lifecycle PASS same client returned-to-lobby and joined a fresh round");
                else
                    Fail("再次开局后的生命、弹药或回合比分不正确。");
                return;
            }
            if (Probe == "round-target")
            {
                if (current.Hp == 0 && previous.Hp > 0) roundProbeSawDeath = true;
                if (roundProbeSawDeath && current.Generation > previous.Generation && current.Hp == 100 &&
                    current.Clip == 30 && current.Reserve == 60)
                {
                    roundProbeSawRespawn = true;
                    roundProbeSawDeath = false;
                    roundProbeRespawns++;
                    if (fullRoundProbe)
                        Debug.Log($"[CA Round] client respawn generation={current.Generation} hp={current.Hp} ammo={current.Clip}/{current.Reserve}");
                }
            }
            if (current.Phase != BloodstrikeRoundPhase.Finished || previous.Phase == current.Phase) return;
            bool valid = Probe switch
            {
                "round-time" => current.Winner == -1 && current.Team0 == 0 && current.Team1 == 0 && current.Seconds == 0,
                "round-disconnect" => current.Winner == current.Team && current.Team0 == 0 && current.Team1 == 0 && current.Hp == 100,
                _ => current.Winner == 0 && current.Team0 == (fullRoundProbe ? KillTarget : 2) && current.Team1 == 0 &&
                    (Probe != "round-target" || current.Hp == 0 && (fullRoundProbe
                        ? roundProbeRespawns == KillTarget - 1 && RoundOutageVerified
                        : roundProbeSawRespawn))
            };
            if (!valid)
            {
                Fail("团竞双端的击杀、复活或结算状态不匹配。");
                return;
            }
            Debug.Log($"[CA Round] client result role={Probe} team={current.Team} winner={current.Winner} score={current.Team0}-{current.Team1}");
            roundProbeExitAt = Time.unscaledTime + (Application.isMobilePlatform ? 2f : .7f);
        }

        internal bool TickRoundProbe(BloodstrikePlayer player)
        {
            if (!IsRoundProbe) return false;
            TickRoundOutageProbe(player);
            float now = Time.unscaledTime;
            if (roundProbeExitAt > 0 && now >= roundProbeExitAt && !roundProbeReturning)
            {
                roundProbeReturning = true;
                network.ClientManager.StopConnection();
                return true;
            }
            if (Probe == "round-shooter" && roundProbeAim && roundProbeExitAt == 0 && now >= roundProbeFireAt &&
                player.Combat.Phase == BloodstrikeRoundPhase.Playing)
            {
                if (fullRoundProbe)
                {
                    var target = ClientOpponent(player);
                    if (target == null || target.Combat.Generation != roundProbeAimLife || target.Combat.Hp == 0 ||
                        player.Combat.Reloading) return true;
                    if (player.Combat.Clip == 0)
                    {
                        player.Reload();
                        roundProbeFireAt = now + .5f;
                        return true;
                    }
                    bool testProtection = roundProbeAimLife > 1 && now < roundProbeAimAt + SpawnProtection;
                    roundProbeFireAt = testProtection ? roundProbeAimAt + SpawnProtection + .25f : now + .25f;
                    player.Fire(testYaw, testPitch);
                    return true;
                }
                roundProbeFireAt = now + .25f;
                player.Fire(testYaw, testPitch);
            }
            return true;
        }
    }
}
