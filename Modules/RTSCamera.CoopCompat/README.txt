RTSCamera.CoopCompat v0.2.7
==========================

Makes RTS Camera (and RTS Command) survive a Bannerlord Coop v0.1.9 session on Bannerlord 1.5.7.

Requires: Bannerlord 1.5.7, Coop 0.1.9, RTSCamera + RTSCamera.CommandSystem v5.5.5
(verified against the v5.5.5 assemblies in v0.2.6; the v5.5.4/5.5.5 API surface is identical — 5.5.5 is a 1.5.7
rebuild plus a rider/mount highlight fix.)

v0.2.7 targets Bannerlord Coop 0.1.9. The RTS Camera side needed nothing: RTS Camera is still current at v5.5.5.
On the Coop side every hook this module patches was re-read out of the shipped 0.1.9 assemblies and none had moved.
The release also carries the review fixes that came out of that pass: the join bypass now matches module ids
exactly instead of by substring (an add-on whose id starts with RTSCamera is refused again), it applies only on
Coop 0.1.9, it sends the continuation once per join, and a failed continuation logs the real exception.

v0.2.6 lets you run RTS Camera without staging it on the dedicated server. Coop refuses any client module the
server does not list ("Server does not support module 'RTS Camera' (RTSCamera)."). RTS Camera and RTS Command are
client-side mods the dedicated server never runs — it never enters a mission — so this module now ignores a
refusal whose ONLY complaint is those two modules and continues the join the same way Coop does when it accepts.
Nothing else is weakened: another module, a version mismatch, a Coop build mismatch or an unsupported DLC still
refuses the join, and so does a refusal that mixes an RTS line with anything else. To use it, empty the "modules"
array in the server's CoopData/DedicatedServer/server-config.json, remove the RTSCamera folders from
engine/Modules, and restart — but only once every player has this build. Setting: AllowClientOnlyRtsModules.
v0.2.5 fixes the crash after winning a tournament round (exit 0xE0434352, TargetInvocationException). From the crash
dump: when Coop clears the arena between rounds it removes agents instantly, and RTS Camera then tries to reset the
outline on an agent whose 3D model is already gone. That is a memory access error the game cannot recover from. The
outline reset is now skipped for agents removed this way. Setting: GuardInstantFadeContour.
v0.2.4 removes "tournament safe mode". v0.2.2/v0.2.3 kept RTS Camera's mission logic out of co-op tournaments and arena
fights and blocked free camera / soldier control there, which took RTS Camera's UI away and broke more than it fixed.
RTS Camera now runs in tournaments and arenas exactly as in any other mission. The old TournamentSafeMode setting is gone
(the settings file is rewritten without it).
v0.2.4 also adds:
 - a boot line "RTSCamera.CoopCompat <version> loaded; patches resolved=N skipped=[...]" in this module's log and in the
   game's rgl_log. No line means the module is not enabled in the launcher.
 - a fix for the NullReferenceException in MissionGauntletMainAgentControlModeView.HandleClosingHold when a tournament
   ends (vanilla view already finalized when Coop clears the arena agents). Setting: GuardFinalizedControlModeView.
 - quieter Coop logs: character previews in the tournament bracket and character tableaus no longer log
   "Client created managed TaleWorlds.Core.Equipment" as ERR with a stack trace. Setting: QuietUiEquipmentLog.
v0.2.3 fixes the hard crash (no error message) when an arena fight, practice fight or tournament loads, and the
folded/sideways character dolls. Earlier versions applied their patches while the game was still loading
modules. Patching RTS Camera's PlayerControlAgent made the game set up its ~220 built-in animation shortcuts
before the animation table existed, so every shortcut was broken for the whole session. The arena crowd then
crashed the engine (TaleWorlds.Native, PrefetchAnimationClip). Patches now go in once the main menu is up. If
anything else breaks the shortcuts, this module repairs them at the main menu and at mission start, and logs
"Repaired N of M animation shortcuts".
v0.1.2 fixed the launcher CAUTION dialog ("depends on Coop (i-1.-1.-1.-1)") by using optional
DependedModuleMetadatas instead of DependedModules without a DependentVersion.
v0.2.2 targets the crash on entering any co-op tournament (with or without other players). This module keeps
RTS Camera's mission logic out of co-op tournaments, but RTS Camera's always-on crosshair / hit-marker /
equipment-view / formation-marker patches read RTSCameraLogic.Instance without a null check, so the first
crosshair tick threw a NullReferenceException. Those patches are now skipped (vanilla UI runs) in any mission
that has no RTSCameraLogic; the same guard covers RTS Command's OrderTroopPlacer tick.
v0.2.1 fixes "can't retreat / enemies nearby" when leaving a won co-op battle. The cause was this module:
its patch on RTSCamera's TryExit prefix returned false without setting the prefix's result, so Harmony
skipped vanilla BattleEndLogic.TryExit and every exit attempt in co-op returned ExitResult.False. The same
mistake skipped vanilla Mission.UpdateSceneTimeSpeed; that is fixed too. v0.2.0's 12-second "watchdog" is
removed: it never reached the real cause, and it could declare a win before Coop had fielded the enemy side.
Also fixed: RTSCamera settings forced for co-op could be written to disk from the second co-op battle on,
and stayed in effect after you left co-op.

