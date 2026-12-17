using System.Text.Json.Nodes;
using CareConnect.Models;
using CareConnect.Services;

namespace CareConnect.Tests
{
    public class MappingOverlayTests
    {
        private const string Hl7 =
            "MSH|^~\\&|EPIC|RCH|CC|RCH|20241115083045||ADT^A01|MSG1|P|2.5.1\r" +
            "PID|1||MRN100245^^^RCH^MR||Smith^John^Michael||19850315|M|||123 Maple St^^Albany^NY^12207\r";

        [Theory]
        [InlineData("19850315", "YYYYMMDD→YYYY-MM-DD", "1985-03-15")]
        [InlineData("19850315", "YYYYMMDD->YYYY-MM-DD", "1985-03-15")]
        [InlineData("20241115083045", "YYYYMMDDHHmmss→YYYY-MM-DD", "2024-11-15")]
        [InlineData("M", "M→male, F→female", "male")]
        [InlineData("F", "M→male, F→female", "female")]
        [InlineData("m", "M→male, F→female", "male")]
        [InlineData("U", "M→male, F→female", "U")]           // no match: unchanged
        [InlineData("  x  ", "trim", "x")]
        [InlineData("abc", "upper", "ABC")]
        [InlineData("ABC", "lower", "abc")]
        [InlineData("", "default=unknown", "unknown")]
        [InlineData("M", "default=unknown", "M")]
        [InlineData("anything", "", "anything")]
        public void Rules_apply(string input, string rule, string expected)
            => Assert.Equal(expected, MappingRules.Apply(input, rule, out _));

        [Fact]
        public void Bad_date_is_reported_and_value_kept()
        {
            var v = MappingRules.Apply("notadate", "YYYYMMDD→YYYY-MM-DD", out var problems);
            Assert.Equal("notadate", v);
            Assert.Single(problems);
        }

        [Fact]
        public void Unknown_rule_is_reported()
        {
            MappingRules.Apply("x", "frobnicate", out var problems);
            Assert.Single(problems);
        }

        [Theory]
        [InlineData("PID.3.1", "MRN100245")]
        [InlineData("PID-3-1", "MRN100245")]
        [InlineData("PID.5.1", "Smith")]
        [InlineData("PID.5.2", "John")]
        [InlineData("PID.7", "19850315")]
        [InlineData("PID.8", "M")]
        [InlineData("PID.11.3", "Albany")]
        [InlineData("MSH.9.2", "A01")]
        [InlineData("MSH.10", "MSG1")]
        [InlineData("PID.5.9", "")]     // component missing
        [InlineData("PV1.3", "")]       // segment missing
        public void Source_paths_read_the_right_value(string path, string expected)
            => Assert.Equal(expected, Hl7SourcePath.Get(Hl7SourcePath.Index(Hl7), path));

        [Theory]
        [InlineData("Patient/MRN")]
        [InlineData("PID")]
        [InlineData("PID.x")]
        [InlineData("")]
        public void Bad_source_paths_return_null(string path)
            => Assert.Null(Hl7SourcePath.Get(Hl7SourcePath.Index(Hl7), path));

        [Fact]
        public void Target_path_creates_nested_objects_and_lists()
        {
            var root = new JsonObject();
            Assert.True(JsonTargetPath.TrySet(root, "a.b[1].c", "v", out _));
            Assert.Equal("v", root["a"]!["b"]![1]!["c"]!.GetValue<string>());
            Assert.Null(root["a"]!["b"]![0]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("a..b")]
        [InlineData("a[x]")]
        [InlineData("[0].a")]
        public void Bad_target_paths_are_refused(string path)
            => Assert.False(JsonTargetPath.TrySet(new JsonObject(), path, "v", out var err) || err == "");

        [Fact]
        public void Overlay_sets_replaces_and_keeps_other_fields()
        {
            var json = "{\"patient\":{\"gender\":\"M\",\"keep\":\"yes\"}}";
            var maps = new[]
            {
                new FieldMapping { SourceField = "PID.8", TargetField = "patient.gender", TransformRule = "M→male, F→female", SortOrder = 0 },
                new FieldMapping { SourceField = "PID.7", TargetField = "patient.birthDate", TransformRule = "YYYYMMDD→YYYY-MM-DD", SortOrder = 1 },
                new FieldMapping { SourceField = "PID.5.1", TargetField = "patient.name[0].family", SortOrder = 2 },
            };
            var outJson = MappingOverlay.Apply(json, Hl7, maps, out var notes);
            var o = JsonNode.Parse(outJson)!;
            Assert.Empty(notes);
            Assert.Equal("male", o["patient"]!["gender"]!.GetValue<string>());
            Assert.Equal("1985-03-15", o["patient"]!["birthDate"]!.GetValue<string>());
            Assert.Equal("Smith", o["patient"]!["name"]![0]!["family"]!.GetValue<string>());
            Assert.Equal("yes", o["patient"]!["keep"]!.GetValue<string>());
        }

        [Fact]
        public void Empty_source_never_blanks_an_existing_field()
        {
            var json = "{\"x\":\"keep\"}";
            var maps = new[] { new FieldMapping { SourceField = "PV1.3", TargetField = "x" } };
            var o = JsonNode.Parse(MappingOverlay.Apply(json, Hl7, maps, out _))!;
            Assert.Equal("keep", o["x"]!.GetValue<string>());
        }

        [Fact]
        public void Default_rule_fills_an_empty_source()
        {
            var maps = new[] { new FieldMapping { SourceField = "PV1.3", TargetField = "ward", TransformRule = "default=unknown" } };
            var o = JsonNode.Parse(MappingOverlay.Apply("{}", Hl7, maps, out _))!;
            Assert.Equal("unknown", o["ward"]!.GetValue<string>());
        }

        [Fact]
        public void Xml_style_source_rows_are_ignored()
        {
            var maps = new[] { new FieldMapping { SourceField = "Patient/MRN", TargetField = "x" } };
            var outJson = MappingOverlay.Apply("{\"a\":1}", Hl7, maps, out var notes);
            Assert.Empty(notes);
            Assert.DoesNotContain("\"x\"", outJson);
        }

        [Fact]
        public void Non_json_output_is_left_alone_with_a_note()
        {
            var maps = new[] { new FieldMapping { SourceField = "PID.8", TargetField = "g" } };
            var o = MappingOverlay.Apply("MSH|not json", Hl7, maps, out var notes);
            Assert.Equal("MSH|not json", o);
            Assert.Single(notes);
        }
    }
}
