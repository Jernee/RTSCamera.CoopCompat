using System;
using System.Collections.Generic;
using System.Reflection;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// Answers three questions the rest of the module needs:
    ///  - is a Coop session actually live right now (not just the module enabled),
    ///  - is this mission a co-op mission / co-op tournament,
    ///  - does this peer's own party own that agent.
    ///
    /// Session probing goes through GameInterface.ContainerProvider.TryGetContainer. ContainerProvider.Alive
    /// is a trap in Coop (an inline static initialiser that ran while the field was still null, so it is
    /// permanently false), and ModInformation.IsServer/IsClient are sticky across sessions, so neither is used.
    /// </summary>
    internal static class CoopSession
    {
        private static readonly TimeSpan CacheFor = TimeSpan.FromMilliseconds(500);

        private static bool _cachedLive;
        private static DateTime _cachedAt = DateTime.MinValue;


        // The player's own RTSCameraConfig values from before the first co-op override, kept for the whole co-op
        // session (NOT per mission: re-snapshotting in mission 2 would capture mission 1's forced values as the
        // "originals" and write them to disk). Restored around disk serialization and when the session ends.
        private static readonly Dictionary<string, object> SavedConfigValues = new Dictionary<string, object>();

        public static object Mission
            => Refl.Static("TaleWorlds.MountAndBlade.Mission", "Current");

        public static bool IsLive
        {
            get
            {
                var now = DateTime.UtcNow;
                if (now - _cachedAt < CacheFor) return _cachedLive;

                bool live;
                try
                {
                    live = ProbeContainer();
                }
                catch (Exception e)
                {
                    Log.Once("probe-fail", "Coop probe failed: " + e.Message);
                    live = false;
                }

                if (live != _cachedLive)
                    Log.Info("Coop session " + (live ? "detected" : "ended"));

                _cachedLive = live;
                _cachedAt = now;
                return live;
            }
        }

        private static bool ProbeContainer()
        {
            var provider = Refl.T("GameInterface.ContainerProvider");
            if (provider == null) return false;

            var tryGet = provider.GetMethod("TryGetContainer",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.NonPublic);
            if (tryGet == null) return false;

            var args = new object[] { null };
            // Deliberately not stored: holding Coop's ILifetimeScope strongly would keep a disposed container
            // alive after the session ends. Only liveness matters here.
            bool ok = (bool)tryGet.Invoke(null, args);
            return ok && args[0] != null;
        }

        /// <summary>Missions.CoopMissionController marks the mission as co-op (battles, towns, tournaments).</summary>
        public static bool IsCoopMission(object mission = null)
        {
            mission = mission ?? Mission;
            if (mission == null || !IsLive) return false;

            var controllerType = Refl.T("Missions.CoopMissionController");
            foreach (var behavior in MissionHelpers.Behaviors(mission))
            {
                if (controllerType != null && controllerType.IsInstanceOfType(behavior)) return true;
                var name = behavior.GetType().Name;
                if (name == "CoopMissionController" || name.EndsWith("CoopMissionController", StringComparison.Ordinal) ||
                    name == "CoopBattleController" || name == "CoopTournamentController")
                    return true;
            }
            return false;
        }

        /// <summary>
        /// True inside a co-op tournament mission, even while CoopTournamentController has switched
        /// Mission.Mode to Battle during a live match.
        /// </summary>
        // Per-mission memo: this is asked once per candidate agent from the troop-control hot path, and the
        // answer cannot change inside a mission (Coop flips Mission.Mode between rounds, but its tournament
        // behaviors stay for the whole mission).
        private static WeakReference _tournamentMission = new WeakReference(null);
        private static bool _tournamentCached;

        public static bool InTournament(object mission = null)
        {
            mission = mission ?? Mission;
            if (mission == null) return false;
            if (ReferenceEquals(mission, _tournamentMission.Target)) return _tournamentCached;

            bool result = ComputeInTournament(mission);
            _tournamentMission = new WeakReference(mission);
            _tournamentCached = result;
            return result;
        }

        private static bool ComputeInTournament(object mission)
        {
            var mode = Refl.Get(mission, "Mode")?.ToString();
            if (string.Equals(mode, "Tournament", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var behavior in MissionHelpers.Behaviors(mission))
            {
                var name = behavior.GetType().Name;
                if (name == "CoopTournamentController" ||
                    name == "CoopTournamentBehavior" ||
                    name == "CoopTournamentFightMissionController" ||
                    name == "TournamentFightMissionController" ||
                    name == "TournamentBehavior")
                    return true;
            }
            return false;
        }

        public static string MissionMode()
        {
            var mode = Refl.Get(Mission, "Mode");
            return mode?.ToString() ?? "none";
        }

        /// <summary>
        /// True when <paramref name="agent"/> belongs to this peer's own party (PartyBase.MainParty) or is this
        /// peer's own hero (Hero.MainHero).
        ///
        /// IMPORTANT: Do NOT consult INetworkAgentRegistry.IsLocallyControlled(agent) here. On the battle host,
        /// IsLocallyControlled returns true for every AI lord party, militia, and enemy troop that the host
        /// simulates, which would allow the battle host to possess allied/AI troops.
        /// Instead, inspect agent.Origin.Party / BattleCombatant (works for CoopAgentOrigin, PartyAgentOrigin,
        /// PartyGroupAgentOrigin, and SimpleAgentOrigin) and compare to PartyBase.MainParty.
        /// </summary>
        public static bool OwnsAgent(object agent)
        {
            if (agent == null) return false;

            var mission = Mission;
            if (mission == null) return false;

            try
            {
                // Always allow returning to the local player's own hero character.
                var character = Refl.Get(agent, "Character");
                var heroObject = Refl.Get(character, "HeroObject");
                var mainHero = Refl.Static("TaleWorlds.CampaignSystem.Hero", "MainHero");
                if (heroObject != null && mainHero != null && ReferenceEquals(heroObject, mainHero))
                    return true;

                // In a tournament the bracket can seat one of the player's own companions on the opposing side and
                // Coop keeps that companion's party origin, so the party check alone would let a player possess
                // their opponent. Inside a tournament only the player's own hero is controllable.
                if (InTournament(mission)) return false;

                // Resolve the local player's PartyBase.MainParty.
                var mainPartyBase = Refl.Static("TaleWorlds.CampaignSystem.Party.PartyBase", "MainParty");
                if (mainPartyBase == null)
                {
                    var campaign = Refl.Static("TaleWorlds.CampaignSystem.Campaign", "Current");
                    var mainMobileParty = Refl.Get(campaign, "MainParty");
                    mainPartyBase = Refl.Get(mainMobileParty, "Party");
                }
                if (mainPartyBase == null) return false;

                var origin = Refl.Get(agent, "Origin");
                if (origin == null) return false;

                // CoopAgentOrigin, PartyAgentOrigin, PartyGroupAgentOrigin, and SimpleAgentOrigin all expose
                // Party and/or BattleCombatant (which returns PartyBase).
                var agentParty = Refl.Get(origin, "Party")
                              ?? Refl.Get(origin, "BattleCombatant")
                              ?? Refl.Get(origin, "TroopParty");
                if (agentParty == null)
                {
                    var inner = Refl.Get(origin, "InnerOrigin");
                    if (inner != null)
                        agentParty = Refl.Get(inner, "Party") ?? Refl.Get(inner, "BattleCombatant");
                }

                if (agentParty == null)
                {
                    // An origin that resolves to no party at all is the signature of a renamed CoopAgentOrigin
                    // member; every agent would then silently stop being ownable. Say it once, loudly.
                    Log.Once("owns-party-unresolved",
                        "Agent origin " + origin.GetType().FullName + " exposes none of Party / BattleCombatant / " +
                        "TroopParty / InnerOrigin.Party - RTS soldier control will deny these agents");
                    return false;
                }
                if (ReferenceEquals(agentParty, mainPartyBase)) return true;

                var agentPartyId = Refl.Get(agentParty, "Id") as string;
                var mainPartyId = Refl.Get(mainPartyBase, "Id") as string;
                return !string.IsNullOrEmpty(agentPartyId) &&
                       string.Equals(agentPartyId, mainPartyId, StringComparison.Ordinal);
            }
            catch (Exception e)
            {
                Log.Once("owns-party-throw", "Ownership check via party origin threw: " + e.Message);
                return false;
            }
        }

        /// <summary>RTSCamera's own config object (RTSCamera.Config.RTSCameraConfig.Get()).</summary>
        public static object RtsConfig()
        {
            try
            {
                var type = Refl.T("RTSCamera.Config.RTSCameraConfig");
                var get = type?.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                return get?.Invoke(null, null);
            }
            catch (Exception e)
            {
                Log.Once("cfg-throw", "Reading RTSCamera config threw: " + e.Message);
                return null;
            }
        }

        public static void ForceConfig(string member, object value, string why)
        {
            var config = RtsConfig();
            if (config == null) return;
            var current = Refl.Get(config, member);
            if (!SavedConfigValues.ContainsKey(member))
                SavedConfigValues[member] = current;
            if (Equals(current, value)) return;
            if (Refl.TrySet(config, member, value))
                Log.Info("Forced RTSCamera config " + member + " = " + value + " (" + why + ")");
        }

        /// <summary>Restores any config properties overridden for co-op so single-player XML is not dirtied.</summary>
        public static void RestoreSavedConfigValues(out Dictionary<string, object> activeOverrides)
        {
            activeOverrides = null;
            if (SavedConfigValues.Count == 0) return;

            var config = RtsConfig();
            if (config == null) return;

            activeOverrides = new Dictionary<string, object>();
            foreach (var kv in SavedConfigValues)
            {
                activeOverrides[kv.Key] = Refl.Get(config, kv.Key);
                Refl.TrySet(config, kv.Key, kv.Value);
            }
        }

        public static void ReapplyConfigOverrides(Dictionary<string, object> activeOverrides)
        {
            if (activeOverrides == null || activeOverrides.Count == 0) return;
            var config = RtsConfig();
            if (config == null) return;

            foreach (var kv in activeOverrides)
                Refl.TrySet(config, kv.Key, kv.Value);
        }

        /// <summary>
        /// Once no co-op session is live any more, put the player's own config values back in memory so a
        /// single-player game started afterwards does not inherit the co-op overrides.
        /// </summary>
        public static void RestoreConfigIfSessionEnded()
        {
            if (SavedConfigValues.Count == 0 || IsLive) return;

            var config = RtsConfig();
            if (config == null) return;

            foreach (var kv in SavedConfigValues)
                Refl.TrySet(config, kv.Key, kv.Value);
            SavedConfigValues.Clear();
            Log.Info("Co-op session over: restored the player's own RTSCamera config values");
        }

        /// <summary>Called at mission start on every peer; keeps RTSCamera inside the co-op contract.</summary>
        public static void ApplyMissionPolicy()
        {
            var mission = Mission;
            if (!IsLive || mission == null) return;

            if (Settings.ForcePartyOnlyOption)
                ForceConfig("ControlTroopsInPlayerPartyOnly", true, "co-op: own troops only");

            // Never start a co-op mission in slow motion or fast-forward.
            ForceConfig("SlowMotionMode", false, "co-op: no client slow motion");
            ForceConfig("SlowMotionOnRtsView", false, "co-op: no client slow motion");

            Log.Info("Mission policy applied: mode=" + MissionMode() +
                     " inTournament=" + InTournament(mission) +
                     " coopMission=" + IsCoopMission(mission));
        }
    }
}
