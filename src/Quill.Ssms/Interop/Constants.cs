using System;

namespace Quill.Ssms.Interop
{
    // Hand-written equivalents of the MPF VSConstants values Quill needs. MPF (Microsoft.VisualStudio.Shell.xx.0)
    // is deliberately not referenced: its assembly name changes with every VS version.

    internal static class Guids
    {
        public const string PackageString = "e52d275c-2270-4801-8ba3-fe941b54a768";
        public const string CmdSetString = "c0ca3445-8e4e-441f-899e-1aa6d9279e8e";

        /// <summary>QuillPackage (must match Quill.Ssms.pkgdef and Quill.vsct).</summary>
        public static readonly Guid Package = new Guid(PackageString);
        /// <summary>Quill command set (Quill.vsct guidQuillCmdSet).</summary>
        public static readonly Guid CmdSet = new Guid(CmdSetString);
        /// <summary>The "Quill" Output window pane.</summary>
        public static readonly Guid OutputPane = new Guid("0bcb2400-4771-47ba-ae84-1588dcf83f81");

        /// <summary>CMDSETID_StandardCommandSet2K (VSStd2K): FORMATDOCUMENT, FORMATSELECTION, TYPECHAR, ...</summary>
        public static readonly Guid VSStd2K = new Guid("1496A755-94DE-11D0-8C3F-00C04FC2AAE2");
        /// <summary>CMDSETID_StandardCommandSet97 (VSStd97): Paste, ...</summary>
        public static readonly Guid VSStd97 = new Guid("5EFC7975-14BC-11CF-9B2B-00AA00573819");

        /// <summary>LOGVIEWID_TextView.</summary>
        public static readonly Guid LogicalViewTextView = new Guid("7651A703-06E5-11D1-8EBD-00A0C90F26EA");
        /// <summary>IVsUserData key for a text buffer's document moniker (GUID_VsBufferMoniker).</summary>
        public static readonly Guid VsBufferMoniker = new Guid("978A8E17-4DF8-432A-9623-D530A26452BC");
        /// <summary>IVsUserData key for the IWpfTextViewHost of a view adapter (DefGuidList.guidIWpfTextViewHost).</summary>
        public static readonly Guid WpfTextViewHost = new Guid("8C40265E-9FDB-4F54-A0FD-EBB72B7D0476");
        public static readonly Guid IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
    }

    internal static class QuillCmd
    {
        public const uint FormatDocument = 0x0100;
        public const uint FormatSelection = 0x0101;
        public const uint FormatStatement = 0x0102;
        public const uint OpenSettings = 0x0200;
        public const uint OpenProfile = 0x0201;
        public const uint ReloadSettings = 0x0202;
        public const uint RefreshSuggestions = 0x0203;
        // Feature commands (Features/*): each handled by its feature's *Commands class.
        public const uint ExecutionHistory = 0x0204;
        public const uint GenerateCrud = 0x0205;
        public const uint OpenSnippets = 0x0206;
        public const uint CopyResultsAsCsv = 0x0207;
        // 0x0208: SettingsWindow.CommandId
        public const uint TabList = 0x0209;
        public const uint ReopenClosedTab = 0x020A;
        public const uint RenameTab = 0x020B;
        public const uint KeepTabName = 0x020C;
        public const uint AutomaticTabName = 0x020D;
        public const uint SsmsTabName = 0x020E;
        public const uint NewSnippetFromSelection = 0x020F;
        public const uint CheckForUpdates = 0x0210;
        // 0x0211 and 0x0400-0x043F: My Servers (Features/ObjectExplorer/MyServers).
        public const uint About = 0x0212;
        public const uint PasteAsInsert = 0x0213;
        public const uint FindInDatabase = 0x0214;
        public const uint ScriptCreate = 0x0215;
        public const uint ShowInObjectExplorer = 0x0216;
        public const uint CompareSchemas = 0x0217;
    }

    internal static class Std2KCmd
    {
        public const uint TypeChar = 1;      // ECMD_TYPECHAR
        public const uint TransposeWord = 88; // ECMD_TRANSPOSEWORD: Ctrl+Shift+T in SSMS 22's editor
        public const uint Backspace = 2;
        public const uint Return = 3;
        public const uint Tab = 4;
        public const uint Delete = 6;
        public const uint Left = 7;
        public const uint Right = 9;
        public const uint Up = 11;
        public const uint Down = 13;
        public const uint Home = 15;
        public const uint End = 17;
        public const uint Bol = 19;
        public const uint Eol = 23;
        public const uint PageUp = 27;
        public const uint PageDown = 29;
        public const uint Cancel = 103;      // Esc
        public const uint ParamInfo = 104;   // Ctrl+Shift+Space (ECMD_PARAMINFO)
        public const uint CompleteWord = 107;   // Ctrl+Space (verified against SSMS 19's VSConstants)
        public const uint ShowMemberList = 108; // Ctrl+J
        public const uint Paste = 60;        // ECMD_PASTE
        public const uint FormatSelection = 112; // ECMD_FORMATSELECTION
        public const uint FormatDocument = 143;  // ECMD_FORMATDOCUMENT
    }

    internal static class Std97Cmd
    {
        public const uint Paste = 26; // cmdidPaste (Edit.Paste, Ctrl+V)
        public const uint GotoDefn = 935; // cmdidGotoDefn (Edit.GoToDefinition: F12, VsVim's gd, gD and Ctrl+])
    }

    internal static class HResult
    {
        public const int S_OK = 0;
        public const int E_FAIL = unchecked((int)0x80004005);
        public const int E_NOTIMPL = unchecked((int)0x80004001);
        public const int OLECMDERR_E_NOTSUPPORTED = unchecked((int)0x80040100);
        public const int OLECMDERR_E_UNKNOWNGROUP = unchecked((int)0x80040104);

        public static bool Succeeded(int hr) => hr >= 0;
    }

    internal static class OleCmdFlags
    {
        public const uint Supported = 0x1;
        public const uint Enabled = 0x2;
        public const uint Latched = 0x4;
        public const uint Invisible = 0x20;
    }

    internal static class OleCmdExecOpt
    {
        /// <summary>High word of nCmdexecopt set when the command window asks for a parameter list.</summary>
        public const uint QueryParameterList = 1;

        public static bool IsQueryParameterList(uint nCmdexecopt) => (nCmdexecopt >> 16) == QueryParameterList;
    }
}
