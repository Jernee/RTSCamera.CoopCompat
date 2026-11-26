# RTSCamera.CoopCompat

A client-side Bannerlord module that makes **RTS Camera** (and **RTS Camera Command System**) survive a
**Bannerlord Coop** session.

Requires: Bannerlord 1.5.7, Coop 0.1.8, RTSCamera + RTSCamera.CommandSystem v5.5.5
(the v5.5.4 → v5.5.5 API surface is identical; 5.5.5 is a 1.5.7 rebuild plus a rider/mount highlight fix).

**Client-only.** The module id is `DedicatedServer.RTSCameraCoopCompat`, which Coop's `ModuleValidator`
exempts from the server↔client module handshake. You do **not** need it on the dedicated server, you do
not need to restart the server, and players can install or update it independently.

## What it does

1. **RTS options menu (L) opens without pausing the mission**, and single-player config is preserved.
   - `MissionMenuViewBase.PauseGame()` is skipped in a co-op session — a client-side mission pause is what
     made opening settings in battle crash the other player.
   - In-battle speed/cheat toggles (`MissionSpeedLogic.TogglePause` / `SetSlowMotionMode` /
     `SetFastForwardMode`, `Patch_Mission.Prefix_UpdateSceneTimeSpeed`, `SwitchTeamLogic.SwapTeam`,
     `DisableDeathLogic.SetDisableDeath`) are blocked in co-op battles so one client cannot locally desync
     scene `TimeSpeed` or teams. Campaign-map time controls are untouched.
   - RTSCameraConfig fields forced for co-op are restored around `RTSCameraConfig.OnMenuClosed()`, so
     closing the L menu in co-op never overwrites your single-player `RTSCameraConfig.xml`.

2. **Soldier control (E / F / return from free camera) is limited strictly to your own party's troops.**
   - `Utility.IsInPlayerParty(Agent)` is replaced so it inspects Coop's `CoopAgentOrigin`
     (Party / BattleCombatant) against `PartyBase.MainParty` — vanilla RTSCamera only checked
     `PartyAgentOrigin` / `PartyGroupAgentOrigin` / `SimpleAgentOrigin`, which return false for all Coop agents.
   - `ControlTroopLogic.ForceControlAgent`, `ControlTroopLogic.SetToMainAgent` and
     `Utility.PlayerControlAgent` are gated, so even the battle host can only possess troops from their own
     `PartyBase.MainParty` or `Hero.MainHero`.

3. **Co-op tournaments don't crash.**
   - Detects co-op tournaments via `CoopTournamentController` / `CoopTournamentBehavior` as well as
     `MissionMode.Tournament` (Coop switches `Mission.Mode` to Battle during live rounds).
   - Skips injecting RTSCamera / CommandSystem mission behaviors into co-op tournament missions, and blocks
     `SwitchCamera` / `SwitchToFreeCamera` / `UpdateMainAgentControllerInFreeCamera` / `LockToAgent`.
   - Skips RTS Camera's crosshair, hit-marker, equipment-view and formation-marker patches, and RTS Command's
     `OrderTroopPlacer` tick, in any mission without their mission logic (they dereference it unchecked).

4. **Battle end & rewards are left to Coop/vanilla.**
   - `Patch_BattleEndLogic.Prefix_TryExit` is skipped in co-op so vanilla `BattleEndLogic.TryExit` decides;
     the single-player CommandBattle launch is blocked and a leftover CommandMode flag is cleared.
   - RTS Camera's client-side `CampaignSkillLogic` Scouting/Tactics `AddSkillXp` calls are skipped — HeroDeveloper
     XP is server-authoritative in Coop.

## Settings

`Documents\Mount and Blade II Bannerlord\Configs\RTSCamera.CoopCompat.xml`

| Key | Effect |
|---|---|
| `Verbose` | log every exit attempt (result, missionEnded, victory flags) per peer |
| `GuardInstantFadeContour` | skip RTS Camera's outline reset on agents Coop removed with an instant fade |
| `GuardFinalizedControlModeView` | guard `MissionGauntletMainAgentControlModeView.HandleClosingHold` at tournament end |
| `QuietUiEquipmentLog` | stop Coop logging character-preview equipment creation as ERR with a stack trace |

Obsolete v0.2.0 keys (`PreventStuckBattleEnd`, `BattleEndGraceSeconds`) and v0.2.2–v0.2.3
`TournamentSafeMode` are removed automatically.

## Log

`Documents\Mount and Blade II Bannerlord\Configs\RTSCamera.CoopCompat.log`, plus a boot line in `rgl_log`:

```
RTSCamera.CoopCompat <version> loaded; patches resolved=N skipped=[...]
```

No such line means the module is not enabled in the launcher.

## Install

Copy the `RTSCamera.CoopCompat` folder into your client's Bannerlord `Modules\` folder and enable
**RTSCamera Coop Compat** in the launcher (load after RTS Camera and RTS Camera Command System).
No server install or restart required.

## Uninstall

Delete the folder. Nothing is written to saves.

## Build

The project targets `net472` and compiles against Bannerlord's reference assemblies.

```bash
dotnet build RTSCamera.CoopCompat.csproj -c Release \
  -p:BlRefDir=/path/to/x_core/ref/net472
```

`BlRefDir` must contain `TaleWorlds.MountAndBlade.dll`, `TaleWorlds.Core.dll` and `TaleWorlds.Library.dll`
(net472 reference assemblies). Output lands in `Modules/RTSCamera.CoopCompat/bin/Win64_Shipping_Client/`.

Harmony is referenced from the game's own copies (Coop and RTSCamera both ship 2.4.2) and is never redistributed.

## Changelog

- **v0.2.5** — fixes the crash after winning a tournament round (`0xE0434352`, TargetInvocationException):
  Coop clears the arena between rounds by removing agents instantly, and RTS Camera then reset the outline on
  an agent whose 3D model was already gone. The outline reset is now skipped for agents removed that way.
  See `docs/crash-2026-11-24-analysis.md`.
- **v0.2.4** — removes "tournament safe mode" (v0.2.2/v0.2.3 kept RTS Camera's mission logic out of co-op
  tournaments and arenas, which took RTS Camera's UI away and broke more than it fixed). RTS Camera now runs in
  tournaments and arenas exactly as in any other mission. Adds the boot line, `GuardFinalizedControlModeView`
  (NRE in `HandleClosingHold` when a tournament ends) and `QuietUiEquipmentLog`.
- **v0.2.3** — fixes the hard crash on loading an arena / practice fight / tournament, and the folded or
  sideways character dolls: patches are now applied once the main menu is up, not while modules are still
  loading (`PlayerControlAgent` patching too early broke the ~220 built-in animation shortcuts for the session).
  Adds an animation-shortcut repair pass at the main menu and at mission start.
- **v0.2.2** — targets the crash on entering any co-op tournament; skips RTSCameraLogic-dependent patches in
  missions with no `RTSCameraLogic`.
- **v0.2.1** — fixes "can't retreat / enemies nearby" after winning a co-op battle (`TryExit` prefix returned
  false without setting its result, so vanilla `BattleEndLogic.TryExit` was skipped); stops forced RTSCamera
  settings leaking to disk and to single-player.
- **v0.1.2** — fixes the launcher CAUTION dialog (`depends on Coop (i-1.-1.-1.-1)`).

## Notes

`docs/upstream-coop-hero-init-order.md` records a Coop 0.1.8 defect (Hero hit points synced before the Hero's
`CharacterObject` exists) that this module does **not** patch — reported upstream.
