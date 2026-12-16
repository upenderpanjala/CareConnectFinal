using CareConnect.Services;
using Microsoft.Extensions.Configuration;

namespace CareConnect.Tests
{
    public class ConnectorSecurityTests
    {
        [Fact]
        public void MaskMrn_keeps_only_the_last_four_characters()
        {
            Assert.Equal("***5010", ConnectorSecurity.MaskMrn("MRN5010^^^FAC^MR", true));
            Assert.Equal("***", ConnectorSecurity.MaskMrn("123", true));
            Assert.Equal("MRN5010^^^FAC^MR", ConnectorSecurity.MaskMrn("MRN5010^^^FAC^MR", false));
            Assert.Equal("", ConnectorSecurity.MaskMrn(null, true));
        }

        private const string Msg = "MSH|^~\\&|EHR|HOSP|CC|CCF|20251027||ADT^A01|MSG1|P|2.5\rPID|1||MRN5010^^^FAC^MR||DOE^JOHN||19800515|M|||1 Main St";

        [Fact]
        public void RedactSnippet_masks_patient_fields_when_masking_is_on()
        {
            var s = ConnectorSecurity.RedactSnippet(Msg, true);
            Assert.Contains("***5010", s);
            Assert.DoesNotContain("DOE", s);
            Assert.DoesNotContain("19800515", s);
            Assert.DoesNotContain("Main St", s);
            Assert.Contains("MSH|", s);
        }

        [Fact]
        public void RedactSnippet_leaves_the_message_alone_when_masking_is_off_and_cuts_to_500()
        {
            Assert.Contains("DOE^JOHN", ConnectorSecurity.RedactSnippet(Msg, false));
            Assert.Equal(500, ConnectorSecurity.RedactSnippet(new string('A', 900), false).Length);
        }

        [Theory]
        [InlineData("169.254.169.254")]   // cloud metadata
        [InlineData("0.0.0.0")]
        [InlineData("224.0.0.1")]         // multicast
        [InlineData("fe80::1")]           // link-local only
        [InlineData("")]
        public void CheckHost_blocks_forbidden_targets(string host)
            => Assert.NotNull(ConnectorSecurity.CheckHost(host));

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("10.0.0.5")]
        [InlineData("192.168.1.20")]
        [InlineData("8.8.8.8")]
        public void CheckHost_allows_normal_addresses(string host)
            => Assert.Null(ConnectorSecurity.CheckHost(host));

        private static IConfiguration Cfg(params string[] roots)
        {
            var d = new Dictionary<string, string?>();
            for (int i = 0; i < roots.Length; i++) d[$"Security:AllowedFolderRoots:{i}"] = roots[i];
            return new ConfigurationBuilder().AddInMemoryCollection(d).Build();
        }

        [Fact]
        public void CheckFolder_requires_a_full_path()
        {
            var err = ConnectorSecurity.CheckFolder(Cfg(), "data\\in", out _);
            Assert.NotNull(err);
            Assert.Contains("full path", err);
        }

        [Fact]
        public void CheckFolder_allows_anything_when_no_roots_are_configured()
        {
            Assert.Null(ConnectorSecurity.CheckFolder(Cfg(), Path.Combine(Path.GetTempPath(), "cc_any"), out _));
        }

        [Fact]
        public void CheckFolder_keeps_jobs_inside_the_allowed_roots()
        {
            var root = Path.Combine(Path.GetTempPath(), "cc_root");
            Assert.Null(ConnectorSecurity.CheckFolder(Cfg(root), Path.Combine(root, "in"), out _));
            Assert.NotNull(ConnectorSecurity.CheckFolder(Cfg(root), Path.Combine(Path.GetTempPath(), "elsewhere"), out _));
            // a ..\ trick must not escape the root
            Assert.NotNull(ConnectorSecurity.CheckFolder(Cfg(root), Path.Combine(root, "..", "evil"), out _));
        }
    }

    public class LogRangeTests
    {
        [Theory]
        [InlineData(null, "today")]
        [InlineData("bogus", "today")]
        [InlineData("7D", "7d")]
        [InlineData(" all ", "all")]
        public void Normalize_accepts_known_ranges_only(string? input, string expected)
            => Assert.Equal(expected, LogRange.Normalize(input));

        [Fact]
        public void Since_goes_back_the_right_distance()
        {
            var d = DateTime.UtcNow - LogRange.Since("7d");
            Assert.InRange(d.TotalDays, 6.99, 7.01);
        }
    }
}
