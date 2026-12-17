using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RTSCamera.CoopCompat
{
    /// <summary>
    /// Reflection helpers. This module deliberately has no compile-time reference to Coop or any RTSCamera
    /// assembly: those names are resolved at runtime and every target is optional, so a renamed member produces a
    /// log line instead of a load failure. (TaleWorlds' own assemblies are referenced normally - the module
    /// derives from MBSubModuleBase and uses TaleWorlds.Core / TaleWorlds.Library.)
    /// </summary>
    internal static class Refl
    {
        private const BindingFlags AnyInstance =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags AnyStatic =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        // Concurrent: T() is reached from mission tick code as well as module load.
        private static readonly ConcurrentDictionary<string, Type> TypeCache =
            new ConcurrentDictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>
        /// Every assembly is scanned only until the type is found once. Misses are deliberately not cached: a miss
        /// usually means the owning assembly has not loaded yet, and the callers retry by design.
        /// </summary>
        public static Type T(string fullName, bool useCache = true)
        {
            if (string.IsNullOrEmpty(fullName)) return null;
            if (useCache && TypeCache.TryGetValue(fullName, out var cached)) return cached;

            var found = AllTypes(fullName).FirstOrDefault();
            if (useCache && found != null) TypeCache[fullName] = found;
            return found;
        }

        /// <summary>
        /// Returns every loaded Type matching <paramref name="fullName"/> across all assemblies.
        /// Needed because RTSCamera.dll and RTSCamera.CommandSystem.dll both compile in MissionSharedLibrary
        /// as a shared-items project, so types under MissionSharedLibrary.* exist in BOTH assemblies.
        /// </summary>
        public static IEnumerable<Type> AllTypes(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) yield break;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type found = null;
                try
                {
                    found = asm.GetType(fullName, false);
                }
                catch
                {
                    found = null;
                }
                if (found != null) yield return found;
            }
        }

        public static MethodInfo M(Type type, string name, params Type[] parameters)
        {
            if (type == null) return null;
            try
            {
                return type.GetMethod(name,
                    AnyInstance | AnyStatic,
                    null,
                    parameters ?? Type.EmptyTypes,
                    null);
            }
            catch (AmbiguousMatchException)
            {
                return type.GetMethods(AnyInstance | AnyStatic)
                    .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == (parameters?.Length ?? 0));
            }
        }

        public static MethodInfo M(string typeName, string name, params Type[] parameters)
            => M(T(typeName), name, parameters);

        public static object Call(object target, string method, params object[] args)
        {
            if (target == null) return null;
            try
            {
                var m = target.GetType().GetMethod(method, AnyInstance | AnyStatic);
                return m?.Invoke(target, args);
            }
            catch (Exception e)
            {
                Log.Once("call-" + method, "Call " + method + " failed: " + e.Message);
                return null;
            }
        }

        public static PropertyInfo P(Type type, string name)
            => type?.GetProperty(name, AnyInstance | AnyStatic);

        public static object Static(string typeName, string propertyName)
        {
            var t = T(typeName);
            var p = P(t, propertyName);
            if (p != null) return p.GetValue(null);
            var f = t?.GetField(propertyName, AnyStatic);
            return f?.GetValue(null);
        }

        public static object Get(object target, string member)
        {
            if (target == null || string.IsNullOrEmpty(member)) return null;

            // Walk the hierarchy with DeclaredOnly rather than one flattening lookup: a member a derived type
            // shadows with `new` makes the flattened GetProperty throw AmbiguousMatchException, and that used to be
            // swallowed as "not found" - a silent false from every ownership and join check.
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                try
                {
                    var p = type.GetProperty(member, AnyInstance | AnyStatic | BindingFlags.DeclaredOnly);
                    if (p != null) return p.GetValue(target);

                    var f = type.GetField(member, AnyInstance | AnyStatic | BindingFlags.DeclaredOnly);
                    if (f != null) return f.GetValue(target);
                }
                catch (Exception e)
                {
                    Log.Once("get-" + member, "Refl.Get(" + member + ") on " + type.Name + " threw: " + e.Message);
                }
            }
            return null;
        }

        public static bool TrySet(object target, string member, object value)
        {
            if (target == null || string.IsNullOrEmpty(member)) return false;
            var type = target.GetType();
            try
            {
                var f = type.GetField(member, AnyInstance | AnyStatic);
                if (f != null)
                {
                    f.SetValue(target, Coerce(value, f.FieldType));
                    return true;
                }
                var p = type.GetProperty(member, AnyInstance | AnyStatic);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(target, Coerce(value, p.PropertyType));
                    return true;
                }
            }
            catch (Exception e)
            {
                Log.Warn("TrySet " + type.Name + "." + member + " failed: " + e.Message);
            }
            return false;
        }

        private static object Coerce(object value, Type target)
        {
            if (value == null) return null;
            if (target.IsInstanceOfType(value)) return value;
            if (target.IsEnum) return Enum.Parse(target, value.ToString(), true);
            return Convert.ChangeType(value, target);
        }
    }
}
