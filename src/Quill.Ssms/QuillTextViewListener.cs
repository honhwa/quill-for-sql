using System;
using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using Quill.Ssms.CodeCompletion;
using Quill.Ssms.Interop;

namespace Quill.Ssms
{
    /// <summary>
    /// MEF hook into every editable text view. SQL views get a <see cref="SqlCommandFilter"/> in their command
    /// chain; other views are watched for a later content type change (SSMS can attach the SQL language after
    /// the view exists) and otherwise left alone.
    /// </summary>
    [Export(typeof(IVsTextViewCreationListener))]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    internal sealed class QuillTextViewListener : IVsTextViewCreationListener
    {
        [Import]
        internal IVsEditorAdaptersFactoryService AdaptersFactory = null;

        [Import(AllowDefault = true)]
        internal ITextBufferUndoManagerProvider UndoManagerProvider = null;

        [Import(AllowDefault = true)]
        internal ITextUndoHistoryRegistry UndoHistoryRegistry = null;

        [Import(AllowDefault = true)]
        internal ITextDocumentFactoryService DocumentFactory = null;

        [Import(AllowDefault = true)]
        internal ICompletionBroker CompletionBroker = null;

        [Import(AllowDefault = true)]
        internal Microsoft.VisualStudio.Text.Classification.IClassifierAggregatorService ClassifierAggregator = null;

        [Import(AllowDefault = true)]
        internal Microsoft.VisualStudio.Text.Classification.IClassificationFormatMapService ClassificationFormatMaps = null;

        public QuillTextViewListener()
        {
            // Before anything touches Quill.Core (QuillHost does), so our ScriptDom wins over SSMS's copy.
            AssemblyResolver.Register();
        }

        public void VsTextViewCreated(IVsTextView textViewAdapter)
        {
            try
            {
                QuillHost.AdaptersFactory = AdaptersFactory;
                QuillHost.UndoManagerProvider = UndoManagerProvider;
                QuillHost.UndoHistoryRegistry = UndoHistoryRegistry;
                QuillHost.DocumentFactory = DocumentFactory;
                QuillHost.ClassifierAggregator = ClassifierAggregator;
                QuillHost.ClassificationFormatMaps = ClassificationFormatMaps;
                if (QuillHost.Services == null) QuillHost.OfferServices(ServiceSource.FromSitedObject(textViewAdapter), fromPackage: false);

                var view = AdaptersFactory?.GetWpfTextView(textViewAdapter);
                if (view == null) return;

                if (TryAttach(view, textViewAdapter, "view created", CompletionBroker)) return;

                // Not SQL (yet): re-check if the buffer's content type changes, until the view closes.
                EventHandler<ContentTypeChangedEventArgs> onChanged = null;
                EventHandler onClosed = null;
                onChanged = (s, e) =>
                {
                    try
                    {
                        if (TryAttach(view, textViewAdapter, "content type changed", CompletionBroker)) view.TextBuffer.ContentTypeChanged -= onChanged;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("ContentTypeChanged", ex);
                    }
                };
                onClosed = (s, e) =>
                {
                    view.TextBuffer.ContentTypeChanged -= onChanged;
                    view.Closed -= onClosed;
                };
                view.TextBuffer.ContentTypeChanged += onChanged;
                view.Closed += onClosed;
            }
            catch (Exception ex)
            {
                Log.Error("VsTextViewCreated", ex);
            }
        }

        private static bool TryAttach(IWpfTextView view, IVsTextView adapter, string when, ICompletionBroker broker)
        {
            if (view.IsClosed) return false;
            if (view.Properties.ContainsProperty(typeof(SqlCommandFilter))) return true;

            string file = SqlViewDetector.GetFilePath(view.TextBuffer, adapter);
            bool isSql = SqlViewDetector.IsSql(view, file, out string reason);
            string contentType = SqlViewDetector.Describe(view.TextBuffer.ContentType);
            QuillHost.LogOnce(
                $"{view.TextBuffer.ContentType.TypeName}|{isSql}|{reason}",
                $"View ({when}): content type [{contentType}], roles [{SqlViewDetector.DescribeRoles(view)}], file '{file ?? "(none)"}' -> {(isSql ? "SQL" : "not SQL")} ({reason})");
            if (!isSql) return false;

            QuillHost.EnsureInitialized();
            CompletionController completion = null;
            try
            {
                if (broker != null) completion = new CompletionController(view, broker);
                else QuillHost.LogOnce("no-broker", "ICompletionBroker not available: completion is off");
            }
            catch (Exception ex)
            {
                // Completion must never stop formatting from attaching.
                Log.Error("CompletionController", ex);
            }
            var filter = new SqlCommandFilter(view, file, completion);
            int hr = adapter.AddCommandFilter(filter, out IOleCommandTarget next);
            if (hr < 0 || next == null)
            {
                Log.Write($"AddCommandFilter failed (0x{hr:X8}) for '{file}'");
                return false;
            }
            filter.Next = next;
            view.Properties.AddProperty(typeof(SqlCommandFilter), filter);
            Features.FeatureHub.StartGlobal();
            Features.FeatureHub.AttachView(view, adapter, file, filter);

            EventHandler onClosed = null;
            onClosed = (s, e) =>
            {
                view.Closed -= onClosed;
                try
                {
                    adapter.RemoveCommandFilter(filter);
                }
                catch (Exception ex)
                {
                    Log.Write("RemoveCommandFilter: " + ex.Message);
                }
                view.Properties.RemoveProperty(typeof(SqlCommandFilter));
            };
            view.Closed += onClosed;
            return true;
        }
    }
}
