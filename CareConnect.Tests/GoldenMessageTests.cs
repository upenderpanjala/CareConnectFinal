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
        public void Adt_json_keeps_visit_insurance_and_diagnosis()
        {
            using var d = JsonDocument.Parse(Run("ADT_A01_Admit", "JSON"));
            var r = d.RootElement;
            var visit = r.GetProperty("visit");
            Assert.Equal("I", visit.GetProperty("patientClass").GetString());                       // PV1-2
            Assert.Contains("3N", visit.GetProperty("assignedLocation").GetString());                // PV1-3
            Assert.Equal("JDOE", visit.GetProperty("attendingDoctor").GetProperty("code").GetString());   // PV1-7
            Assert.Contains("chest pain", visit.GetProperty("admitReasonText").GetString());          // PV2-3
            Assert.Equal("BCBS", r.GetProperty("insurance")[0].GetProperty("companyCode").GetString()); // IN1
            Assert.Equal("I21.3", r.GetProperty("diagnoses")[0].GetProperty("code").GetString());    // DG1
        }

        [Fact]
        public void Siu_json_keeps_visit_and_resources()
        {
            using var d = JsonDocument.Parse(Run("SIU_S12_Schedule", "JSON"));
            var r = d.RootElement;
            Assert.Equal("O", r.GetProperty("visit").GetProperty("patientClass").GetString());                 // PV1-2
            Assert.Contains("Cardiology Follow-up", r.GetProperty("services")[0].GetProperty("name").GetString()); // AIS
            Assert.Equal("CARD", r.GetProperty("locations")[0].GetProperty("pointOfCare").GetString());         // AIL
            Assert.Equal("JDOE", r.GetProperty("personnel")[0].GetProperty("code").GetString());                // AIP
        }

        [Fact]
        public void Dft_json_keeps_visit_diagnosis_and_charge_detail()
        {
            using var d = JsonDocument.Parse(Run("DFT_P03_Charge", "JSON"));
            var r = d.RootElement;
            Assert.Equal("I", r.GetProperty("visit").GetProperty("patientClass").GetString());                  // PV1-2
            Assert.Equal("I21.3", r.GetProperty("diagnoses")[0].GetProperty("code").GetString());               // DG1-3
            var c = r.GetProperty("charges")[0];
            Assert.Contains("Electrocardiogram", c.GetProperty("description").GetString());                     // FT1-7.2
            Assert.Equal("1", c.GetProperty("quantity").GetString());                                           // FT1-10
            Assert.True(c.GetProperty("fields").GetArrayLength() >= 20);                                        // every FT1 field kept
        }

        [Fact]
        public void Oru_json_keeps_visit_order_context_and_patient_address()
        {
            using var d = JsonDocument.Parse(Run("ORU_R01_Results", "JSON"));
            var r = d.RootElement;
            Assert.Equal("I", r.GetProperty("visit").GetProperty("patientClass").GetString());                  // PV1-2
            Assert.Equal("RE", r.GetProperty("context").GetProperty("orderControl").GetString());               // ORC-1
            Assert.Equal("JDOE", r.GetProperty("context").GetProperty("orderingProvider").GetProperty("code").GetString()); // ORC-12
            Assert.Equal("Albany", r.GetProperty("patient").GetProperty("detail").GetProperty("address").GetProperty("city").GetString()); // PID-11
        }

        [Fact]
        public void Mfn_json_keeps_every_staff_master_segment()
        {
            using var d = JsonDocument.Parse(Run("MFN_M02_Staff", "JSON"));
            var names = d.RootElement.GetProperty("segments").EnumerateArray().Select(s => s.GetProperty("segment").GetString()).ToList();
            foreach (var s in new[] { "MFI", "MFE", "STF", "PRA", "LAN", "EDU", "CER" }) Assert.Contains(s, names);
        }

        [Fact]
        public void Json_and_sql_keep_every_source_segment()
        {
            foreach (var sample in new[] { "ADT_A01_Admit", "DFT_P03_Charge", "ORU_R01_Results", "MFN_M02_Staff", "SIU_S12_Schedule" })
            {
                var hl7 = File.ReadAllText(Path.Combine(Root(), "Samples", "HL7", sample + ".hl7"));
                var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
                var expected = hl7.Split('\r', '\n').Where(l => l.Length > 3).Select(l => l[..3]).ToList();
                using var j = JsonDocument.Parse(Hl7Processor.EnrichJson(Run(sample, "JSON"), doc));
                var got = j.RootElement.GetProperty("segmentOrder").EnumerateArray().Select(s => s.GetString()).ToList();
                Assert.Equal(expected, got);   // same segments, same count, same order
                Assert.Contains("MessageSegments", Hl7Processor.EnrichSql(Run(sample, "SQL"), doc, sample[..3]));
            }
        }

        [Fact]
        public void Json_source_tree_keeps_every_in1_field()
        {
            var hl7 = File.ReadAllText(Path.Combine(Root(), "Samples", "HL7", "ADT_A01_Admit.hl7"));
            var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
            var j = Hl7Processor.EnrichJson(Run("ADT_A01_Admit", "JSON"), doc);
            foreach (var v in new[] { "PO Box 100", "(800)555-0100", "20240101", "20241231", "MBR100245" })   // IN1-5, 7, 13, 14, 39
                Assert.Contains(v, j);
            Assert.Contains("MBR100245", Hl7Processor.EnrichSql(Run("ADT_A01_Admit", "SQL"), doc, "ADT"));
        }

        [Fact]
        public void Json_segments_use_hl7_names_not_positions()
        {
            var hl7 = File.ReadAllText(Path.Combine(Root(), "Samples", "HL7", "DFT_P03_Charge.hl7"));
            var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
            using var j = JsonDocument.Parse(Hl7Processor.EnrichJson(Run("DFT_P03_Charge", "JSON"), doc));
            var segs = j.RootElement.GetProperty("segments");
            Assert.Equal("BILLING", segs.GetProperty("MSH").GetProperty("sendingApplication").GetProperty("namespaceId").GetString());     // MSH-3
            Assert.Equal("Smith", segs.GetProperty("PID").GetProperty("patientName").GetProperty("familyName").GetString());               // PID-5.1
            Assert.Equal(JsonValueKind.Array, segs.GetProperty("FT1").ValueKind);                                                         // repeating segment: always a list
            Assert.False(j.RootElement.TryGetProperty("source", out _));
            Assert.False(j.RootElement.TryGetProperty("sourceSegments", out _));
            Assert.False(j.RootElement.TryGetProperty("patient", out _));   // one representation: header + segments, no second copy
            Assert.Equal("DFT", j.RootElement.GetProperty("messageType").GetString());
            Assert.Equal("MSG100245010", j.RootElement.GetProperty("controlId").GetString());
            Assert.True(Hl7Processor.TryJsonToEr7(Hl7Processor.EnrichJson(Run("DFT_P03_Charge", "JSON"), doc), out var back));            // JSON as input
            Assert.StartsWith("MSH|^~\\&|BILLING|RCH|CareConnect|RCH|20241115143022||DFT^P03^DFT_P03|MSG100245010", back);
        }

        private static JsonDocument RunFhir(string sample)
        {
            var hl7 = File.ReadAllText(Path.Combine(Root(), "Samples", "HL7", sample + ".hl7"));
            var doc = Hl7Processor.Hl7XmlNormalize(XDocument.Parse(Hl7Processor.Hl7v2ToXml(hl7)));
            return JsonDocument.Parse(Hl7Processor.EnrichFhir(Run(sample, "FHIRR4"), doc, hl7.Split('\r', '\n').First(l => l.StartsWith("MSH")).Split('|')[8].Split('^')[0]));
        }
        private static int Count(JsonDocument d, string rt) =>
            d.RootElement.GetProperty("entry").EnumerateArray().Count(e => e.GetProperty("resource").GetProperty("resourceType").GetString() == rt);

        [Fact]
        public void Fhir_bundles_carry_insurance_diagnosis_charges_and_staff_segments()
        {
            using (var a = RunFhir("ADT_A01_Admit")) { Assert.True(Count(a, "Coverage") >= 1); Assert.True(Count(a, "Condition") >= 1); }
            using (var f = RunFhir("DFT_P03_Charge")) { Assert.Equal(3, Count(f, "ChargeItem")); Assert.True(Count(f, "Condition") >= 1); }
            using (var m = RunFhir("MFN_M02_Staff"))  { Assert.True(Count(m, "Basic") >= 2); }
        }

        [Fact]
        public void Fhir_has_no_nulls_no_caret_text_no_repeated_diagnosis_and_named_segments()
        {
            foreach (var s in new[] { "ADT_A01_Admit", "DFT_P03_Charge", "ORU_R01_Results", "SIU_S12_Schedule", "MFN_M02_Staff" })
            {
                using var d = RunFhir(s);
                var text = d.RootElement.GetRawText();
                Assert.DoesNotContain(":null", text.Replace(" ", ""));
                Assert.DoesNotContain("^", text);
                Assert.DoesNotContain("urn:careconnect:hl7-segment", text);   // the old positional copy
                Assert.Contains("urn:careconnect:hl7:MSH:sendingApplication", text);  // named segment fields
            }
            using var f = RunFhir("DFT_P03_Charge");
            var claim = f.RootElement.GetProperty("entry").EnumerateArray().Select(e => e.GetProperty("resource")).First(r => r.GetProperty("resourceType").GetString() == "Claim");
            Assert.Equal(1, claim.GetProperty("diagnosis").GetArrayLength());
            using var a = RunFhir("ADT_A01_Admit");
            Assert.Equal(1, Count(a, "Coverage"));
        }

        [Fact]
        public void Dft_json_keeps_every_charge_line()
        {
            var o = Run("DFT_P03_Charge", "JSON");
            using var d = JsonDocument.Parse(o);
            var codes = d.RootElement.GetProperty("charges").EnumerateArray().Select(c => c.GetProperty("transactionCode").GetString()).ToArray();
            Assert.Equal(new[] { "93010", "93458", "99285" }, codes);
            var amounts = d.RootElement.GetProperty("charges").EnumerateArray().Select(c => c.GetProperty("amount").GetString()).ToArray();
            Assert.Equal(new[] { "325.00", "4850.00", "750.00" }, amounts);
        }

        [Theory]
        [InlineData("ORM_O01_Order", "JSON")]
        [InlineData("ORM_O01_Order", "FHIRR4")]
        [InlineData("ORM_O01_Order", "SQL")]
        [InlineData("ORM_O01_Order", "HL7v2")]
        [InlineData("OML_O21_LabOrder", "JSON")]
        [InlineData("OML_O21_LabOrder", "FHIRR4")]
        [InlineData("OML_O21_LabOrder", "SQL")]
        [InlineData("OML_O21_LabOrder", "HL7v2")]
        public void Orders_keep_every_ordered_test(string sample, string format)
        {
            var o = Run(sample, format);
            // the samples carry three orders each; every one must survive every output format
            if (sample.StartsWith("ORM")) { Assert.Contains("85025", o); Assert.Contains("80053", o); Assert.Contains("83840", o); }
            else                          { Assert.Contains("49765-1", o); Assert.Contains("2823-3", o); Assert.Contains("6690-2", o); }
        }

        [Fact]
        public void Oml_json_pairs_each_order_with_its_own_specimen()
        {
            using var d = JsonDocument.Parse(Run("OML_O21_LabOrder", "JSON"));
            var orders = d.RootElement.GetProperty("orders").EnumerateArray().ToArray();
            Assert.Equal(3, orders.Length);
            Assert.Equal("SPEC100245001", orders[0].GetProperty("specimen").GetProperty("id").GetString());
            Assert.Equal("SPEC100245003", orders[2].GetProperty("specimen").GetProperty("id").GetString());
        }

        [Fact]
        public void Oru_json_groups_results_under_their_own_order_and_keeps_the_comments()
        {
            using var d = JsonDocument.Parse(Run("ORU_R01_Results", "JSON"));
            var orders = d.RootElement.GetProperty("orders").EnumerateArray().ToArray();
            Assert.Equal(2, orders.Length);
            Assert.Equal(4, orders[0].GetProperty("observations").GetArrayLength());
            Assert.Equal(2, orders[1].GetProperty("observations").GetArrayLength());
            var obs = d.RootElement.GetProperty("observations").EnumerateArray().ToArray();
            Assert.Contains("Troponin", obs[^1].GetProperty("comment").GetString());
        }

        [Fact]
        public void Oru_fhir_has_one_diagnostic_report_per_order()
        {
            using var d = JsonDocument.Parse(Run("ORU_R01_Results", "FHIRR4"));
            var reports = d.RootElement.GetProperty("entry").EnumerateArray()
                .Select(e => e.GetProperty("resource"))
                .Where(r => r.GetProperty("resourceType").GetString() == "DiagnosticReport").ToArray();
            Assert.Equal(2, reports.Length);
            Assert.Equal(4, reports[0].GetProperty("result").GetArrayLength());
            Assert.Equal(2, reports[1].GetProperty("result").GetArrayLength());
            var ids = d.RootElement.GetProperty("entry").EnumerateArray()
                .Select(e => e.GetProperty("resource"))
                .Where(r => r.GetProperty("resourceType").GetString() == "Observation")
                .Select(r => r.GetProperty("id").GetString()).ToArray();
            Assert.Equal(ids.Length, ids.Distinct().Count());   // results of different orders must not share an id
        }

        [Fact]
        public void Bar_json_has_visit_dates_insurance_diagnoses_and_procedures()
        {
            using var d = JsonDocument.Parse(Run("BAR_P01_Billing", "JSON"));
            var r = d.RootElement;
            Assert.Equal("20241115083000", r.GetProperty("visit").GetProperty("admitDateTime").GetString());
            Assert.Equal("20241117070000", r.GetProperty("visit").GetProperty("dischargeDateTime").GetString());
            Assert.Equal("Blue Cross Blue Shield of New York", r.GetProperty("insurance").GetProperty("name").GetString());
            Assert.Equal(2, r.GetProperty("diagnoses").GetArrayLength());
            Assert.Equal(2, r.GetProperty("procedures").GetArrayLength());
        }

        [Fact]
        public void Siu_json_carries_status_end_time_and_location()
        {
            using var d = JsonDocument.Parse(Run("SIU_S12_Schedule", "JSON"));
            var a = d.RootElement.GetProperty("appointment");
            Assert.Equal("BOOKED", a.GetProperty("status").GetString());
            Assert.Equal("20241122110000", a.GetProperty("endTime").GetString());
            Assert.Equal("RCH", a.GetProperty("facilityCode").GetString());
        }

        [Fact]
        public void Mfn_json_has_the_phone_number()
        {
            using var d = JsonDocument.Parse(Run("MFN_M02_Staff", "JSON"));
            Assert.Equal("518-5550300", d.RootElement.GetProperty("phone").GetString());
            Assert.Equal("CARD", d.RootElement.GetProperty("department").GetString());
            Assert.Equal("CARDIOLOGY", d.RootElement.GetProperty("specialty").GetString());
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

        [Fact]
        public void Xml_input_to_fhir_keeps_marital_status_name_prefix_suffix_and_work_phone()
        {
            var xml = "<Mainroot><MessageHeader><SendingFacility>HOSP</SendingFacility><MessageType><Message>ADT</Message><SubMessage>A08</SubMessage></MessageType><MessageControlId>C1</MessageControlId></MessageHeader>" +
                "<DemographicEntity><Patient><Person><MedicalRecordNumber>MRN1</MedicalRecordNumber><PersonName><LastName>Fam</LastName><FirstName>Giv</FirstName><suffix>Jr</suffix><Prefix>Mr</Prefix></PersonName><DateOfBirth>19780520</DateOfBirth><Gender>M</Gender>" +
                "<PersonPhoneNumber><Number>2175558765</Number></PersonPhoneNumber><PersonPhoneNumber><Number>2175559900</Number></PersonPhoneNumber></Person>" +
                "<MaritalStatus>M</MaritalStatus><Account><AccountNumber>ACC1</AccountNumber></Account><PatientClass>I</PatientClass></Patient></DemographicEntity></Mainroot>";
            using var d = JsonDocument.Parse(Hl7Processor.ProcessADT(XDocument.Parse(xml), "A08", "FHIRR4"));
            var pat = d.RootElement.GetProperty("entry").EnumerateArray().Select(e => e.GetProperty("resource"))
                .First(r => r.GetProperty("resourceType").GetString() == "Patient");
            Assert.Equal("M", pat.GetProperty("maritalStatus").GetProperty("coding")[0].GetProperty("code").GetString());
            Assert.Equal("Mr", pat.GetProperty("name")[0].GetProperty("prefix")[0].GetString());
            Assert.Equal("Jr", pat.GetProperty("name")[0].GetProperty("suffix")[0].GetString());
            Assert.Contains(pat.GetProperty("telecom").EnumerateArray(), t => t.GetProperty("use").GetString() == "work");
        }
}
}
