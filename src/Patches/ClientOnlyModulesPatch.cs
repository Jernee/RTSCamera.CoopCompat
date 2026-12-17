using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Lets a client use RTS Camera / RTS Camera Command System on a dedicated server that does not have them
    /// staged, without weakening Coop's module check for anything else.
    ///
    /// Coop compares module lists in both directions: every client module the server does not run is refused with
    /// "Server does not support module 'RTS Camera' (RTSCamera)." That check exists so a client cannot join with
    /// gameplay code the server is not simulating. RTS Camera and its command system are camera/UI mods that run
    /// on whichever peer is rendering the battle, and a dedicated server never enters a mission at all, so the
    /// server lists them only to make the handshake pass. Keeping the folders on the server therefore costs a
    /// re-stage + restart on every RTS Camera update and buys nothing.
    ///
    /// This guard sits in front of Coop's refusal handler and ignores a denial whose ONLY complaint is one of
    /// those modules, then performs the same continuation Coop runs when the server accepts
    /// (send NetworkClientValidate with the controller id). Any other line in the reason - a real module, a
    /// version mismatch, a build mismatch, a kingdom decision type mismatch, DLC - still rejects exactly as before,
    /// and so does a denial that mixes an RTS line with another complaint.
    ///
    /// Two things make that safe rather than hopeful:
    ///  - the module id is parsed out of each line and compared exactly, so an add-on whose name merely contains
    ///    "RTS Camera" (e.g. id RTSCameraFormationPlus) is still refused;
    ///  - Coop's reason string is one complaint per line (ModuleValidator accumulates every mismatch and joins them
    ///    with Environment.NewLine, and ResolveCharacterState appends the kingdom decision error the same way), so
    ///    "only" is a line test rather than a substring test.
    ///
    /// It also disables itself when the loaded Coop build is not the 0.1.9 the continuation was verified against.
    /// Turn it off entirely with AllowClientOnlyRtsModules=false in RTSCamera.CoopCompat.xml.
    /// </summary>
    internal static class ClientOnlyModulesPatch
    {
        private static readonly HashSet<string> ClientOnlyModuleIds =
            new HashSet<string>(StringComparer.Ordinal) { "RTSCamera", "RTSCamera.CommandSystem" };

        // ModuleValidator: errors.Add($"Server does not support module {Describe(module)}."); and Describe() is
        // either 'id' or 'Display Name' (id) - the id only appears in the parenthesised tail when the two differ.
        // Anchored end to end, so a concatenated sentence cannot match.
        private static readonly Regex DenialLine = new Regex(
            @"^Server does not support module '(?<label>[^']*)'(?: \((?<id>[^()]*)\))?\.$",
            RegexOptions.CultureInvariant);

        // One continuation per join attempt. Coop keeps a ValidateModuleState per connection, so a repeated answer
        // for the same instance must not send NetworkClientValidate a second time.
        private static readonly ConditionalWeakTable<object, object> Continued =
            new ConditionalWeakTable<object, object>();

        private static bool _loggedBypass;

        /// <summary>
        /// Front of Coop.Core.Client.States.ValidateModuleState.RejectModuleValidation(string). Returning false
        /// skips Publish(SendInformationMessage) + Logic.Disconnect(), so the join carries on. The parameter is
        /// bound by position (__0) rather than by name, so a renamed parameter cannot silently disable the guard.
        /// </summary>
        public static bool Prefix_RejectModuleValidation(object __instance, string __0)
        {
            if (!Settings.AllowClientOnlyRtsModules) return true;

            try
            {
                if (!IsOnlyClientOnlyModuleDenial(__0)) return true;

                if (Continued.TryGetValue(__instance, out _))
                {
                    Log.Once("bypass-repeat", "Coop asked to refuse the join again after the RTS Camera bypass was " +
                                              "already applied; ignoring the repeat");
                    return false;
                }
                Continued.Add(__instance, null);

                Log.Info("Server does not list " + string.Join("/", ClientOnlyModuleIds) +
                         " but they are client-side only; continuing the join instead of rejecting. Server said: " +
                         Flatten(__0));

                ContinueJoin(__instance);
                return false;
            }
            catch (Exception e)
            {
                // Never leave the client half-way through a handshake: fall back to Coop's refusal.
                Log.Warn("Bypassing the RTS Camera module denial failed, letting Coop reject the join: " + Describe(e));
                return true;
            }
        }

        /// <summary>
        /// True only when every non-empty line of the reason is "Server does not support module ..." for one of
        /// <see cref="ClientOnlyModuleIds"/>. A "Wrong version of module ..." line is deliberately not matched:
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

                if (!IsClientOnlyDenialLine(line)) return false; // anything else is a refusal Coop should deliver
                anyClientOnlyLine = true;
            }

            return anyClientOnlyLine;
        }

        private static bool IsClientOnlyDenialLine(string line)
        {
            var match = DenialLine.Match(line);
            if (!match.Success) return false;

            // "Display Name (id)" names the module by id; the bare form is used when the display name and the id
            // are the same, so the label is then the id. Coop compares ids ordinally, and so do we.
            string moduleId = match.Groups["id"].Success ? match.Groups["id"].Value : match.Groups["label"].Value;
            return ClientOnlyModuleIds.Contains(moduleId);
        }

        /// <summary>
        /// The accept branch of Handle_NetworkModuleVersionsValidated, which RejectModuleValidation replaced:
        /// network.SendAll(new NetworkClientValidate(controllerIdProvider.ControllerId)). Read out of the shipped
        /// Coop 0.1.9 assembly - that branch is exactly those two calls, with no state transition, timer or flag.
        /// Everything here is reached by name, so a renamed member degrades to a WARN line and Coop's own refusal
        /// rather than a half-finished join.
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

        /// <summary>
        /// True when this process runs the Coop build the continuation was verified against (0.1.9), or when the
        /// version cannot be read at all - in which case the module behaves as 0.2.6 did rather than silently
        /// dropping the feature.
        /// </summary>
        public static bool CoopVersionVerified()
        {
            try
            {
                var version = Refl.Static("Common.ModInformation", "Version") as Version;
                if (version == null) return true;
                return version.Major == 0 && version.Minor == 1 && version.Build == 9;
            }
            catch (Exception e)
            {
                Log.Once("coop-version-probe", "Could not read the Coop version, keeping the join bypass on: " + e.Message);
                return true;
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

        private static string Describe(Exception e)
        {
            var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            return inner.GetType().Name + ": " + inner.Message;
        }
    }
}
