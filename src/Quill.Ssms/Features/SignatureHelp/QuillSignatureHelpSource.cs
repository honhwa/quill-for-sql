using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using Quill.Core.Completion;

namespace Quill.Ssms.Features.SignatureHelp
{
    /// <summary>
    /// Supplies the signature <see cref="SignatureHelpController"/> prepared for a session. Sessions not started by
    /// Quill carry no prepared signature, so this source adds nothing to them.
    /// </summary>
    [Export(typeof(ISignatureHelpSourceProvider))]
    [ContentType("text")]
    [Name("Quill SQL parameter info")]
    internal sealed class QuillSignatureHelpSourceProvider : ISignatureHelpSourceProvider
    {
        public QuillSignatureHelpSourceProvider()
        {
            AssemblyResolver.Register();
        }

        public ISignatureHelpSource TryCreateSignatureHelpSource(ITextBuffer textBuffer) => new QuillSignatureHelpSource();
    }

    internal sealed class QuillSignatureHelpSource : ISignatureHelpSource
    {
        public void AugmentSignatureHelpSession(ISignatureHelpSession session, IList<ISignature> signatures)
        {
            try
            {
                if (session.Properties.TryGetProperty(typeof(QuillSignature), out QuillSignature signature) && !signatures.Contains(signature))
                    signatures.Add(signature);
            }
            catch (Exception ex)
            {
                Log.Error("AugmentSignatureHelpSession", ex);
            }
        }

        public ISignature GetBestMatch(ISignatureHelpSession session)
        {
            try
            {
                return session.Properties.TryGetProperty(typeof(QuillSignature), out QuillSignature signature) ? signature : null;
            }
            catch (Exception ex)
            {
                Log.Error("GetBestMatch", ex);
                return null;
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Captures the editor's signature help broker. QuillTextViewListener only imports the completion broker, and
    /// the package has no MEF access, so this listener (created with the first editable view) hands it over.
    /// </summary>
    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    internal sealed class SignatureHelpBrokerImport : IWpfTextViewCreationListener
    {
        [Import(AllowDefault = true)]
        internal ISignatureHelpBroker Broker = null;

        public SignatureHelpBrokerImport()
        {
            AssemblyResolver.Register();
        }

        public void TextViewCreated(IWpfTextView textView)
        {
            if (SignatureHelpFeature.Broker == null && Broker != null) SignatureHelpFeature.Broker = Broker;
        }
    }

    /// <summary>One Quill signature: the label, its parameters (with their place in the label) and the current one.</summary>
    internal sealed class QuillSignature : ISignature
    {
        public QuillSignature(ITrackingSpan applicableTo, SignatureInfo info, int activeParameter)
        {
            ApplicableToSpan = applicableTo;
            Info = info;
            Content = info.Label;
            PrettyPrintedContent = info.Label;
            Documentation = Describe(info);
            Parameters = new ReadOnlyCollection<IParameter>(info.Parameters.Select(p => (IParameter)new QuillParameter(this, p)).ToList());
            CurrentParameter = At(activeParameter);
        }

        public SignatureInfo Info { get; }
        public ITrackingSpan ApplicableToSpan { get; }
        public string Content { get; }
        public string PrettyPrintedContent { get; }
        public string Documentation { get; }
        public ReadOnlyCollection<IParameter> Parameters { get; }
        public IParameter CurrentParameter { get; private set; }

        public event EventHandler<CurrentParameterChangedEventArgs> CurrentParameterChanged;

        /// <summary>Moves the highlight (bold parameter) to another argument; -1 clears it.</summary>
        public void SetCurrent(int index)
        {
            var previous = CurrentParameter;
            var next = At(index);
            if (ReferenceEquals(previous, next)) return;
            CurrentParameter = next;
            CurrentParameterChanged?.Invoke(this, new CurrentParameterChangedEventArgs(previous, next));
        }

        private IParameter At(int index) => index >= 0 && index < Parameters.Count ? Parameters[index] : null;

        private static string Describe(SignatureInfo info)
        {
            switch (info.Kind)
            {
                case SignatureKind.BuiltinFunction:
                    return info.Documentation ?? "Built-in function";
                default:
                    return info.Documentation;
            }
        }
    }

    internal sealed class QuillParameter : IParameter
    {
        public QuillParameter(ISignature signature, SignatureParameter parameter)
        {
            Signature = signature;
            Name = parameter.Name;
            // The tooltip shows "name: documentation" under the signature.
            Documentation = DocumentationOf(parameter);
            Locus = new Span(parameter.LabelStart, parameter.Label.Length);
            PrettyPrintedLocus = Locus;
        }

        public ISignature Signature { get; }
        public string Name { get; }
        public string Documentation { get; }
        public Span Locus { get; }
        public Span PrettyPrintedLocus { get; }

        private static string DocumentationOf(SignatureParameter p)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(p.DataType)) parts.Add(p.DataType + (p.IsOutput ? " output" : ""));
            if (!string.IsNullOrEmpty(p.Documentation)) parts.Add(p.Documentation);
            if (p.IsOptional && string.IsNullOrEmpty(p.Documentation)) parts.Add("optional");
            return string.Join(". ", parts);
        }
    }
}
