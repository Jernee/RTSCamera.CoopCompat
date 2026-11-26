using System;
using System.Collections.Generic;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// 1. The RTS options menu (key L) lives in MissionSharedLibrary.View.MissionMenuViewBase. Activating it
    ///    calls PauseGame(), which does MBCommon.PauseGameEngine(), RegisterActiveStateDisableRequest and,
    ///    unconditionally, MissionState.Current.Paused = true. On a co-op client a mission-wide pause is illegal:
    ///    the peer that keeps ticking while the local peer freezes is what made opening the menu crash the other
    ///    player. Skipping PauseGame() leaves _enginePausedBySelf / _missionPausedBySelf false so UnpauseGame()
    ///    is a no-op too.
    ///
    /// 2. RTSCamera's in-battle time-speed / cheat toggles (MissionSpeedLogic.TogglePause, SetSlowMotionMode,
    ///    SetFastForwardMode, Patch_Mission.Prefix_UpdateSceneTimeSpeed (skipped with vanilla still running),
    ///    SwitchTeamLogic.SwapTeam,
    ///    DisableDeathLogic.SetDisableDeath) mutate MissionState.Current.Paused, Mission.Scene.TimeSpeed,
    ///    Mission.PlayerTeam, or Mission.DisableDying locally on one client mid-battle. Suppressing them in
    ///    co-op keeps the battle synchronized across peers without touching campaign-map time controls.
    ///
    /// 3. Before RTSCameraConfig.Serialize() writes to disk (e.g. when the user closes the L menu), temporarily
    ///    restore any config fields that CoopSession.ApplyMissionPolicy forced for co-op so the player's
    ///    single-player settings are not overwritten on disk.
    /// </summary>
    internal static class MenuPausePatch
    {
        public static bool Prefix_PauseGame()
        {
            if (!Settings.SuppressMenuPause) return true;
            if (CoopSession.Mission == null) return true;
            if (!CoopSession.IsLive) return true;

            Log.Once("menu-pause",
                "Suppressed RTSCamera menu pause in a co-op session (menu opens, mission keeps ticking)");
            return false;
        }

        public static bool Prefix_BlockInBattleSpeedAndCheats()
        {
            if (!Settings.SuppressMenuPause) return true;
            if (CoopSession.Mission == null || !CoopSession.IsLive) return true;

            Log.Once("mission-speed-cheats",
                "Suppressed RTSCamera in-mission pause/slow-motion/fast-forward/team-swap/disable-death in co-op");
            return false;
        }

        /// <summary>
        /// Patch_Mission.Prefix_UpdateSceneTimeSpeed is a Harmony prefix on Mission.UpdateSceneTimeSpeed; its bool
        /// means "run vanilla?". Skip RTSCamera's slow-motion override but return true for it, so vanilla time-speed
        /// handling keeps running (a bare "return false" would skip vanilla UpdateSceneTimeSpeed every frame).
        /// </summary>
        public static bool Prefix_SkipRtsTimeSpeedPrefix(ref bool __result)
        {
            if (!Settings.SuppressMenuPause) return true;
            if (CoopSession.Mission == null || !CoopSession.IsLive) return true;

            __result = true;
            Log.Once("mission-timespeed", "Skipped RTSCamera slow-motion time-speed override in co-op (vanilla runs)");
            return false;
        }

        public static void Prefix_SerializeConfig(out Dictionary<string, object> __state)
        {
            __state = null;
            if (!CoopSession.IsLive) return;
            try
            {
                CoopSession.RestoreSavedConfigValues(out __state);
            }
            catch (Exception e)
            {
                Log.Once("cfg-restore-err", "Restoring RTSCamera config before Serialize threw: " + e.Message);
            }
        }

        public static void Postfix_SerializeConfig(Dictionary<string, object> __state)
        {
            if (__state == null) return;
            try
            {
                CoopSession.ReapplyConfigOverrides(__state);
            }
            catch (Exception e)
            {
                Log.Once("cfg-reapply-err", "Reapplying RTSCamera config after Serialize threw: " + e.Message);
            }
        }
    }
}
