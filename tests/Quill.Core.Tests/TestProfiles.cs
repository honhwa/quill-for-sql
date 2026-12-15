using Quill.Core.Settings;

namespace Quill.Core.Tests
{
    internal static class TestProfiles
    {
        /// <summary>
        /// The style most tests were written in: lower case, leading commas, tabs. Tests about the
        /// built-in defaults use new FormatProfile().
        /// </summary>
        public static FormatProfile LowerCaseLeadingCommas() => FormatProfile.LowerCaseLeadingCommas();
    }
}
