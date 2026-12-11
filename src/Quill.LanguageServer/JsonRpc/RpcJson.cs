using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quill.LanguageServer.JsonRpc
{
    internal static class RpcJson
    {
        /// <summary>camelCase on the wire, case-insensitive on read, optional (null) members omitted.</summary>
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
    }
}
