using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Interop
{
    /// <summary>The DTE automation object, reached late bound: Quill does not reference EnvDTE.</summary>
    internal static class Dte
    {
        /// <summary>DTE, or null while the shell has not offered it yet.</summary>
        public static object Get() => SsmsConnection.Dte() ?? QuillHost.Services?.Get<object>(typeof(SDTE));

        /// <summary>Service type for SDTE, for <see cref="ServiceSource.Get{T}"/>.</summary>
        [Guid("04A72314-32E9-48E2-9B87-A63603454F3E")]
        private interface SDTE
        {
        }
    }

    /// <summary>Late-bound member access on DTE objects (IDispatch for COM objects, reflection otherwise).</summary>
    internal static class Late
    {
        public static object Get(object o, string name, params object[] args)
        {
            if (o == null) return null;
            if (Marshal.IsComObject(o))
                return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args);
            foreach (var t in Types(o))
            {
                var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p != null) return p.GetValue(o, args.Length == 0 ? null : args);
            }
            return null;
        }

        public static void Set(object o, string name, object value)
        {
            if (o == null) return;
            if (Marshal.IsComObject(o))
            {
                o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value });
                return;
            }
            foreach (var t in Types(o))
            {
                var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (p != null && p.CanWrite)
                {
                    p.SetValue(o, value, null);
                    return;
                }
            }
        }

        public static object Call(object o, string name, params object[] args)
        {
            if (o == null) return null;
            if (Marshal.IsComObject(o))
                return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
            foreach (var t in Types(o))
            {
                var m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
                if (m != null) return m.Invoke(o, args);
            }
            return null;
        }

        private static IEnumerable<Type> Types(object o)
        {
            yield return o.GetType();
            foreach (var i in o.GetType().GetInterfaces()) yield return i;
        }
    }
}
