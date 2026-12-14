using Quill.Core.Settings;

namespace Quill.Core.Tests
{
    internal static class TestProfiles
    {
        /// <summary>
        /// The style most tests were written in: lower case, leading commas, tabs (profiles/Ian.json).
        /// Tests about the built-in defaults use TestProfiles.Ian().
        /// </summary>
        public static FormatProfile Ian() => FormatProfile.LowerCaseLeadingCommas();
    }
}
