using System;
using System.Reflection;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Vanilla 1.5.7 MissionGauntletMainAgentControlModeView.OnAgentRemoved calls HandleClosingHold when the main
    /// agent is removed. HandleClosingHold null-checks its datasource but then calls
    /// <c>MissionScreen.UnregisterRadialMenuObject(this)</c> unconditionally.
    ///
    /// MissionScreen's IMissionListener.OnEndMission finalizes every MissionView and calls UnregisterView, which
    /// sets <c>missionView.MissionScreen = null</c>. The view stays a mission behavior, so an agent removed after
    /// that point still reaches OnAgentRemoved. Coop's TournamentMatchLifecycle.Dispose (CoopTournamentController
    /// .OnLeaving) does exactly that: ClearNativeAgents -> Agent.FadeOut(main agent) -> NullReferenceException.
    /// Coop's GameThread.RunSafe catches it, but the rest of that cleanup lambda (ClearCorpses, registry, world
    /// items, interpolator, missiles) never runs. RTS Camera 5.5.5 does not patch this view at all.
    ///
    /// The guard skips OnAgentRemoved only when the view has already been finalized (MissionScreen or Mission is
    /// null): there is no radial menu or time-speed request left to close then. A live view is untouched.
    /// </summary>
    internal static class ControlModeViewGuard
    {
        private static PropertyInfo _missionScreen;
        private static PropertyInfo _mission;

        private static PropertyInfo Declared(Type type, string name)
        {
            // Walk to the declaring base type (MissionView.MissionScreen, MissionBehavior.Mission) so a hidden or
            // overloaded member can never make the lookup ambiguous.
            for (var t = type; t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                            BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
        }

        public static bool Prefix_OnAgentRemoved(object __instance)
        {
            try
            {
                if (__instance == null) return true;
                if (_missionScreen == null) _missionScreen = Declared(__instance.GetType(), "MissionScreen");
                if (_mission == null) _mission = Declared(__instance.GetType(), "Mission");
                if (_missionScreen == null || _mission == null) return true; // cannot tell: run vanilla

                if (_missionScreen.GetValue(__instance) != null && _mission.GetValue(__instance) != null)
                    return true;

                Log.Once("control-mode-finalized",
                    "Skipped MissionGauntletMainAgentControlModeView.OnAgentRemoved on a finalized view " +
                    "(MissionScreen already null; agent removed after mission end, mode=" + SafeMode() + ")");
                return false;
            }
            catch (Exception e)
            {
                Log.Once("control-mode-guard-err", "ControlModeViewGuard failed, running vanilla: " + e.Message);
                return true;
            }
        }

        private static string SafeMode()
        {
            try { return CoopSession.MissionMode(); } catch { return "?"; }
        }
    }
}
