using System;
using System.Reflection;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Keeps RTSCamera's global UI patches from crashing a mission that has no RTSCameraLogic.
    ///
    /// RTSCamera patches vanilla UI that exists in every mission (crosshair, hit marker, equipment drop/controller
    /// views, formation markers), and those patches read <c>RTSCameraLogic.Instance.SwitchFreeCameraLogic</c> with no
    /// null check. v0.2.2/v0.2.3 kept RTSCameraLogic out of co-op tournaments, which made Instance null there; v0.2.4
    /// no longer does, so these guards are no-ops wherever RTS Camera runs and only matter in a mission that RTS
    /// Camera's own MissionStartingHandler skips.
    ///
    /// Each guard sits in front of one of those RTSCamera patches. While RTSCameraLogic.Instance is set it does
    /// nothing. While it is null, RTSCamera is not running in this mission, so the RTS patch is skipped and vanilla
    /// runs: for RTS prefixes that means returning true for them (bool = "run vanilla?").
    /// </summary>
    internal static class MissingRtsLogicGuard
    {
        private static FieldInfo _instanceField;
        private static bool _logged;

        private static bool RtsLogicMissing()
        {
            try
            {
                if (_instanceField == null)
                {
                    var type = Refl.T("RTSCamera.Logic.RTSCameraLogic");
                    _instanceField = type?.GetField("Instance",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (_instanceField == null) return false; // cannot tell: leave RTSCamera alone
                }

                if (_instanceField.GetValue(null) != null) return false;

                if (!_logged)
                {
                    _logged = true;
                    string mode;
                    try { mode = CoopSession.MissionMode(); } catch { mode = "?"; }
                    Log.Info("RTSCameraLogic is not in this mission (" + mode +
                             "); skipping RTSCamera crosshair/equipment/formation-marker patches so vanilla UI runs");
                }
                return true;
            }
            catch (Exception e)
            {
                Log.Once("rts-logic-guard-err", "RTSCameraLogic guard failed: " + e.Message);
                return false;
            }
        }

        /// <summary>Front of an RTSCamera bool prefix: when RTSCameraLogic is absent, make it "return true" (run vanilla).</summary>
        public static bool Prefix_RunVanillaWhenNoRtsLogic(ref bool __result)
        {
            if (!RtsLogicMissing()) return true;
            __result = true;
            return false;
        }

        /// <summary>Front of an RTSCamera void postfix: when RTSCameraLogic is absent, skip it.</summary>
        public static bool Prefix_SkipWhenNoRtsLogic()
        {
            return !RtsLogicMissing();
        }

        private static WeakReference _cmdMission = new WeakReference(null);
        private static bool _cmdMissionHasLogic;

        /// <summary>
        /// Front of CommandSystem's Patch_OrderTroopPlacer.Postfix_OnMissionTick, which calls
        /// Mission.GetMissionBehavior&lt;CommandSystemLogic&gt;().OutlineColorSubLogic without a null check.
        /// Skipped in a mission that has no CommandSystemLogic (e.g. a co-op tournament).
        /// </summary>
        public static bool Prefix_SkipWhenNoCommandSystemLogic(object __0)
        {
            try
            {
                // No mission: the RTS postfix we are fronting does Mission.GetMissionBehavior<CommandSystemLogic>(),
                // so running it would throw. Skip it.
                var mission = Refl.Get(__0, "Mission");
                if (mission == null) return false;
                if (!ReferenceEquals(mission, _cmdMission.Target))
                {
                    _cmdMission = new WeakReference(mission);
                    _cmdMissionHasLogic = MissionHelpers.Find(mission, "CommandSystemLogic") != null;
                }
                return _cmdMissionHasLogic;
            }
            catch (Exception e)
            {
                Log.Once("cmd-logic-guard-err", "CommandSystemLogic guard failed: " + e.Message);
                return true;
            }
        }
    }
}
