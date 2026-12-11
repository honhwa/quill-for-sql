using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Quill.Ssms.CodeCompletion;

namespace Quill.Ssms.Features.Execution
{
    /// <summary>
    /// Sees SSMS's Query.Execute command before and after it runs, through DTE's CommandEvents for that one command.
    ///
    /// Why DTE CommandEvents: every way of executing (F5, Ctrl+E, Alt+X, the toolbar's Execute button, Query >
    /// Execute, DTE.ExecuteCommand) goes through the shell's command dispatch, which raises BeforeExecute first and
    /// lets a handler cancel the command (CancelDefault). A text view command filter only sees the command when the
    /// editor's command chain gets it, which is not the case for the toolbar button with the focus in the results
    /// grid; it is kept as a fallback (<see cref="ExecuteCommandHandler"/>) for when this hook cannot be set up.
    ///
    /// No EnvDTE reference: DTE is reached late bound (IDispatch) and the events are wired with
    /// <see cref="ComEventsHelper"/>, which is what embedded EnvDTE interop types compile to. The event interface
    /// _dispCommandEvents {FF2D5C12-FEEA-11D0-BBC8-00A0C90F2744}, BeforeExecute (DISPID 1, CancelDefault by
    /// reference) and AfterExecute (DISPID 2) were read from SSMS 19's EnvDTE 8.0. The command comes from
    /// DTE.Commands.Item("Query.Execute"), falling back to SQLEditors' SQLWorkbenchCommands: GUID_SQLEditorCommandSet
    /// {52692960-56BC-4989-B5D3-94C47A513E8D}, cmdidExecuteQuery 1 (the same in SSMS 17 and 19).
    /// </summary>
    internal static class ExecuteCommandHook
    {
        /// <summary>SQLWorkbenchCommands.GUID_SQLEditorCommandSet.</summary>
        public static readonly Guid SqlEditorCommandSet = new Guid("52692960-56BC-4989-B5D3-94C47A513E8D");

        /// <summary>SQLWorkbenchCommands.cmdidExecuteQuery (Query.Execute).</summary>
        public const int ExecuteQuery = 1;

        private static readonly Guid DispCommandEvents = new Guid("FF2D5C12-FEEA-11D0-BBC8-00A0C90F2744");
        private const int MaxAttempts = 5;

        // The CommandEvents object must stay referenced: once its RCW is collected the events stop.
        private static object _commandEvents;
        private static int _attempts;
        private static Guid _commandGuid = SqlEditorCommandSet;
        private static int _commandId = ExecuteQuery;

        private delegate void BeforeExecuteHandler(string guid, int id, object customIn, object customOut, ref bool cancelDefault);

        private delegate void AfterExecuteHandler(string guid, int id, object customIn, object customOut);

        /// <summary>True once the DTE events are wired; the command filter fallback stays out of the way then.</summary>
        public static bool Active { get; private set; }

        /// <summary>Wires the events (UI thread). Retried from each new SQL editor until it works or gives up.</summary>
        public static void TryHook()
        {
            if (Active || _attempts >= MaxAttempts) return;
            _attempts++;
            try
            {
                var dte = SsmsConnection.Dte() ?? QuillHost.Services?.Get<object>(typeof(SDTE));
                if (dte == null)
                {
                    Log.Write($"Execution monitor: DTE not available yet (attempt {_attempts})");
                    return;
                }
                ResolveCommand(dte);
                var events = Late.Get(dte, "Events");
                var commandEvents = Late.Get(events, "CommandEvents", _commandGuid.ToString("B").ToUpperInvariant(), _commandId);
                if (commandEvents == null || !Marshal.IsComObject(commandEvents))
                {
                    Log.Write("Execution monitor: DTE.Events.CommandEvents is not a COM object; execution warnings use the editor command filter");
                    _attempts = MaxAttempts;
                    return;
                }
                ComEventsHelper.Combine(commandEvents, DispCommandEvents, 1, new BeforeExecuteHandler(OnBeforeExecute));
                _commandEvents = commandEvents;
                Active = true; // from here on the command filter fallback must stay out of the way
                try
                {
                    ComEventsHelper.Combine(commandEvents, DispCommandEvents, 2, new AfterExecuteHandler(OnAfterExecute));
                }
                catch (Exception ex)
                {
                    // Only the bookkeeping after the command is lost (the start/end events of SSMS still work).
                    Log.Error("Execution monitor: DTE AfterExecute", ex);
                }
                Log.Write($"Execution monitor: watching Query.Execute {_commandGuid:B}:{_commandId} through DTE CommandEvents");
            }
            catch (Exception ex)
            {
                Log.Error($"Execution monitor: DTE CommandEvents (attempt {_attempts})", ex);
            }
        }

        /// <summary>True for the Query.Execute command (as resolved from DTE, or the SQLEditors constant).</summary>
        public static bool IsExecuteCommand(Guid group, uint id) =>
            (group == _commandGuid && id == (uint)_commandId) || (group == SqlEditorCommandSet && id == ExecuteQuery);

        private static void ResolveCommand(object dte)
        {
            try
            {
                var commands = Late.Get(dte, "Commands");
                var command = Late.Call(commands, "Item", "Query.Execute", -1);
                if (command == null) return;
                if (Late.Get(command, "Guid") is string g && Guid.TryParse(g, out var guid) && Late.Get(command, "ID") is int id)
                {
                    _commandGuid = guid;
                    _commandId = id;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Execution monitor: DTE.Commands.Item(\"Query.Execute\") failed, using the SQLEditors constant: " + ex.Message);
            }
        }

        private static void OnBeforeExecute(string guid, int id, object customIn, object customOut, ref bool cancelDefault)
        {
            try
            {
                if (cancelDefault) return; // someone else already stopped it
                if (!ExecutionMonitor.BeforeExecute("DTE")) cancelDefault = true;
            }
            catch (Exception ex)
            {
                // Never stop a query because of a Quill bug.
                Log.Error("Execution monitor: BeforeExecute", ex);
            }
        }

        private static void OnAfterExecute(string guid, int id, object customIn, object customOut)
        {
            try
            {
                ExecutionMonitor.AfterExecute();
            }
            catch (Exception ex)
            {
                Log.Error("Execution monitor: AfterExecute", ex);
            }
        }

        /// <summary>Service type for SDTE (the DTE automation object), for <see cref="Interop.ServiceSource.Get{T}"/>.</summary>
        [Guid("04A72314-32E9-48E2-9B87-A63603454F3E")]
        private interface SDTE
        {
        }

        /// <summary>Late-bound member access on DTE objects (IDispatch for COM objects, reflection otherwise).</summary>
        private static class Late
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

            private static System.Collections.Generic.IEnumerable<Type> Types(object o)
            {
                yield return o.GetType();
                foreach (var i in o.GetType().GetInterfaces()) yield return i;
            }
        }
    }
}
