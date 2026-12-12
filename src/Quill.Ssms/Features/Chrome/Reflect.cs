using System;
using System.Collections.Generic;
using System.Reflection;

namespace Quill.Ssms.Features.Chrome
{
    /// <summary>
    /// Cached reflection over SSMS and shell internals (fields and properties, any visibility, declared anywhere in
    /// the class hierarchy). Every member is optional: a missing one reads as null, so callers degrade instead of
    /// throwing when an SSMS release renames something.
    /// </summary>
    internal static class Reflect
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private static readonly Dictionary<(Type, string), MemberInfo> Members = new Dictionary<(Type, string), MemberInfo>();
        private static readonly Dictionary<(Type, string), MethodInfo> Methods = new Dictionary<(Type, string), MethodInfo>();

        /// <summary>The value of a field or property, or null when the object is null or has no such member.</summary>
        public static object Get(object o, string name)
        {
            if (o == null) return null;
            var m = Member(o.GetType(), name);
            if (m is FieldInfo f) return f.GetValue(o);
            if (m is PropertyInfo p) return p.GetValue(o, null);
            return null;
        }

        public static bool Has(object o, string name) => o != null && Member(o.GetType(), name) != null;

        /// <summary>The field itself (for reading and writing a value type such as System.Drawing.Color).</summary>
        public static FieldInfo Field(object o, string name) => o == null ? null : Member(o.GetType(), name) as FieldInfo;

        /// <summary>Calls a parameterless instance method. False when the object is null or has no such method.</summary>
        public static bool Invoke(object o, string name)
        {
            if (o == null) return false;
            MethodInfo method;
            var key = (o.GetType(), name);
            lock (Methods)
            {
                if (!Methods.TryGetValue(key, out method))
                {
                    for (var t = o.GetType(); t != null && method == null; t = t.BaseType)
                        method = t.GetMethod(name, Flags, null, Type.EmptyTypes, null);
                    Methods[key] = method;
                }
            }
            if (method == null) return false;
            method.Invoke(o, null);
            return true;
        }

        /// <summary>True when the type or one of its base types has this simple name.</summary>
        public static bool IsType(object o, string simpleName)
        {
            for (var t = o?.GetType(); t != null; t = t.BaseType)
                if (t.Name == simpleName) return true;
            return false;
        }

        private static MemberInfo Member(Type type, string name)
        {
            var key = (type, name);
            lock (Members)
            {
                if (Members.TryGetValue(key, out var cached)) return cached;
                MemberInfo found = null;
                for (var t = type; t != null && found == null; t = t.BaseType)
                {
                    found = t.GetField(name, Flags);
                    if (found == null)
                    {
                        var p = t.GetProperty(name, Flags);
                        if (p != null && p.GetIndexParameters().Length == 0 && p.CanRead) found = p;
                    }
                }
                Members[key] = found;
                return found;
            }
        }
    }
}
