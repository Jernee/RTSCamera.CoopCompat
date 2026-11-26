using System.Collections;
using System.Collections.Generic;

namespace RTSCamera.CoopCompat
{
    internal static class MissionHelpers
    {
        /// <summary>All mission behaviors, or an empty list when the mission is gone.</summary>
        public static IEnumerable<object> Behaviors(object mission)
        {
            if (mission == null) yield break;

            var collection = Refl.Get(mission, "MissionBehaviors") as IEnumerable;
            if (collection == null) yield break;

            foreach (var behavior in collection)
                if (behavior != null) yield return behavior;
        }

        /// <summary>First behavior whose type name matches, searching base types too.</summary>
        public static object Find(object mission, string typeName)
        {
            foreach (var behavior in Behaviors(mission))
            {
                for (var t = behavior.GetType(); t != null; t = t.BaseType)
                {
                    if (t.Name == typeName || t.FullName == typeName) return behavior;
                }
            }
            return null;
        }
    }
}
