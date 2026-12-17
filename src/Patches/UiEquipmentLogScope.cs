using System;
using System.Collections.Concurrent;
using System.Reflection;

namespace RTSCamera.CoopCompat.Patches
{
    /// <summary>
    /// Coop's LifetimePatches&lt;Equipment&gt;.CreatePrefix logs every Equipment built on a client as ERR, with a full
    /// Environment.StackTrace for each new call site, and pays a StackTrace walk (CallSiteLogLimiter.GetCallSite)
    /// on every later hit. Character previews build throwaway Equipment by design: tournament bracket rows
    /// (TournamentParticipantVM -> CharacterViewModel), CharacterTableau and its texture provider, and Coop's own
    /// CoopTournamentVM.BindCanonicalParticipant. On a client CreatePrefix only logs (it publishes nothing), so
    /// skipping it there changes no game state.
    ///
    /// Coop already has the switch for this: <c>GameInterface.Registry.Auto.TransientEquipmentSyncScope</c>
    /// (public, [ThreadStatic] depth). CreatePrefix returns before logging while it is active, and Coop opens it
    /// itself around the education screen and banner bearers with the same prefix + finalizer shape used here.
    /// Only the listed UI types are wrapped; Equipment created anywhere else (world objects) still logs.
    ///
    /// Clients only: on the server CreatePrefix publishes InstanceCreated, which must keep happening.
    /// </summary>
    internal static class UiEquipmentLogScope
    {
        private static Type _scopeType;
        private static PropertyInfo _isClient;
        // UI view models are built on the game thread, but keep this race-free anyway: a wrapped method can be
        // reached from a tableau/background path, and a corrupted HashSet throws inside a Harmony patch.
        private static readonly ConcurrentDictionary<string, byte> SeenSites =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        /// <summary>True once Coop's scope type and ModInformation.IsClient resolve. Cheap after the first hit.</summary>
        public static bool ScopeLoaded => _scopeType != null;

        public static bool ClientFlagLoaded => _isClient != null;

        public static bool Available
        {
            get
            {
                if (_scopeType != null && _isClient != null) return true;
                // Coop may load after us; the pending pass retries this lookup.
                _scopeType = Refl.T("GameInterface.Registry.Auto.TransientEquipmentSyncScope");
                _isClient = Refl.T("Common.ModInformation")?.GetProperty("IsClient",
                    BindingFlags.Public | BindingFlags.Static);
                return _scopeType != null && _isClient != null;
            }
        }

        private static bool IsClient()
        {
            return _isClient != null && _isClient.GetValue(null) is bool b && b;
        }

        public static void Prefix_Enter(MethodBase __originalMethod, out IDisposable __state)
        {
            __state = null;
            try
            {
                if (_scopeType == null || !IsClient()) return;
                __state = Activator.CreateInstance(_scopeType) as IDisposable;

                string site = __originalMethod?.DeclaringType?.Name + "." + __originalMethod?.Name;
                if (SeenSites.TryAdd(site, 0))
                    Log.Info("[DBG] Coop Equipment-creation ERR suppressed for UI call site " + site +
                             " (TransientEquipmentSyncScope)");
            }
            catch (Exception e)
            {
                Log.Once("ui-equip-scope-err", "Opening TransientEquipmentSyncScope failed: " + e.Message);
            }
        }

        public static Exception Finalizer_Exit(Exception __exception, IDisposable __state)
        {
            try
            {
                __state?.Dispose();
            }
            catch (Exception e)
            {
                Log.Once("ui-equip-scope-dispose-err", "Closing TransientEquipmentSyncScope failed: " + e.Message);
            }
            return __exception; // never swallow: rethrow whatever the wrapped method threw
        }
    }
}
