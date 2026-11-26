using System;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Fix for the tournament round-win crash (client 2572, 2026-11-24 05:23:02Z), read out of the dump:
    ///
    ///   AccessViolationException at TaleWorlds.MountAndBlade.MBAgentVisuals.SetContourColor
    ///     at RTSCameraAgentComponent.RTSCameraComponent.ClearContourColor
    ///     at Mission.OnAgentRemoved (Harmony-patched) &lt;- ManagedCallbacks Mission_OnAgentRemoved
    ///     at TaleWorlds.MountAndBlade.Agent.FadeOut
    ///     at Missions.Tournaments.TournamentMatchLifecycle.&lt;ClearNativeAgents&gt;b__20_0
    ///     ... TryBeginMatch &lt;- BeginUpdatedMatch &lt;- ApplySessionUpdate &lt;- Handle_SessionUpdated
    ///     (invoked by reflection from Common.Messaging.WeakDelegate.Invoke -> TargetInvocationException)
    ///
    /// Coop withdraws arena agents with Agent.FadeOut(hideInstantly: true). The engine reports the removal from
    /// inside that call, and RTS Camera's agent component then resets the agent's outline through its
    /// MBAgentVisuals, which the instant fade has already torn down: a native access violation. That is a corrupted
    /// state exception, so neither RTS Camera's own try/catch nor Coop's GameThread.WrapSafe can catch it, and the
    /// game exits with 0xE0434352 (the outer TargetInvocationException comes from Coop's reflective message broker).
    ///
    /// While an instant FadeOut is on the stack (this thread), ClearContourColor is skipped: the agent is
    /// disappearing on this frame, so there is no outline left to clear. Normal deaths and slow fades still clear
    /// their outline exactly as before.
    /// </summary>
    internal static class InstantFadeContourGuard
    {
        [ThreadStatic] private static int _instantFadeDepth;
        private static int _skipped;

        public static void Prefix_FadeOut(bool __0, out bool __state)
        {
            __state = __0;
            if (__0) _instantFadeDepth++;
        }

        public static Exception Finalizer_FadeOut(Exception __exception, bool __state)
        {
            if (__state && _instantFadeDepth > 0) _instantFadeDepth--;
            return __exception; // never swallow
        }

        public static bool Prefix_ClearContourColor()
        {
            if (_instantFadeDepth <= 0) return true;

            _skipped++;
            if (_skipped == 1 || _skipped % 100 == 0)
                Log.Info("Skipped RTSCamera ClearContourColor for an agent removed by an instant FadeOut " +
                         "(its visuals are already gone; count=" + _skipped + ")");
            return false;
        }
    }
}
