using System;
using System.Reflection;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Leaves co-op battle exit and rewards to Coop/vanilla:
    ///
    ///  1. RTSCamera.Patch.Patch_BattleEndLogic.Prefix_TryExit:
    ///     RTSCamera's Harmony prefix on BattleEndLogic.TryExit (CommandMode swaps in its own exit rules).
    ///     It is itself a Harmony prefix, so its bool return value means "run vanilla TryExit?". Skipping it
    ///     MUST set <c>__result = true</c>. v0.2.0 skipped it with a bare <c>return false</c>: the skipped RTS
    ///     prefix then reported false, Harmony skipped vanilla TryExit, and the scoreboard received the default
    ///     ExitResult.False, i.e. "you can't retreat, there are enemies nearby" on every exit attempt in co-op,
    ///     including after a won battle. That was the cannot-leave-a-won-battle bug.
    ///
    ///  2. CommandBattleBehavior.StartCommandBattle is blocked in co-op (single-player command-battle launch), and
    ///     a CommandMode flag left over from a single-player command battle is cleared at each co-op mission start.
    ///
    ///  3. RTSCamera.Logic.SubLogic.CampaignSkillLogic (GiveXpForScouting / GiveXpForTactics):
    ///     Calls Hero.AddSkillXp directly on the client. HeroDeveloper XP is server-authoritative in Coop
    ///     (SetSkillXpPatch / ChangeSkillLevelPatch block it on clients), so these are skipped in co-op.
    /// </summary>
    internal static class BattleEndPatch
    {
        /// <summary>Prefix on RTSCamera's own TryExit prefix: skip it AND tell Harmony to run vanilla TryExit.</summary>
        public static bool Prefix_Prefix_TryExit(ref bool __result)
        {
            if (!Settings.DeferBattleEndToCoop) return true;
            if (!CoopSession.IsLive) return true;

            __result = true; // the RTS prefix "returns true": vanilla BattleEndLogic.TryExit runs and decides
            Log.Once("battle-end",
                "Deferred battle exit to vanilla BattleEndLogic.TryExit (RTSCamera CommandMode override skipped)");
            return false;
        }

        public static bool Prefix_BlockCommandBattleInCoop()
        {
            if (!Settings.DeferBattleEndToCoop) return true;
            if (!CoopSession.IsLive) return true;

            Log.Once("command-battle-block",
                "Blocked RTSCamera single-player CommandMode battle launch in co-op");
            return false;
        }

        public static bool Prefix_SkipClientSkillXpInCoop()
        {
            if (!Settings.DeferBattleEndToCoop) return true;
            if (!CoopSession.IsLive) return true;

            Log.Once("client-skill-xp",
                "Skipped RTSCamera client-side Scouting/Tactics AddSkillXp in co-op (server owns HeroDeveloper XP)");
            return false;
        }

        /// <summary>
        /// CommandBattleBehavior.CommandMode is a public static that RTSCamera clears on its own exit paths. If a
        /// single-player command battle left it set, every RTSCamera CommandMode branch (exit rules, banner
        /// bearers, naval spawn) would apply to a co-op battle. Command battles cannot start in co-op, so a true
        /// value at a co-op mission start is always stale.
        /// </summary>
        public static void ClearStaleCommandMode()
        {
            if (!Settings.DeferBattleEndToCoop || !CoopSession.IsLive) return;

            try
            {
                foreach (var type in Refl.AllTypes("RTSCamera.CampaignGame.Behavior.CommandBattleBehavior"))
                {
                    var field = type.GetField("CommandMode",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (field == null || field.FieldType != typeof(bool)) continue;
                    if (!(bool)field.GetValue(null)) continue;

                    field.SetValue(null, false);
                    Log.Info("Cleared a stale RTSCamera CommandMode flag at co-op mission start");
                }
            }
            catch (Exception e)
            {
                Log.Once("command-mode-clear-err", "Clearing RTSCamera CommandMode failed: " + e.Message);
            }
        }

        /// <summary>
        /// Diagnostic (Verbose only): logs every exit attempt with the state vanilla decided it from. Runs once per
        /// click, so it also records the ExitResult.False answers that show up as "can't retreat".
        /// </summary>
        public static void Postfix_TryExit(object __result)
        {
            if (!Settings.Verbose || !CoopSession.IsLive) return;

            try
            {
                var mission = CoopSession.Mission;
                var logic = MissionHelpers.Find(mission, "BattleEndLogic");
                Log.Info("BattleEndLogic.TryExit -> " + (__result?.ToString() ?? "null") +
                         " missionEnded=" + (Refl.Get(mission, "MissionEnded")?.ToString() ?? "?") +
                         " playerVictory=" + (Refl.Get(logic, "PlayerVictory")?.ToString() ?? "?") +
                         " enemyVictory=" + (Refl.Get(logic, "EnemyVictory")?.ToString() ?? "?") +
                         " coopMission=" + CoopSession.IsCoopMission());
            }
            catch (Exception e)
            {
                Log.Once("battle-end-diag", "Battle-end diagnostic failed: " + e.Message);
            }
        }
    }
}
