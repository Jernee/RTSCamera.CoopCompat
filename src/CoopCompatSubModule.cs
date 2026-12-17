using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RTSCamera.CoopCompat.Patches;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// Entry point. Targets are resolved by name at runtime and every one is optional: a member renamed by a
    /// future RTSCamera or Coop build produces a WARN line in the log instead of preventing the module from
    /// loading.
    /// </summary>
    public class CoopCompatSubModule : MBSubModuleBase
    {
        public const string HarmonyId = "RTSCamera.CoopCompat";
        public const string Version = "0.2.7";

        private static Harmony _harmony;
        private static readonly HashSet<string> Applied = new HashSet<string>();
        private static readonly List<Action> Pending = new List<Action>();

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();

            Settings.Load();
            Log.Info("RTSCamera.CoopCompat loading (module version " + Version + ", targets Coop 0.1.9, RTS Camera/Command System v5.5.5)");

            _harmony = new Harmony(HarmonyId);
            // Do NOT patch here. Harmony compiles each target, and Utility.PlayerControlAgent reads
            // ActionIndexCache.act_none: compiling it during module load initialises all ~220 animation shortcuts
            // while the engine's action table is still empty, so every one becomes -1 for the whole session
            // (arena audience CTD in PrefetchAnimationClip, folded character dolls). Patch once the main menu is up.
        }

        private static bool _patched;

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            if (_patched) return;
            _patched = true;

            // Heal first in case another mod already triggered the early initialisation.
            ActionShortcutRepair.CheckAndRepair("main menu");
            ApplyAll();
        }

        public override void OnGameInitializationFinished(Game game)
        {
            base.OnGameInitializationFinished(game);
            // A session that ended while the player sat on the menu never reached a mission, so this is the only
            // place the forced RTSCamera config gets put back before single-player reads it.
            CoopSession.RestoreConfigIfSessionEnded();
            RetryPending();
        }

        public override void OnMissionBehaviorInitialize(Mission mission)
        {
            base.OnMissionBehaviorInitialize(mission);
            if (ActionShortcutRepair.LooksBroken()) ActionShortcutRepair.CheckAndRepair("mission start");
            MissionStartPatch.Reset();
            RetryPending();
            CoopSession.RestoreConfigIfSessionEnded();
            BattleEndPatch.ClearStaleCommandMode();
        }

        private static void ApplyAll()
        {
            // 0. Join handshake: RTS Camera / Command System are client-side only, so a denial whose only complaint
            //    is that the server does not list them is ignored and the join continues (server-config.json no
            //    longer has to carry them). Any other denial is untouched.
            if (Settings.AllowClientOnlyRtsModules)
            {
                // The continuation this patch performs is Coop-version specific: it is a hand-copy of
                // ValidateModuleState's accept branch, read out of the shipped 0.1.9 assembly. On any other Coop
                // build a changed accept branch would leave a half-joined client instead of a clean refusal, so
                // the patch only goes in for the build it was verified against.
                if (ClientOnlyModulesPatch.CoopVersionVerified())
                    Want("join.clientOnlyModules", "/Coop.Core.Client.States.ValidateModuleState",
                        "RejectModuleValidation", 1,
                        prefix: Named(typeof(ClientOnlyModulesPatch), "Prefix_RejectModuleValidation"));
                else
                    Log.Warn("join.clientOnlyModules not applied: the join bypass is verified for Coop 0.1.9 only " +
                             "and this is a different Coop build. Update the module, or set " +
                             "AllowClientOnlyRtsModules=false to silence this.");
            }

            // 1. RTS options menu: keep the menu, drop the mission-wide pause.
            Want("menu.pause", "/MissionSharedLibrary.View.MissionMenuViewBase",
                "PauseGame", 0,
                prefix: Named(typeof(MenuPausePatch), "Prefix_PauseGame"));

            // 1b. In-battle speed/cheat toggles inside RTSCamera: block client-local mission pause,
            //     slow-motion, fast-forward, team-swap, and disable-death in co-op.
            //     (Map-screen time controls are handled by Coop's allowClientTimeControls and remain untouched.)
            Want("mission.togglePause", "/RTSCamera.Logic.SubLogic.MissionSpeedLogic",
                "TogglePause", 0,
                prefix: Named(typeof(MenuPausePatch), "Prefix_BlockInBattleSpeedAndCheats"));
            Want("mission.slowMotion", "/RTSCamera.Logic.SubLogic.MissionSpeedLogic",
                "SetSlowMotionMode", 1,
                prefix: Named(typeof(MenuPausePatch), "Prefix_BlockInBattleSpeedAndCheats"));
            Want("mission.fastForward", "/RTSCamera.Logic.SubLogic.MissionSpeedLogic",
                "SetFastForwardMode", 1,
                prefix: Named(typeof(MenuPausePatch), "Prefix_BlockInBattleSpeedAndCheats"));
            // Patch_Mission.Prefix_UpdateSceneTimeSpeed is itself a Harmony prefix (bool = "run vanilla?"), so it
            // must be skipped with __result = true; a bare "return false" would also skip vanilla's
            // Mission.UpdateSceneTimeSpeed every frame.
            Want("mission.updateTimeSpeed", "/RTSCamera.Patch.Patch_Mission",
                "Prefix_UpdateSceneTimeSpeed", -1,
                prefix: Named(typeof(MenuPausePatch), "Prefix_SkipRtsTimeSpeedPrefix"));
            Want("mission.swapTeam", "/RTSCamera.Logic.SubLogic.SwitchTeamLogic",
                "SwapTeam", 0,
                prefix: Named(typeof(MenuPausePatch), "Prefix_BlockInBattleSpeedAndCheats"));
            Want("mission.disableDeath", "/RTSCamera.Logic.SubLogic.DisableDeathLogic",
                "SetDisableDeath", -1,
                prefix: Named(typeof(MenuPausePatch), "Prefix_BlockInBattleSpeedAndCheats"));

            // 1c. Preserve single-player RTSCameraConfig on disk when closing the L menu in co-op.
            Want("config.serialize", "/RTSCamera.Config.RTSCameraConfig",
                "OnMenuClosed", 0,
                prefix: Named(typeof(MenuPausePatch), "Prefix_SerializeConfig"),
                postfix: Named(typeof(MenuPausePatch), "Postfix_SerializeConfig"));

            // 2. Soldier control: only agents belonging to PartyBase.MainParty / Hero.MainHero
            //    (tournaments included since v0.2.4).
            Want("troop.isInPlayerParty", "/MissionSharedLibrary.Utilities.Utility",
                "IsInPlayerParty", 1,
                prefix: Named(typeof(TroopControlPatch), "Prefix_IsInPlayerParty"));
            Want("troop.forceControl", "/RTSCamera.Logic.SubLogic.ControlTroopLogic",
                "ForceControlAgent", 1,
                prefix: Named(typeof(TroopControlPatch), "Prefix_ForceControlAgent"));
            Want("troop.setToMainAgent", "/RTSCamera.Logic.SubLogic.ControlTroopLogic",
                "SetToMainAgent", 1,
                prefix: Named(typeof(TroopControlPatch), "Prefix_SetToMainAgent"));
            Want("troop.playerControlAgent", "/MissionSharedLibrary.Utilities.Utility",
                "PlayerControlAgent", 1,
                prefix: Named(typeof(TroopControlPatch), "Prefix_PlayerControlAgent"));

            // 3. Battle end & rewards: let vanilla BattleEndLogic.TryExit decide in co-op (RTSCamera's
            //    CommandMode override is skipped with __result = true, i.e. "run vanilla"), block the
            //    single-player CommandBattle menu entry, and skip client-side Scouting/Tactics AddSkillXp.
            Want("battleEnd.rtsOverride", "/RTSCamera.Patch.Patch_BattleEndLogic",
                "Prefix_TryExit", -1,
                prefix: Named(typeof(BattleEndPatch), "Prefix_Prefix_TryExit"));
            Want("battleEnd.commandBattle", "/RTSCamera.CampaignGame.Behavior.CommandBattleBehavior",
                "StartCommandBattle", 2,
                prefix: Named(typeof(BattleEndPatch), "Prefix_BlockCommandBattleInCoop"));
            Want("battleEnd.scoutingXp", "/RTSCamera.Logic.SubLogic.CampaignSkillLogic",
                "GiveXpForScouting", 1,
                prefix: Named(typeof(BattleEndPatch), "Prefix_SkipClientSkillXpInCoop"));
            Want("battleEnd.tacticsXp", "/RTSCamera.Logic.SubLogic.CampaignSkillLogic",
                "GiveXpForTactics", 1,
                prefix: Named(typeof(BattleEndPatch), "Prefix_SkipClientSkillXpInCoop"));
            // 4. Battle end diagnostics on the real BattleEndLogic.TryExit.
            Want("battleEnd.diag", "/TaleWorlds.MountAndBlade.BattleEndLogic",
                "TryExit", -1,
                postfix: Named(typeof(BattleEndPatch), "Postfix_TryExit"));

            // 5. RTSCamera's always-on UI patches dereference RTSCameraLogic.Instance without a null check. This module
            //    no longer keeps RTSCameraLogic out of any mission (v0.2.4 removed TournamentSafeMode), so these guards
            //    are no-ops whenever RTS Camera is running; they only stop an NRE in a mission RTS Camera itself skips.
            Want("noRtsLogic.hitMarker", "/RTSCamera.Patch.Patch_CrosshairVM",
                "Prefix_ShowHitMarker", 0,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noRtsLogic.reloadProperties", "/RTSCamera.Patch.Patch_CrosshairVM",
                "Postfix_SetReloadProperties", 1,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_SkipWhenNoRtsLogic"));
            Want("noRtsLogic.arrowProperties", "/RTSCamera.Patch.Patch_CrosshairVM",
                "Prefix_SetArrowProperties", 1,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noRtsLogic.crosshairVisible", "/RTSCamera.Patch.Patch_MissionGauntletCrosshair",
                "Prefix_GetShouldCrosshairBeVisible", 1,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noRtsLogic.equipDrop", "/RTSCamera.Patch.Patch_MissionGauntletMainAgentEquipDropView",
                "Prefix_IsMainAgentAvailable", 1,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noRtsLogic.equipController", "/RTSCamera.Patch.Patch_MissionGauntletMainAgentEquipmentControllerView",
                "Prefix_IsMainAgentAvailable", 1,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noRtsLogic.formationMarkers", "/RTSCamera.Patch.Patch_MissionFormationMarkerVM",
                "Prefix_RefreshFormationMarkers", 4,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_RunVanillaWhenNoRtsLogic"));
            Want("noCmdLogic.orderTroopPlacer", "/RTSCamera.CommandSystem.Patch.Patch_OrderTroopPlacer",
                "Postfix_OnMissionTick", 2,
                prefix: Named(typeof(MissingRtsLogicGuard), "Prefix_SkipWhenNoCommandSystemLogic"));

            // 6. Vanilla MissionGauntletMainAgentControlModeView.OnAgentRemoved -> HandleClosingHold dereferences
            //    MissionView.MissionScreen, which MissionScreen.OnEndMission sets to null (UnregisterView). Coop's
            //    TournamentMatchLifecycle.ClearNativeAgents fades agents out after that, so the call NREs and Coop's
            //    cleanup lambda stops half-way. Skip the call only when the view is already finalized.
            if (Settings.GuardFinalizedControlModeView)
                Want("controlMode.onAgentRemoved",
                    "/TaleWorlds.MountAndBlade.GauntletUI.Mission.MissionGauntletMainAgentControlModeView",
                    "OnAgentRemoved", 4,
                    prefix: Named(typeof(ControlModeViewGuard), "Prefix_OnAgentRemoved"));

            // 6b. THE round-win crash (from the dump): Coop's Agent.FadeOut(hideInstantly: true) -> OnAgentRemoved ->
            //     RTSCameraComponent.ClearContourColor -> MBAgentVisuals.SetContourColor on torn-down visuals = native
            //     AccessViolation, uncatchable. Skip the outline reset while an instant fade is on the stack.
            if (Settings.GuardInstantFadeContour)
            {
                Want("instantFade.fadeOut", "/TaleWorlds.MountAndBlade.Agent", "FadeOut", 2,
                    prefix: Named(typeof(InstantFadeContourGuard), "Prefix_FadeOut"),
                    finalizer: Named(typeof(InstantFadeContourGuard), "Finalizer_FadeOut"));
                Want("instantFade.clearContour", "/RTSCameraAgentComponent.RTSCameraComponent", "ClearContourColor", 0,
                    prefix: Named(typeof(InstantFadeContourGuard), "Prefix_ClearContourColor"));
            }

            // 7. Coop logs every client-side Equipment construction as ERR with a full stack trace. Character
            //    previews in UI (tournament bracket, tableaus) build throwaway Equipment by design; run those inside
            //    Coop's own TransientEquipmentSyncScope, as Coop already does for the education screen.
            if (Settings.QuietUiEquipmentLog)
            {
                WantAll("uiEquipment.characterVM", "/TaleWorlds.Core.ViewModelCollection.CharacterViewModel",
                    ".ctor", "FillFrom", "SetEquipment");
                WantAll("uiEquipment.participantVM", "/SandBox.ViewModelCollection.Tournament.TournamentParticipantVM",
                    ".ctor", "Refresh");
                WantAll("uiEquipment.tableau", "/TaleWorlds.MountAndBlade.View.Tableaus.CharacterTableau",
                    ".ctor", "SetEquipmentCode", "RefreshCharacterTableau", "UpdateMount");
                WantAll("uiEquipment.tableauProvider",
                    "/TaleWorlds.MountAndBlade.GauntletUI.TextureProviders.CharacterTableauTextureProvider", ".ctor");
                WantAll("uiEquipment.coopTournamentVM", "/GameInterface.Services.Tournaments.UI.CoopTournamentVM",
                    "BindCanonicalParticipant");
            }

            // 8. Mission start: force a co-op-safe RTSCamera config.
            Want("mission.start.rtsCameraLogic", "/RTSCamera.Logic.RTSCameraLogic",
                "OnBehaviorInitialize", 0,
                postfix: Named(typeof(MissionStartPatch), "Postfix_MissionStart"));

            Want("mission.start.flyCameraView", "/RTSCamera.View.FlyCameraMissionView",
                "OnBehaviorInitialize", 0,
                postfix: Named(typeof(MissionStartPatch), "Postfix_MissionStart"));

            Log.Info("Patch pass done: " + System.Linq.Enumerable.Count(Wanted, w => Applied.Contains(w)) +
                     " targets patched, " +
                     Pending.Count + " pending");
            Banner("main menu");
        }

        /// <summary>
        /// One line that proves the module is active: written to this module's log and to the game's rgl log.
        /// skipped = every wanted label that has not resolved to a target yet.
        /// </summary>
        private static void Banner(string when)
        {
            var skipped = new List<string>();
            foreach (var label in Wanted)
                if (!Applied.Contains(label)) skipped.Add(label);
            int resolved = Wanted.Count - skipped.Count;

            string line = "RTSCamera.CoopCompat " + Version + " loaded; patches resolved=" + resolved +
                          " skipped=[" + string.Join(",", skipped) + "] (" + when + ")";
            if (line == _lastBanner) return;
            _lastBanner = line;

            if (skipped.Count == 0) Log.Info(line); else Log.Warn(line);
            try
            {
                TaleWorlds.Library.Debug.Print(line);
            }
            catch
            {
                // rgl logging is a convenience; our own log already has the line
            }
        }

        private static string _lastBanner;
        private static readonly List<string> Wanted = new List<string>();

        private static void RetryPending()
        {
            if (Pending.Count == 0) return;

            var retry = Pending.ToArray();
            Pending.Clear();
            foreach (var action in retry)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Log.Warn("Retry failed: " + e.Message);
                }
            }
            Log.Info("Retry pass: " + Applied.Count + " patched, " + Pending.Count + " still pending");
            Banner("retry");
        }

        private static MethodInfo Named(Type type, string method)
        {
            return type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
        }

        private static void Want(string label, string typeName, string method, int parameterCount,
            MethodInfo prefix = null, MethodInfo postfix = null, MethodInfo finalizer = null)
        {
            if (!Wanted.Contains(label)) Wanted.Add(label);
            // Declared first, assigned below: the body re-queues itself while its target is still missing.
            Action apply = null;
            apply = () =>
            {
                var types = System.Linq.Enumerable.ToList(Refl.AllTypes(typeName.TrimStart('/')));
                if (types.Count == 0)
                {
                    if (!Applied.Contains(label))
                        Warn(label, "type " + typeName + " not loaded yet");
                    return;
                }

                bool anyPatched = false;
                foreach (var rawType in types)
                {
                    var type = rawType;
                    if (type.IsGenericTypeDefinition)
                    {
                        var argType = Refl.T("RTSCamera.Config.RTSCameraConfig");
                        if (argType == null) continue;
                        type = type.MakeGenericType(argType);
                    }

                    string key = label + "@" + type.Assembly.GetName().Name;
                    if (Applied.Contains(key)) continue;

                    MethodInfo target = null;
                    foreach (var candidate in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                              BindingFlags.Instance | BindingFlags.Static))
                    {
                        if (candidate.Name != method) continue;
                        if (parameterCount >= 0 && candidate.GetParameters().Length != parameterCount) continue;
                        target = candidate;
                        break;
                    }

                    if (target == null)
                    {
                        Warn(key, typeName + "." + method + "(" + parameterCount + ") not found");
                        continue;
                    }

                    // Only a Harmony call that actually landed counts: a failed patch stays in `skipped` so the
                    // banner cannot report a target as resolved when it is not.
                    if (Apply(key, target, prefix, postfix, finalizer)) anyPatched = true;
                }

                if (anyPatched) Applied.Add(label);

                // Still missing (its assembly, or a sibling copy of the type, has not loaded yet): stay queued so
                // the later passes retry. Once applied, drop out of Pending for good.
                if (!Applied.Contains(label) && !Pending.Contains(apply)) Pending.Add(apply);
            };

            apply();
            // OnGameInitializationFinished / OnMissionBehaviorInitialize run the queue, so a type that only loads
            // with the first mission (e.g. a sibling assembly's copy) is still picked up.
            if (!Applied.Contains(label) && !Pending.Contains(apply)) Pending.Add(apply);
        }

        /// <summary>
        /// Wraps every overload of the named methods (".ctor" = constructors) of a type in
        /// UiEquipmentLogScope's prefix/finalizer. Each method name is its own label, so a renamed member shows
        /// up in the banner's skipped list instead of passing silently.
        /// </summary>
        private static void WantAll(string label, string typeName, params string[] methods)
        {
            var prefix = Named(typeof(UiEquipmentLogScope), "Prefix_Enter");
            var finalizer = Named(typeof(UiEquipmentLogScope), "Finalizer_Exit");

            foreach (var method in methods)
            {
                string sub = label + "." + (method == ".ctor" ? "ctor" : method);
                if (!Wanted.Contains(sub)) Wanted.Add(sub);
                string name = method;

                Action apply = null;
                apply = () =>
                {
                    if (Applied.Contains(sub)) return;
                    if (!UiEquipmentLogScope.Available)
                    {
                        Warn(sub, "UiEquipmentLogScope unavailable: TransientEquipmentSyncScope=" +
                                  (UiEquipmentLogScope.ScopeLoaded ? "found" : "missing") + ", Coop " +
                                  "ModInformation.IsClient=" + (UiEquipmentLogScope.ClientFlagLoaded ? "found" : "missing"));
                        return;
                    }

                    var types = System.Linq.Enumerable.ToList(Refl.AllTypes(typeName.TrimStart('/')));
                    if (types.Count == 0)
                    {
                        Warn(sub, "type " + typeName + " not loaded yet");
                        return;
                    }

                    const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                             BindingFlags.Static | BindingFlags.DeclaredOnly;
                    int patched = 0;
                    foreach (var type in types)
                    {
                        var targets = new List<MethodBase>();
                        if (name == ".ctor")
                            targets.AddRange(type.GetConstructors(all));
                        else
                            foreach (var m in type.GetMethods(all))
                                if (m.Name == name && !m.IsAbstract && !m.ContainsGenericParameters) targets.Add(m);

                        foreach (var target in targets)
                        {
                            try
                            {
                                _harmony.Patch(target, prefix: new HarmonyMethod(prefix),
                                    finalizer: new HarmonyMethod(finalizer));
                                patched++;
                            }
                            catch (Exception e)
                            {
                                Warn(sub, "Harmony patch failed on " + Describe(target) + ": " + e.Message);
                            }
                        }
                    }

                    if (patched == 0)
                    {
                        Warn(sub, typeName + "." + name + " not found");
                        if (!Pending.Contains(apply)) Pending.Add(apply);
                        return;
                    }

                    Applied.Add(sub);
                    Log.Info("Patched " + sub + " -> " + patched + " overload(s) of " + typeName.TrimStart('/') +
                             "." + name);
                };

                apply();
                if (!Applied.Contains(sub) && !Pending.Contains(apply)) Pending.Add(apply);
            }
        }

        private static string Describe(MethodBase m)
        {
            var ps = System.Linq.Enumerable.Select(m.GetParameters(), p => p.ParameterType.Name);
            return m.DeclaringType?.Name + "." + m.Name + "(" + string.Join(",", ps) + ")";
        }

        private static void WantProperty(string label, string typeName, string property,
            MethodInfo prefix = null, MethodInfo postfix = null)
        {
            if (!Wanted.Contains(label)) Wanted.Add(label);
            Action apply = () =>
            {
                if (Applied.Contains(label)) return;

                var type = Refl.T(typeName.TrimStart('/'));
                if (type == null)
                {
                    Warn(label, "type " + typeName + " not loaded yet");
                    return;
                }

                var prop = type.GetProperty(property,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                var accessor = prop?.GetGetMethod(true) ?? prop?.GetSetMethod(true);
                if (accessor == null)
                {
                    Warn(label, typeName + "." + property + " has no accessor to patch");
                    return;
                }

                Apply(label, accessor, prefix, postfix);
            };

            apply();
            if (!Applied.Contains(label)) Pending.Add(apply);
        }

        private static bool Apply(string label, MethodInfo target, MethodInfo prefix, MethodInfo postfix,
            MethodInfo finalizer = null)
        {
            try
            {
                _harmony.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(postfix),
                    finalizer: finalizer == null ? null : new HarmonyMethod(finalizer));

                Applied.Add(label);
                Log.Info("Patched " + label + " -> " + target.DeclaringType?.Name + "." + target.Name);
                return true;
            }
            catch (Exception e)
            {
                Warn(label, "Harmony patch failed: " + e.Message);
                return false;
            }
        }

        private static void Warn(string label, string message)
        {
            Log.Warn("[" + label + "] " + message);
        }
    }
}
