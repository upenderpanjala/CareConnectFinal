using CareConnect.Services;

namespace CareConnect.Tests
{
    public class SchemaDrafterTests
    {
        [Theory]
        [InlineData("42", "integer")]
        [InlineData("-5", "integer")]
        [InlineData("3.14", "decimal")]
        [InlineData("0.5", "decimal")]
        [InlineData("0123", "string")]                    // leading zero: a code, not a number
        [InlineData("12345678901234567890", "string")]    // too long to be a safe number (phone, MRN)
        [InlineData("2026-12-13", "date")]
        [InlineData("2026-12-13T10:30:00", "datetime")]
        [InlineData("true", "boolean")]
        [InlineData("abc", "string")]
        [InlineData("", "string")]
        public void InferType_guesses_the_right_type(string value, string expected)
            => Assert.Equal(expected, SchemaDrafter.InferType(value));

        [Theory]
        [InlineData("name.first", "name_first")]
        [InlineData("items[0].code", "items_code")]
        [InlineData("1st value", "C_1st_value")]
        [InlineData("***", "Column")]
        public void ToDbColumn_makes_a_safe_column_name(string name, string expected)
            => Assert.Equal(expected, SchemaDrafter.ToDbColumn(name));

        [Fact]
        public void Unify_widens_mixed_numbers_and_falls_back_to_text()
        {
            Assert.Equal("decimal", SchemaDrafter.Unify(new[] { "integer", "decimal", "integer" }));
            Assert.Equal("string", SchemaDrafter.Unify(new[] { "integer", "string" }));
            Assert.Equal("date", SchemaDrafter.Unify(new[] { "date", "date" }));
        }

        [Fact]
        public void Empty_sample_gives_no_fields()
        {
            var r = SchemaDrafter.Draft("   ");
            Assert.Empty(r.Fields);
            Assert.NotEmpty(r.Notes);
        }

        [Fact]
        public void Json_record_gives_typed_flattened_fields()
        {
            var r = SchemaDrafter.Draft("{\"JobId\":\"BJ-1\",\"Amount\":250.5,\"Qty\":3,\"Active\":true,\"Posted\":\"2026-12-13\",\"Patient\":{\"Name\":\"A\"}}");
            Assert.Equal("json", r.Format);
            Assert.Equal("string", r.Fields.Single(f => f.Name == "JobId").Type);
            Assert.Equal("decimal", r.Fields.Single(f => f.Name == "Amount").Type);
            Assert.Equal("integer", r.Fields.Single(f => f.Name == "Qty").Type);
            Assert.Equal("boolean", r.Fields.Single(f => f.Name == "Active").Type);
            Assert.Equal("date", r.Fields.Single(f => f.Name == "Posted").Type);
            Assert.Equal("Patient_Name", r.Fields.Single(f => f.Name == "Patient.Name").DbCol);
        }

        [Fact]
        public void Json_list_envelope_uses_the_first_record()
        {
            var r = SchemaDrafter.Draft("{\"data\":[{\"a\":1},{\"a\":2}]}");
            var f = Assert.Single(r.Fields);
            Assert.Equal("a", f.Name);
            Assert.Equal("integer", f.Type);
        }

        [Fact]
        public void Broken_json_gives_a_message_and_no_fields()
        {
            var r = SchemaDrafter.Draft("{\"a\":");
            Assert.Empty(r.Fields);
            Assert.Contains("not valid JSON", r.Notes[0]);
        }

        [Fact]
        public void Csv_gets_types_from_all_rows_and_required_from_complete_columns()
        {
            var r = SchemaDrafter.Draft("JobId,Amount,Status\nBJ-1,10,NEW\nBJ-2,20.5,NEW\nBJ-3,5,OLD");
            Assert.Equal("delimited", r.Format);
            Assert.Equal("decimal", r.Fields.Single(f => f.Name == "Amount").Type);
            Assert.True(r.Fields.Single(f => f.Name == "JobId").Required);
        }

        [Fact]
        public void Pipe_delimited_is_recognised()
        {
            var r = SchemaDrafter.Draft("a|b|c\n1|2|3");
            Assert.Equal(3, r.Fields.Count);
            Assert.Equal("integer", r.Fields[0].Type);
        }

