using System;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text.Editor;

namespace Quill.Ssms.Features.SignatureHelp
{
    /// <summary>
    /// Parameter info (completion.autoParameterInfo): a tooltip with the procedure or function signature and the
    /// current argument in bold, shown after "(", "," and "exec name " and on Ctrl+Shift+Space. Uses the editor's
    /// legacy signature help broker, present in every SSMS shell (Language.Intellisense 14.0 in SSMS 17, 15.0 in
    /// SSMS 18-20, redirected in 21+).
    /// </summary>
    internal static class SignatureHelpFeature
    {
        /// <summary>Set by <see cref="SignatureHelpBrokerImport"/> when the first editable view is created.</summary>
        internal static ISignatureHelpBroker Broker { get; set; }

        /// <summary>Set after an unexpected failure: parameter info stays off for the rest of the session.</summary>
        internal static bool Disabled { get; private set; }

        public static void Attach(IWpfTextView view, SqlCommandFilter filter)
        {
            if (view == null || filter == null || Disabled) return;
            filter.AddHandler(new SignatureHelpController(view, filter));
        }

        /// <summary>Logs the first failure and switches the feature off; SSMS itself is never affected.</summary>
        internal static void Fail(string what, Exception ex)
        {
            if (Disabled) return;
            Disabled = true;
            Log.Error("parameter info (" + what + "), now off for this session", ex);
        }
    }
}