Client-only module. Its module id is `DedicatedServer.RTSCameraCoopCompat` so Coop's ModuleValidator
exempts it from the server-client module handshake: you do NOT need to put it on the dedicated server
or restart the server, and players can install or update it independently. Since v0.2.6 the same is true of
RTS Camera and RTS Camera Command System themselves (see the v0.2.6 note above) — the server no longer has to
carry them, so an RTS Camera update is a client-only update.

WHAT IT DOES
  1. RTS options menu (L) opens without pausing the mission, and single-player config is preserved.
     - MissionMenuViewBase.PauseGame() is skipped in a co-op session (a client-side mission pause is
       what made opening settings in battle crash the other player).
     - In-battle speed/cheat toggles (MissionSpeedLogic.TogglePause / SetSlowMotionMode /
       SetFastForwardMode, Patch_Mission.Prefix_UpdateSceneTimeSpeed, SwitchTeamLogic.SwapTeam,
       DisableDeathLogic.SetDisableDeath) are blocked in co-op battles so one client cannot locally
       desync scene TimeSpeed or teams. Campaign-map time controls (pause/speed up on the map) are
       untouched and remain enabled via the server's allowClientTimeControls setting.
     - Any RTSCameraConfig fields forced for co-op are restored around RTSCameraConfig.OnMenuClosed()
       so closing the L menu in co-op never overwrites your single-player RTSCameraConfig.xml.

  2. Soldier control (E / F / return from free camera) limited strictly to your own party's troops.
     - Replaces MissionSharedLibrary.Utilities.Utility.IsInPlayerParty(Agent) in co-op so it inspects
       Coop's CoopAgentOrigin (Party / BattleCombatant) against PartyBase.MainParty. (Vanilla
       RTSCamera only checked PartyAgentOrigin/PartyGroupAgentOrigin/SimpleAgentOrigin, which
       returned false for all Coop agents.)
     - Gates ControlTroopLogic.ForceControlAgent(Agent), ControlTroopLogic.SetToMainAgent(Agent),
       and MissionSharedLibrary.Utilities.Utility.PlayerControlAgent(Agent) so even the battle host
       (where INetworkAgentRegistry.IsLocallyControlled is true for AI lord and militia parties) can
       only possess troops from their own PartyBase.MainParty or their own Hero.MainHero.

  3. Co-op tournaments don't crash.
     - Detects co-op tournaments via CoopTournamentController / CoopTournamentBehavior as well as
       MissionMode.Tournament (Coop switches Mission.Mode to Battle during live tournament rounds).
     - Skips injecting RTSCamera and CommandSystem mission behaviors into co-op tournament missions
       (where dynamic per-round teams have null Formations/PlayerOrderController and Coop's
       TournamentSpectatorAgentManager manages a movable spectator MainAgent between rounds), and
       blocks SwitchCamera / SwitchToFreeCamera / UpdateMainAgentControllerInFreeCamera / LockToAgent.
     - Skips RTS Camera's crosshair, hit-marker, equipment-view and formation-marker patches, and RTS
       Command's OrderTroopPlacer tick, in any mission without their mission logic (they dereference it
       unchecked; the most likely cause of the tournament crash).

  4. Battle end & rewards left to Coop/vanilla.
     - Skips RTSCamera's Patch_BattleEndLogic.Prefix_TryExit in co-op and lets vanilla
       BattleEndLogic.TryExit decide (Coop's own battle-end logic runs untouched), blocks the
       single-player CommandBattle launch, and clears a CommandMode flag left over from one.
     - Skips RTSCamera's client-side CampaignSkillLogic Scouting/Tactics AddSkillXp calls in co-op
       (HeroDeveloper XP is server-authoritative in Coop).

SETTINGS
  Documents\Mount and Blade II Bannerlord\Configs\RTSCamera.CoopCompat.xml
  Set Verbose to true to log every exit attempt (result, missionEnded, victory flags) per peer.
  Obsolete v0.2.0 keys (PreventStuckBattleEnd, BattleEndGraceSeconds) are removed automatically.

LOG
  Documents\Mount and Blade II Bannerlord\Configs\RTSCamera.CoopCompat.log
  Look for "Patched <target>" lines at load.

INSTALL
  Copy the RTSCamera.CoopCompat folder into your client's Bannerlord `Modules\` folder and enable
  "RTSCamera Coop Compat" in the launcher (load after RTS Camera and RTS Camera Command System).
  No server install or server restart is required.

UNINSTALL
  Delete the folder. Nothing is written to saves.
