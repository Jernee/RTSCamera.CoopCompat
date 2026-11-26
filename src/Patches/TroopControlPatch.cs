using System;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Enforces "own troops only" across every RTSCamera troop-possession entry point:
    ///
    ///  1. MissionSharedLibrary.Utilities.Utility.IsInPlayerParty(Agent):
    ///     Vanilla RTSCamera checks `agent.Origin is PartyAgentOrigin / PartyGroupAgentOrigin / SimpleAgentOrigin`.
    ///     In Coop battles, CoopTroopSupplier wraps every spawned agent's origin in `CoopAgentOrigin`
    ///     (implementing `IAgentOriginBase` directly), so vanilla `IsInPlayerParty` returns false for ALL
    ///     agents in co-op. Replacing its answer with `CoopSession.OwnsAgent(agent)` makes RTSCamera's
    ///     `ControlAgentPreference` candidate picker, `IsHigherInMemberRoster`, and `ControlTroopLogic`
    ///     recognize the local player's own party troops.
    ///
    ///  2. ControlTroopLogic.ForceControlAgent(Agent), ControlTroopLogic.SetToMainAgent(Agent), and
    ///     MissionSharedLibrary.Utilities.Utility.PlayerControlAgent(Agent):
    ///     Pressing E (ControlTroop), returning from free camera (SwitchToAgent -> ControlMainAgent), or
    ///     auto-possessing an ally after death (OnAgentRemoved -> SetMainAgent -> SetToMainAgent) all funnel
    ///     through `SetToMainAgent` / `PlayerControlAgent` — NOT just `ForceControlAgent(Agent)`. Gating all
    ///     three ensures a player can only ever possess agents belonging to their own `PartyBase.MainParty`
    ///     (or their own `Hero.MainHero`), even on the battle host where `IsLocallyControlled` is true for all
    ///     AI lord and militia troops.
    /// </summary>
    internal static class TroopControlPatch
    {
        public static bool Prefix_IsInPlayerParty(object __0, ref bool __result)
        {
            if (!CoopSession.IsLive || CoopSession.Mission == null) return true;

            try
            {
                __result = CoopSession.OwnsAgent(__0);
                return false;
            }
            catch (Exception e)
            {
                Log.Once("isinparty-err", "Prefix_IsInPlayerParty threw: " + e.Message);
                return true;
            }
        }

        public static bool Prefix_ForceControlAgent(object __0, ref bool __result)
        {
            return CheckCanControl(__0, ref __result, "ForceControlAgent");
        }

        public static bool Prefix_SetToMainAgent(object __0, ref bool __result)
        {
            return CheckCanControl(__0, ref __result, "SetToMainAgent");
        }

        public static bool Prefix_PlayerControlAgent(object __0)
        {
            bool dummy = false;
            return CheckCanControl(__0, ref dummy, "PlayerControlAgent");
        }

        private static bool CheckCanControl(object agent, ref bool resultOnReject, string caller)
        {
            if (!Settings.RestrictTroopControlToOwnTroops) return true;
            if (!CoopSession.IsLive || CoopSession.Mission == null) return true;

            try
            {
                if (agent == null)
                {
                    resultOnReject = false;
                    return false;
                }

                if (CoopSession.OwnsAgent(agent)) return true;

                Log.Once("troop-refused",
                    "Refused control of an agent outside PartyBase.MainParty (" + caller + ")");
                resultOnReject = false;
                return false;
            }
            catch (Exception e)
            {
                Log.Error("TroopControlPatch (" + caller + ") threw, allowing control: " + e);
                return true;
            }
        }
    }
}
