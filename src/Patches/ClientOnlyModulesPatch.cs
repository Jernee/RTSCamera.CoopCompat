using System;
using System.Linq;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Lets a client use RTS Camera / RTS Camera Command System on a dedicated server that does not have them
    /// staged, without weakening Coop's module check for anything else.
    ///
    /// Coop compares module lists in both directions: every client module the server does not run is refused with
    /// "Server does not support module 'RTS Camera' (RTSCamera)." The check exists so a client cannot join with
    /// gameplay code the server is not simulating. RTS Camera and its command system do not qualify: the dedicated
    /// server never enters a mission, so it runs none of their code, and the orders RTS Command issues travel
    /// through Coop's own command pipeline to the server's PlayerOrderController. Requiring the folders on the
    /// server therefore only costs a re-stage + restart on every RTS Camera update.
    ///
    /// This guard sits in front of Coop's refusal handler and ignores a denial whose ONLY complaint is one of
    /// those modules, then performs the same continuation Coop runs when the server accepts
    /// (send NetworkClientValidate with the controller id). Any other line in the reason - a real module, a
    /// version mismatch, a build mismatch, DLC - still rejects exactly as before, and so does a denial that mixes
    /// an RTS line with another complaint.
    ///
    /// Turn it off with AllowClientOnlyRtsModules=false in RTSCamera.CoopCompat.xml to get Coop's stock refusal
    /// back (needed only if the server is running a Coop build where a client-only module really does matter).
    /// </summary>
    internal static class ClientOnlyModulesPatch
    {
        // Ids as they appear in the server's refusal line. "RTSCamera" is a prefix of the command system's id, so
        // the first entry alone would match both; both are listed to keep the intent readable.
        private static readonly string[] ClientOnlyModuleIds = { "RTSCamera", "RTSCamera.CommandSystem" };

        // ModuleValidator: $"Server does not support module {Describe(module)}."
        private const string DenialPrefix = "Server does not support module";

        private static bool _loggedBypass;

        /// <summary>
        /// Front of Coop.Core.Client.States.ValidateModuleState.RejectModuleValidation(string reason). Returning
        /// false skips Publish(SendInformationMessage) + Logic.Disconnect(), so the join carries on.
        /// </summary>
        public static bool Prefix_RejectModuleValidation(object __instance, string reason)
        {
            if (!Settings.AllowClientOnlyRtsModules) return true;

            try
            {
                if (!IsOnlyClientOnlyModuleDenial(reason)) return true;

                Log.Info("Server does not list " + string.Join("/", ClientOnlyModuleIds) +
                         " but they are client-side only; continuing the join instead of rejecting. Server said: " +
                         Flatten(reason));

                ContinueJoin(__instance);
                return false;
            }
            catch (Exception e)
            {
                // Never leave the client half-way through a handshake: fall back to Coop's refusal.
                Log.Warn("Bypassing the RTS Camera module denial failed, letting Coop reject the join: " + e.Message);
                return true;
            }
        }

        /// <summary>
        /// True only when every non-empty line of the reason is "Server does not support module ...RTSCamera..."
        /// and there is at least one such line. A "Wrong version of module ..." line is deliberately not matched:
        /// that means the server does have the module and the handshake is doing real work.
        /// </summary>
        private static bool IsOnlyClientOnlyModuleDenial(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;

            bool anyClientOnlyLine = false;
            foreach (var raw in reason.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith(DenialPrefix, StringComparison.Ordinal) && MentionsClientOnlyModule(line))
                {
                    anyClientOnlyLine = true;
                    continue;
                }

                return false; // anything else is a refusal Coop should deliver
            }

            return anyClientOnlyLine;
        }

        private static bool MentionsClientOnlyModule(string line)
        {
            return ClientOnlyModuleIds.Any(id => line.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// The accept path of Handle_NetworkModuleVersionsValidated, which RejectModuleValidation replaced:
        /// network.SendAll(new NetworkClientValidate(controllerIdProvider.ControllerId)). Everything is reached by
        /// name so a renamed member degrades to a WARN line and Coop's own refusal, not a broken join.
        /// </summary>
        private static void ContinueJoin(object state)
        {
            if (state == null) throw new InvalidOperationException("no ValidateModuleState instance");

            var network = Refl.Get(state, "network");
            if (network == null) throw new InvalidOperationException("ValidateModuleState.network not found");

            var provider = Refl.Get(state, "controllerIdProvider");
            if (provider == null) throw new InvalidOperationException("ValidateModuleState.controllerIdProvider not found");

            string controllerId = Refl.Get(provider, "ControllerId") as string;
            if (string.IsNullOrEmpty(controllerId)) throw new InvalidOperationException("controller id is empty");

            var messageType = Refl.T("Coop.Core.Server.Connections.Messages.NetworkClientValidate");
            if (messageType == null) throw new InvalidOperationException("NetworkClientValidate type is not loaded");

            var message = Activator.CreateInstance(messageType, controllerId);
            if (message == null) throw new InvalidOperationException("could not build NetworkClientValidate");

            var sendAll = Refl.M("Common.Network.INetwork", "SendAll", Refl.T("Common.Messaging.IMessage"));
            if (sendAll == null) throw new InvalidOperationException("INetwork.SendAll(IMessage) not found");

            sendAll.Invoke(network, new[] { message });

            if (!_loggedBypass)
            {
                _loggedBypass = true;
                Log.Info("Join continued without server-side " + string.Join("/", ClientOnlyModuleIds) +
                         " (controller " + controllerId + ")");
            }
        }

        private static string Flatten(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return "";
            var lines = reason.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                              .Select(l => l.Trim())
                              .Where(l => l.Length > 0);
            return string.Join(" | ", lines);
        }
    }
}
