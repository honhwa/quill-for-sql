using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Quill.Ssms.Interop;

namespace Quill.Ssms.CodeCompletion
{
    /// <summary>
    /// Keeps Quill's suggestions and SSMS's own IntelliSense refreshing together. SSMS's Edit > IntelliSense >
    /// Refresh Local Cache (Ctrl+Shift+R) reloads the schema behind its red squiggles; Quill's Refresh Suggestions
    /// clears <see cref="MetadataService"/>. Each runs the other: SSMS's command is watched through DTE's
    /// CommandEvents (as <see cref="Features.Execution.ExecuteCommandHook"/> watches Query.Execute), and Quill's
    /// runs it with DTE.ExecuteCommand. The command is found by name: Edit.RefreshLocalCache, else any command
    /// whose name ends in RefreshLocalCache.
    /// </summary>
    internal static class LocalCacheLink
    {
        private const string CommandName = "Edit.RefreshLocalCache";
        private static readonly Guid DispCommandEvents = new Guid("FF2D5C12-FEEA-11D0-BBC8-00A0C90F2744");
        private const int MaxAttempts = 5;

        // The CommandEvents object must stay referenced: once its RCW is collected the events stop.
        private static object _commandEvents;
        private static int _attempts;
        private static string _name;
        private static bool _searched;
        private static bool _running;

        private delegate void AfterExecuteHandler(string guid, int id, object customIn, object customOut);

        public static bool Active { get; private set; }

        /// <summary>Finds SSMS's command and watches it (UI thread). Retried from each new SQL editor until it works or gives up.</summary>
        public static void TryHook()
        {
            if (Active || _attempts >= MaxAttempts) return;
            _attempts++;
            try
            {
                var dte = Dte.Get();
                if (dte == null) return;
                var command = FindCommand(dte);
                if (command == null)
                {
                    Log.Write("IntelliSense link: SSMS's Refresh Local Cache command was not found");
                    _attempts = MaxAttempts;
                    return;
                }
                if (!(Late.Get(command, "Guid") is string g) || !Guid.TryParse(g, out var guid) || !(Late.Get(command, "ID") is int id)) return;
                _name = Late.Get(command, "Name") as string ?? CommandName;
                var commandEvents = Late.Get(Late.Get(dte, "Events"), "CommandEvents", guid.ToString("B").ToUpperInvariant(), id);
                if (commandEvents == null || !Marshal.IsComObject(commandEvents))
                {
                    Log.Write("IntelliSense link: DTE.Events.CommandEvents is not a COM object; only Quill's Refresh Suggestions refreshes both");
                    _attempts = MaxAttempts;
                    return;
                }
                ComEventsHelper.Combine(commandEvents, DispCommandEvents, 2, new AfterExecuteHandler(OnAfterExecute));
                _commandEvents = commandEvents;
                Active = true;
                Log.Write($"IntelliSense link: watching {_name} {guid:B}:{id}");
            }
            catch (Exception ex)
            {
                Log.Error($"IntelliSense link (attempt {_attempts})", ex);
            }
        }

        /// <summary>
        /// Runs SSMS's Refresh Local Cache (for Quill's Refresh Suggestions). False when it could not run: not found,
        /// or not available here (SSMS offers it only in a connected query window).
        /// </summary>
        public static bool RefreshSsms()
        {
            try
            {
                var dte = Dte.Get();
                if (dte == null) return false;
                if (_name == null && !_searched) _name = Late.Get(FindCommand(dte), "Name") as string;
                if (_name == null) return false;
                _running = true;
                dte.GetType().InvokeMember("ExecuteCommand", BindingFlags.InvokeMethod, null, dte, new object[] { _name, "" });
                return true;
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                QuillHost.LogOnce("intellisense-refresh:" + inner.GetType().Name, $"IntelliSense link: {_name} did not run: {inner.Message}");
                return false;
            }
            finally
            {
                _running = false;
            }
        }

        /// <summary>SSMS's Refresh Local Cache command, or null. Looked through all commands once at most.</summary>
        private static object FindCommand(object dte)
        {
            _searched = true;
            var commands = Late.Get(dte, "Commands");
            try
            {
                var command = Late.Call(commands, "Item", CommandName, -1);
                if (command != null) return command;
            }
            catch (Exception)
            {
                // Not by that name in this SSMS: look through them all.
            }
            int count = Late.Get(commands, "Count") is int n ? n : 0;
            for (int i = 1; i <= count; i++)
            {
                try
                {
                    var command = Late.Call(commands, "Item", i, -1);
                    if (Late.Get(command, "Name") is string name && name.EndsWith("RefreshLocalCache", StringComparison.OrdinalIgnoreCase)) return command;
                }
                catch (Exception)
                {
                    // A command that cannot be read: skip it.
                }
            }
            return null;
        }

        /// <summary>SSMS refreshed its cache (Ctrl+Shift+R, the menu): Quill's suggestions reload too.</summary>
        private static void OnAfterExecute(string guid, int id, object customIn, object customOut)
        {
            try
            {
                if (_running) return; // Quill's own Refresh Suggestions ran it and has cleared already
                MetadataService.Clear();
                QuillHost.SetStatus("Quill: suggestions will reload from the database too");
                Log.Write("Completion: metadata cache cleared (SSMS's Refresh Local Cache)");
            }
            catch (Exception ex)
            {
                Log.Error("IntelliSense link: after Refresh Local Cache", ex);
            }
        }
    }
}
