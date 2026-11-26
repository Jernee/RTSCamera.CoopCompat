using System;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Forces RTSCamera's config into a co-op-safe shape at mission start, on every peer. Runs as a postfix on
    /// the behavior initialisers RTSCamera adds to every mission, so it lands no matter which of them the
    /// mission actually creates, and dedupes per mission in case both fire.
    /// </summary>
    internal static class MissionStartPatch
    {
        private static object _lastMission;

        public static void Postfix_MissionStart()
        {
            try
            {
                var mission = CoopSession.Mission;
                if (mission == null) return;
                if (ReferenceEquals(mission, _lastMission)) return;
                _lastMission = mission;

                CoopSession.ApplyMissionPolicy();
            }
            catch (Exception e)
            {
                Log.Error("MissionStartPatch failed: " + e);
            }
        }

        public static void Reset()
        {
            _lastMission = null;
        }
    }
}