        [Fact]
        public void Duplicate_headers_get_unique_names_and_columns()
        {
            var r = SchemaDrafter.Draft("a,a\n1,2");
            Assert.Equal(new[] { "a", "a2" }, r.Fields.Select(f => f.Name).ToArray());
            Assert.Equal(new[] { "a", "a2" }, r.Fields.Select(f => f.DbCol).ToArray());
        }

        [Fact]
        public void Text_that_is_not_a_sample_is_refused()
        {
            Assert.Empty(SchemaDrafter.Draft("hello").Fields);
        }

        private const string Adt =
            "MSH|^~\\&|EHR|HOSP|CC|CCF|20251027143000||ADT^A01|MSG0001|P|2.5\r" +
            "EVN|A01|20251027143000\r" +
            "PID|1||MRN5010^^^FAC^MR||DOE^JOHN||19800515|M|||1 Main St\r" +
            "PV1|1|I|ICU^101";

        [Fact]
        public void Hl7_message_gives_named_typed_fields()
        {
            var r = SchemaDrafter.Draft(Adt);
            Assert.Equal("hl7", r.Format);
            Assert.Equal("ADT^A01", r.Fields.Single(f => f.Name == "MessageType").Sample);
            Assert.True(r.Fields.Single(f => f.Name == "MessageControlId").Required);
            var when = r.Fields.Single(f => f.Name == "MessageDateTime");
            Assert.Equal("datetime", when.Type);
            Assert.Equal("2025-10-27T14:30:00", when.Sample);
            Assert.Equal("date", r.Fields.Single(f => f.Name == "DateOfBirth").Type);
        }

        [Fact]
        public void Hl7_patient_details_are_never_kept_as_sample_values()
        {
            var r = SchemaDrafter.Draft(Adt);
            Assert.Equal("", r.Fields.Single(f => f.Name == "PatientMRN").Sample);
            Assert.True(r.Fields.Single(f => f.Name == "PatientMRN").Required);
            foreach (var f in r.Fields)
            {
                Assert.DoesNotContain("DOE", f.Sample);
                Assert.DoesNotContain("MRN5010", f.Sample);
                Assert.DoesNotContain("1980", f.Sample);
                Assert.DoesNotContain("Main St", f.Sample);
            }
            Assert.Contains(r.Notes, n => n.Contains("Patient details"));
        }
    
        [Theory]
        [InlineData("Id~Name~Amount\n1~Ann~10.5\n2~Bob~7\n3~Cy~9", "~")]
        [InlineData("Id]Name]Amount\n1]Ann]10.5\n2]Bob]7\n3]Cy]9", "]")]
        [InlineData("Id;Name;Amount\n1;Ann;10.5\n2;Bob;7\n3;Cy;9", ";")]
        [InlineData("Id-Name-Amount\n1-Ann-10.5\n2-Bob-7\n3-Cy-9", "-")]      // '-' only when typed
        [InlineData("Id~~Name~~Amount\n1~~Ann~~10.5\n2~~Bob~~7\n3~~Cy~~9", "~~")] // more than one character
        public void Delimited_samples_with_any_separator(string sample, string sep)
        {
            var r = SchemaDrafter.Draft(sample, sep);
            Assert.Equal(new[] { "Id", "Name", "Amount" }, r.Fields.Select(f => f.Name).ToArray());
            Assert.Equal("decimal", r.Fields[2].Type);
        }

        [Fact]
        public void Separator_is_detected_without_being_typed()
        {
            var r = SchemaDrafter.Draft("Id~Name\n1~Ann\n2~Bob");
            Assert.Equal(2, r.Fields.Count);
        }

        [Fact]
        public void File_without_a_header_gets_Field_names_and_keeps_the_first_row()
        {
            var r = SchemaDrafter.Draft("1001~Smith~250.00\n1002~Jones~75.50", "~", hasHeader: false);
            Assert.Equal(new[] { "Field1", "Field2", "Field3" }, r.Fields.Select(f => f.Name).ToArray());
            Assert.Equal("1001", r.Fields[0].Sample);
        }

        [Fact]
        public void Wrong_separator_is_reported()
        {
            var r = SchemaDrafter.Draft("a,b,c\n1,2,3", "~");
            Assert.Empty(r.Fields);
        }
}
}
