using System;
using System.Reflection;
using System.Reflection.Emit;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// Heals TaleWorlds.MountAndBlade.ActionIndexCache's ~220 static animation shortcuts (act_*) when they were
    /// resolved too early.
    ///
    /// ActionIndexCache has no explicit static constructor, so the runtime may run its field initialisers as soon
    /// as any method that reads one of them is JIT-compiled. Each initialiser calls
    /// MBAnimation.GetActionCodeWithName(name). If that happens during module load (Harmony compiling a patched method
    /// is enough), the engine's action table is still empty, every shortcut becomes -1, and stays -1 for the
    /// whole process. Consequences: folded/sideways character dolls, and a native access violation in
    /// TaleWorlds.Native when MissionAudienceHandler.SpawnAudienceAgents calls
    /// MBAnimation.PrefetchAnimationClip(actionSet, act_arena_spectator) (arena practice fights, tournaments).
    ///
    /// Repair: once the action table is populated, re-resolve each shortcut by its field name and write it back.
    /// Only runs when the shortcuts are actually broken and the engine can now resolve them.
    /// </summary>
    internal static class ActionShortcutRepair
    {
        private const string CacheTypeName = "TaleWorlds.MountAndBlade.ActionIndexCache";
        private const string ProbeField = "act_arena_spectator";

        /// <summary>True when the probe shortcut is unresolved (-1). Reading it is safe once the main menu is up.</summary>
        public static bool LooksBroken()
        {
            var type = Refl.T(CacheTypeName);
            var probe = type?.GetField(ProbeField, BindingFlags.Public | BindingFlags.Static);
            if (probe == null) return false;
            return IndexOf(probe.GetValue(null)) == -1;
        }

        public static void CheckAndRepair(string when)
        {
            try
            {
                var type = Refl.T(CacheTypeName);
                if (type == null) return;

                var resolve = type.GetMethod("GetActionCodeWithName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                              ?? Refl.T("TaleWorlds.MountAndBlade.MBAnimation")?.GetMethod("GetActionCodeWithName",
                                  BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null,
                                  new[] { typeof(string) }, null);
                var ctorFromIndex = type.GetConstructor(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(int) }, null);
                if (resolve == null || ctorFromIndex == null)
                {
                    Log.Once("shortcut-repair-missing", "Animation shortcut check skipped: ActionIndexCache API not found");
                    return;
                }

                var fields = type.GetFields(BindingFlags.Public | BindingFlags.Static);
                int total = 0, broken = 0;
                foreach (var f in fields)
                {
                    if (f.FieldType != type || !f.Name.StartsWith("act_", StringComparison.Ordinal)) continue;
                    total++;
                    if (IndexOf(f.GetValue(null)) == -1) broken++;
                }

                // Healthy sessions have only a handful of genuinely missing actions.
                if (total == 0 || broken * 2 < total)
                {
                    if (Settings.Verbose)
                        Log.Info("Animation shortcuts OK at " + when + " (" + broken + "/" + total + " unresolved)");
                    return;
                }

                var probeCode = (int)resolve.Invoke(null, new object[] { ProbeField });
                if (probeCode < 0)
                {
                    Log.Warn("Animation shortcuts are broken (" + broken + "/" + total + " = -1) at " + when +
                             " but the engine cannot resolve actions yet; will retry");
                    return;
                }

                // Field names are not always the action names (e.g. act_wreckage_death_02 is
                // Create("act_cutscene_main_hero_battle_death_02")), so read the real names out of the static
                // initialiser: every shortcut is `ldstr "<action>"; call Create; stsfld <field>`.
                var names = ActionNamesFromTypeInitializer(type);
                if (names.Count == 0)
                {
                    Log.Warn("Animation shortcuts are broken (" + broken + "/" + total + ") but their action names " +
                             "could not be read from ActionIndexCache's initialiser; not repairing");
                    return;
                }

                int repaired = 0, failed = 0;
                foreach (var f in fields)
                {
                    if (f.FieldType != type || !f.Name.StartsWith("act_", StringComparison.Ordinal)) continue;
                    if (IndexOf(f.GetValue(null)) != -1) continue;
                    if (!names.TryGetValue(f.Name, out var actionName)) continue; // e.g. act_none = new(-1)

                    int code = (int)resolve.Invoke(null, new object[] { actionName });
                    if (code < 0) continue; // genuinely absent action; vanilla would also have -1
                    var value = ctorFromIndex.Invoke(new object[] { code });
                    if (WriteStatic(f, value)) repaired++; else failed++;
                }

                Log.Info("Repaired " + repaired + " of " + broken + " animation shortcuts that were resolved before the " +
                         "action table loaded (at " + when + ", failed=" + failed + "). This prevents the arena " +
                         "audience crash in TaleWorlds.Native (PrefetchAnimationClip) and folded character dolls.");
            }
            catch (Exception e)
            {
                Log.Once("shortcut-repair-err", "Animation shortcut repair failed: " + e);
            }
        }

        /// <summary>Maps field name -> action name from the `ldstr; call; stsfld` triples in the type initialiser.</summary>
        internal static System.Collections.Generic.Dictionary<string, string> ActionNamesFromTypeInitializer(Type type)
        {
            var map = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            var cctor = type.TypeInitializer;
            var il = cctor?.GetMethodBody()?.GetILAsByteArray();
            if (il == null) return map;
            var module = type.Module;
            for (int i = 0; i + 15 <= il.Length; i++)
            {
                if (il[i] != 0x72 || il[i + 5] != 0x28 || il[i + 10] != 0x80) continue; // ldstr, call, stsfld
                try
                {
                    string action = module.ResolveString(BitConverter.ToInt32(il, i + 1));
                    var field = module.ResolveField(BitConverter.ToInt32(il, i + 11));
                    if (field != null && field.DeclaringType == type && !string.IsNullOrEmpty(action))
                        map[field.Name] = action;
                    i += 14;
                }
                catch (Exception)
                {
                    // not a real instruction boundary; keep scanning
                }
            }
            return map;
        }

        private static int IndexOf(object boxed)
        {
            if (boxed == null) return int.MinValue;
            var p = boxed.GetType().GetProperty("Index", BindingFlags.Public | BindingFlags.Instance);
            var v = p?.GetValue(boxed);
            return v is int i ? i : int.MinValue;
        }

        private static bool WriteStatic(FieldInfo field, object value)
        {
            try
            {
                field.SetValue(null, value); // allowed for static readonly on .NET Framework 4.x (the game's runtime)
                if (IndexOf(field.GetValue(null)) == IndexOf(value)) return true;
            }
            catch (FieldAccessException) { }
            catch (Exception) { }

            try
            {
                // Fallback for runtimes that refuse reflection writes to initonly statics.
                var dm = new DynamicMethod("SetShortcut_" + field.Name, typeof(void), new[] { typeof(object) },
                    field.DeclaringType, true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Unbox_Any, field.FieldType);
                il.Emit(OpCodes.Stsfld, field);
                il.Emit(OpCodes.Ret);
                ((Action<object>)dm.CreateDelegate(typeof(Action<object>)))(value);
                return IndexOf(field.GetValue(null)) == IndexOf(value);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
