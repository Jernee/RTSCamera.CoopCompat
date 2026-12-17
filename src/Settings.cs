using System;
using System.Collections.Concurrent;
using System.IO;
using System.Xml.Linq;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// Plain XML settings next to the game's other RTSCamera configs, so a user can flip behaviour
    /// without a rebuild. Written with defaults on first run.
    /// </summary>
    internal static class Settings
    {
        // Log.Once is reached from Coop's network/message thread as well as the game thread.
        public static readonly ConcurrentDictionary<string, byte> LoggedOnce =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        public static bool SuppressMenuPause = true;
        public static bool RestrictTroopControlToOwnTroops = true;
        public static bool GuardInstantFadeContour = true;
        public static bool GuardFinalizedControlModeView = true;
        public static bool QuietUiEquipmentLog = true;
        public static bool DeferBattleEndToCoop = true;
        public static bool ForcePartyOnlyOption = true;
        public static bool AllowClientOnlyRtsModules = true;
        public static bool Verbose;

        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "Mount and Blade II Bannerlord", "Configs");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "RTSCamera.CoopCompat.xml");
            }
        }

        public static void Load()
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path))
                {
                    Save();
                    Log.Info("Wrote default settings to " + path);
                    return;
                }

                var doc = XDocument.Load(path);
                var root = doc.Root;
                if (root == null) return;

                SuppressMenuPause = ReadBool(root, "SuppressMenuPause", SuppressMenuPause);
                RestrictTroopControlToOwnTroops = ReadBool(root, "RestrictTroopControlToOwnTroops", RestrictTroopControlToOwnTroops);
                GuardInstantFadeContour = ReadBool(root, "GuardInstantFadeContour", GuardInstantFadeContour);
                GuardFinalizedControlModeView = ReadBool(root, "GuardFinalizedControlModeView", GuardFinalizedControlModeView);
                QuietUiEquipmentLog = ReadBool(root, "QuietUiEquipmentLog", QuietUiEquipmentLog);
                DeferBattleEndToCoop = ReadBool(root, "DeferBattleEndToCoop", DeferBattleEndToCoop);
                ForcePartyOnlyOption = ReadBool(root, "ForcePartyOnlyOption", ForcePartyOnlyOption);
                AllowClientOnlyRtsModules = ReadBool(root, "AllowClientOnlyRtsModules", AllowClientOnlyRtsModules);
                Verbose = ReadBool(root, "Verbose", Verbose);

                Log.Info("Settings loaded: menuPause=" + SuppressMenuPause +
                         " ownTroops=" + RestrictTroopControlToOwnTroops +
                         " guardInstantFade=" + GuardInstantFadeContour +
                         " guardControlMode=" + GuardFinalizedControlModeView +
                         " quietUiEquipmentLog=" + QuietUiEquipmentLog +
                         " deferBattleEnd=" + DeferBattleEndToCoop +
                         " forcePartyOnly=" + ForcePartyOnlyOption +
                         " allowClientOnlyRtsModules=" + AllowClientOnlyRtsModules +
                         " verbose=" + Verbose);

                // Keys from older versions that no longer exist (v0.2.0 watchdog, v0.2.3 TournamentSafeMode), and keys
                // this version added: rewrite the file so it always matches what the module actually reads.
                bool obsolete = root.Element("PreventStuckBattleEnd") != null ||
                                root.Element("BattleEndGraceSeconds") != null ||
                                root.Element("TournamentSafeMode") != null;
                bool missing = root.Element("GuardInstantFadeContour") == null ||
                               root.Element("GuardFinalizedControlModeView") == null ||
                               root.Element("QuietUiEquipmentLog") == null ||
                               root.Element("AllowClientOnlyRtsModules") == null;
                if (obsolete || missing)
                {
                    Save();
                    Log.Info("Rewrote " + path + " for this version (obsolete keys removed, new keys added)");
                }
            }
            catch (Exception e)
            {
                Log.Error("Settings.Load failed, using defaults: " + e);
            }
        }

        public static void Save()
        {
            try
            {
                var doc = new XDocument(
                    new XElement("CoopCompat",
                        new XComment(" RTSCamera x Bannerlord Coop compatibility. Edit while the game is closed. "),
                        new XElement("SuppressMenuPause", SuppressMenuPause),
                        new XElement("RestrictTroopControlToOwnTroops", RestrictTroopControlToOwnTroops),
                        new XComment(" Fixes the tournament round-win crash: skip RTS Camera's outline reset on agents Coop removes with an instant fade (their visuals are already gone). "),
                        new XElement("GuardInstantFadeContour", GuardInstantFadeContour),
                        new XComment(" Skip vanilla MainAgentControlModeView.OnAgentRemoved once the view is finalized (fixes the HandleClosingHold NRE when Coop clears tournament agents). "),
                        new XElement("GuardFinalizedControlModeView", GuardFinalizedControlModeView),
                        new XComment(" Stop Coop logging character-preview Equipment (tournament bracket, tableaus) as ERR with a stack trace. "),
                        new XElement("QuietUiEquipmentLog", QuietUiEquipmentLog),
                        new XElement("DeferBattleEndToCoop", DeferBattleEndToCoop),
                        new XElement("ForcePartyOnlyOption", ForcePartyOnlyOption),
                        new XComment(" Ignore Coop's join refusal when its only complaint is that the server does not list RTS Camera / RTS Camera Command System (client-side mods the dedicated server never runs). Set false to restore Coop's stock refusal. "),
                        new XElement("AllowClientOnlyRtsModules", AllowClientOnlyRtsModules),
                        new XElement("Verbose", Verbose)));
                doc.Save(FilePath);
            }
            catch (Exception e)
            {
                Log.Error("Settings.Save failed: " + e.Message);
            }
        }

        private static bool ReadBool(XElement root, string name, bool fallback)
        {
            var el = root.Element(name);
            if (el == null) return fallback;
            return bool.TryParse(el.Value.Trim(), out bool value) ? value : fallback;
        }

        private static int ReadInt(XElement root, string name, int fallback)
        {
            var el = root.Element(name);
            if (el == null) return fallback;
            return int.TryParse(el.Value.Trim(), out int value) && value >= 0 ? value : fallback;
        }
    }
}
