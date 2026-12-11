using Quill.LanguageServer.JsonRpc;
using Quill.LanguageServer.Protocol;

namespace Quill.LanguageServer.Handlers
{
    /// <summary>
    /// A group of related handlers (document sync, formatting, ...). To add a feature such as
    /// completion or diagnostics: implement this, register its methods, advertise its capability, and
    /// add it to the list in Program.
    /// </summary>
    internal interface ILspFeature
    {
        /// <summary>Registers this feature's request and notification handlers.</summary>
        void Register(LspServer server);

        /// <summary>Advertises this feature in the initialize result.</summary>
        void AddCapabilities(ServerCapabilities capabilities);
    }
}
