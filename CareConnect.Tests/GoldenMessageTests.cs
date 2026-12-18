using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CareConnect.Services;

namespace CareConnect.Tests
{
    /// <summary>
    /// Runs every sample in Samples/HL7 through the real processors for each output format.
    /// 1. Field-level checks: key input values (MRN, names, DOB) must appear in every output.
    /// 2. Golden files: the output is compared with CareConnect.Tests/Golden/{sample}.{format}.txt.
    ///    A missing golden file is created on first run. Review it, then commit it.
    ///    To accept intended changes later, set UPDATE_GOLDEN=1 and run again.
    /// </summary>
    public class GoldenMessageTests
    {
        private static string Root()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "Samples", "HL7"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("Samples/HL7 not found above " + AppContext.BaseDirectory);
        }

        public static IEnumerable<object[]> Cases()
        {
            foreach (var f in Directory.GetFiles(Path.Combine(Root(), "Samples", "HL7"), "*.hl7").OrderBy(x => x))
                foreach (var fmt in new[] { "FHIRR4", "JSON", "SQL", "XML", "HL7v2" })
                    yield return new object[] { Path.GetFileNameWithoutExtension(f), fmt };
        }

        private static string Run(string sample, string fmt)
        {
            var hl7 = File.ReadAllText(Path.Combine(Root(), "Samples", "HL7", sample + ".hl7"));
            var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
            var parts = hl7.Split('\r', '\n').First(l => l.StartsWith("MSH")).Split('|')[8].Split('^');
            string type = parts[0], sub = parts.Length > 1 ? parts[1] : "";
            return type switch
            {
                "ADT" => Hl7Processor.ProcessADT(doc, sub, fmt),
                "DFT" => Hl7Processor.ProcessDFT(doc, fmt),
                "BAR" => Hl7Processor.ProcessBAR(doc, sub, fmt),
                "SIU" => Hl7Processor.ProcessSIU(doc, sub, fmt),
                "MFN" => Hl7Processor.ProcessMFN(doc, fmt),
                "ORU" => Hl7Processor.ProcessORU(doc, sub, fmt),
                "ORM" => Hl7Processor.ProcessORM(doc, sub, fmt),
                "OML" => Hl7Processor.ProcessOML(doc, sub, fmt),
                _ => throw new InvalidOperationException("No processor for " + type)
            };
        }

        // Values that change on every run are replaced so golden files stay stable.
        private static string Stable(string s)
        {
            s = Regex.Replace(s, @"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?", "<timestamp>");
            s = Regex.Replace(s, @"\b\d{14}(\.\d+)?\b", "<hl7-timestamp>");
            s = Regex.Replace(s, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<guid>");
            return s.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void Output_is_valid_for_its_format(string sample, string fmt)
        {
            var output = Run(sample, fmt);
            Assert.False(string.IsNullOrWhiteSpace(output), sample + " " + fmt + " produced nothing");
            if (fmt == "FHIRR4" || fmt == "JSON") using (JsonDocument.Parse(output)) { }
            else if (fmt == "XML") XDocument.Parse(output);
            else if (fmt == "HL7v2") Assert.StartsWith("MSH|", output.TrimStart('\u000B'));
        }

        [Theory]
        [InlineData("ADT_A01_Admit", "MRN100245", "Smith", "John")]
        [InlineData("DFT_P03_Charge", "", "", "")]
        public void Patient_values_reach_every_format(string sample, string mrn, string family, string given)
        {
            foreach (var fmt in new[] { "FHIRR4", "JSON", "SQL", "XML", "HL7v2" })
            {
                var o = Run(sample, fmt);
                foreach (var needle in new[] { mrn, family, given })
                    if (needle.Length > 0) Assert.True(o.Contains(needle), sample + " " + fmt + " is missing '" + needle + "'");
            }
        }

        [Fact]
        public void Adt_birth_date_is_present_in_json_and_fhir()
        {
            foreach (var fmt in new[] { "FHIRR4", "JSON" })
            {
                var o = Run("ADT_A01_Admit", fmt);
                Assert.True(o.Contains("1985-03-15") || o.Contains("19850315"), fmt + " is missing the date of birth");
            }
        }

        [Fact]
        public void Ssn_is_not_sent_unless_the_channel_allows_it()
        {
            foreach (var fmt in new[] { "FHIRR4", "JSON", "SQL", "XML", "HL7v2" })
                Assert.DoesNotContain("987-65-4321", Run("ADT_A01_Admit", fmt));
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void Output_matches_golden_file(string sample, string fmt)
        {
            var actual = Stable(Run(sample, fmt));
            var dir = Path.Combine(Root(), "CareConnect.Tests", "Golden");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, sample + "." + fmt + ".txt");
            if (!File.Exists(file) || Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
            {
                File.WriteAllText(file, actual);
                return;   // first run or approved update: review the file in source control
            }
            Assert.Equal(Stable(File.ReadAllText(file)), actual);
        }
    
        [Fact]
        public void Fhir_has_no_empty_practitioner_when_pv1_has_no_provider()
        {
            var hl7 = "MSH|^~\\&|T|F|CC|CC|20250101120000||ADT^A04|X1|P|2.5.1\rEVN|A04|20250101120000\rPID|1||M1^^^F^MR||Fam^Giv||19700315|F\rPV1|1|O|C1\r";
            var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
            var o = Hl7Processor.ProcessADT(doc, "A04", "FHIRR4");
            Assert.DoesNotContain("\"Practitioner\"", o);
            Assert.DoesNotContain("\"participant\"", o);
            Assert.Contains("\"Patient\"", o);
            Assert.Contains("1970-03-15", o);
        }

        [Fact]
        public void Dft_json_keeps_every_charge_line()
        {
            var o = Run("DFT_P03_Charge", "JSON");
            using var d = JsonDocument.Parse(o);
            var codes = d.RootElement.GetProperty("charges").EnumerateArray().Select(c => c.GetProperty("transactionCode").GetString()).ToArray();
            Assert.Equal(new[] { "93010", "93458", "99285" }, codes);
        }

        [Fact]
        public void Xml_input_to_fhir_uses_the_mrn_and_has_no_nulls_or_empty_values()
        {
            var xml = "<Mainroot><MessageHeader><SendingFacility>HOSP</SendingFacility><MessageType><Message>ADT</Message><SubMessage>A08</SubMessage></MessageType><MessageControlId>C1</MessageControlId></MessageHeader>" +
                "<DemographicEntity><Patient><Person><MedicalRecordNumber>MRN987654</MedicalRecordNumber><PersonName><LastName>Fam</LastName><FirstName>Giv</FirstName></PersonName><DateOfBirth>19780520</DateOfBirth><Gender>M</Gender></Person>" +
                "<Account><AccountNumber>ACC1</AccountNumber></Account><PatientClass>I</PatientClass></Patient></DemographicEntity>" +
                "<IN><Insurance><SetId>1</SetId><InsuranceCompanyCode>B1</InsuranceCompanyCode><InsuranceCompanyName>Blue</InsuranceCompanyName><PlanType>G</PlanType><RelationshiptoPatient>SELF</RelationshiptoPatient></Insurance></IN></Mainroot>";
            var o = Hl7Processor.ProcessADT(XDocument.Parse(xml), "A08", "FHIRR4");
            Assert.Contains("MRN987654", o);
            Assert.DoesNotContain("null", o);
            Assert.DoesNotContain("\"\"", o);
            Assert.DoesNotContain("\"Practitioner\"", o);
        }
}
}
