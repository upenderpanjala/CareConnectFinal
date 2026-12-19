using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace CareConnect.Services
{
    /// <summary>
    /// Final pass over a FHIR R4 bundle. It fills the mapped resources from the named HL7 segments (Hl7Names), replaces the old
    /// positional source copy with one Basic per segment that keeps every field under its HL7 name, and cleans the bundle:
    /// no nulls, no empty values, no caret/pipe text left in a value.
    /// </summary>
    public static class FhirPolish
    {
        // ── reading the named segments ──
        private static string S(JsonNode? n, params string[] path)
        {
            foreach (var p in path)
            {
                if (n is JsonArray a) n = a.Count > 0 ? a[0] : null;
                n = (n as JsonObject)?[p];
                if (n == null) return "";
            }
            if (n is JsonArray a2) n = a2.Count > 0 ? a2[0] : null;
            if (n is JsonObject o) { var first = o.FirstOrDefault(); return first.Value is JsonValue v ? v.ToString() : ""; }
            return n?.ToString() ?? "";
        }
        private static IEnumerable<JsonObject> Reps(JsonNode? n)
        {
            if (n is JsonArray a) { foreach (var x in a) if (x is JsonObject o) yield return o; }
            else if (n is JsonObject one) yield return one;
        }
        private static IEnumerable<JsonObject> Segments(JsonArray segs, string name) => segs.OfType<JsonObject>().Where(s => (string?)s["segment"] == name);
        private static JsonNode? F(JsonObject seg, string name) => (seg["fields"] as JsonObject)?[name];
        private static string FS(JsonObject seg, string name, params string[] path)
        {
            var n = F(seg, name);
            if (n == null) return "";
            if (path.Length == 0)
            {
                if (n is JsonValue v) return v.ToString();
                return S(n);
            }
            return S(n, path);
        }

        // dates only, like the rest of the FHIR output: a dateTime with a time needs a time zone, which HL7 v2 does not carry here.
        // The full value with its time stays in the named Basic resources.
        private static string Iso(string v)
        {
            v = (v ?? "").Trim();
            return v.Length >= 8 && v.Take(8).All(char.IsDigit) ? $"{v[..4]}-{v[4..6]}-{v[6..8]}" : v;
        }
        private static string PersonText(JsonNode? p)
        {
            var fam = S(p, "familyName"); var giv = S(p, "givenName"); var id = S(p, "idNumber");
            var name = fam.Length > 0 && giv.Length > 0 ? $"{fam}, {giv}" : (fam + giv);
            return id.Length > 0 ? (name.Length > 0 ? $"{name} ({id})" : id) : name;
        }
        private static string LocText(JsonNode? l)
        {
            var parts = new[] { S(l, "pointOfCare"), S(l, "room"), S(l, "bed") }.Where(x => x.Length > 0);
            var t = string.Join(" ", parts); var fac = S(l, "facility");
            return fac.Length > 0 ? (t.Length > 0 ? $"{t} ({fac})" : fac) : t;
        }
        private static JsonObject? FindRes(JsonArray entries, string rt, int nth = 0) =>
            entries.Select(e => e?["resource"] as JsonObject).Where(r => (string?)r?["resourceType"] == rt).Skip(nth).FirstOrDefault();
        private static List<JsonObject> AllRes(JsonArray entries, string rt) =>
            entries.Select(e => e?["resource"] as JsonObject).Where(r => r != null && (string?)r["resourceType"] == rt).Select(r => r!).ToList();

        private static JsonNode J(object o) => JsonSerializer_Node(o);
        private static JsonNode JsonSerializer_Node(object o) => System.Text.Json.JsonSerializer.SerializeToNode(o)!;
        private static void Set(JsonObject r, string k, JsonNode? v) { if (v != null && r[k] == null) r[k] = v; }

        private static JsonObject Cc(string code, string text, string system = "")
        {
            var o = new JsonObject();
            if (code.Length > 0 || system.Length > 0) o["coding"] = new JsonArray(new JsonObject { ["system"] = system, ["code"] = code, ["display"] = text });
            o["text"] = text.Length > 0 ? text : code;
            return o;
        }

        // ── named Basic resources: one per segment, every field under its HL7 name ──
        private static JsonNode? Ext(string url, JsonNode? val)
        {
            if (val == null) return null;
            if (val is JsonArray arr) { var many = new JsonArray(); foreach (var x in arr) { var e = Ext(url, x); if (e != null) many.Add(e); } return many.Count == 0 ? null : many; }
            if (val is JsonObject o)
            {
                var inner = new JsonArray();
                foreach (var kv in o) { var e = Ext(kv.Key, kv.Value); if (e is JsonArray ea) foreach (var x in ea.ToList()) { ea.Remove(x); inner.Add(x); } else if (e != null) inner.Add(e); }
                return inner.Count == 0 ? null : new JsonObject { ["url"] = url, ["extension"] = inner };
            }
            var s = val.ToString(); if (s.Length == 0) return null;
            return new JsonObject { ["url"] = url, ["valueString"] = s };
        }

        private static IEnumerable<JsonObject> SegmentResources(JsonArray segs, string? patRef)
        {
            int seq = 0;
            foreach (var seg in segs.OfType<JsonObject>())
            {
                seq++;
                var name = (string?)seg["segment"] ?? "";
                var exts = new JsonArray();
                if (seg["fields"] is JsonObject fo)
                    foreach (var kv in fo)
                    {
                        var e = Ext($"urn:careconnect:hl7:{name}:{kv.Key}", kv.Value?.DeepClone());
                        if (e is JsonArray ea) foreach (var x in ea.ToList()) { ea.Remove(x); exts.Add(x); }
                        else if (e != null) exts.Add(e);
                    }
                if (exts.Count == 0) continue;
                var b = new JsonObject
                {
                    ["resourceType"] = "Basic",
                    ["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:careconnect:hl7:segment-order", ["value"] = $"{seq}-{name}" }),
                    ["code"] = new JsonObject { ["text"] = $"HL7 v2 {name} segment" },
                    ["extension"] = exts
                };
                if (!string.IsNullOrEmpty(patRef)) b["subject"] = new JsonObject { ["reference"] = patRef };
                yield return b;
            }
        }

        // ── cleaning ──
        private static bool Clean(JsonNode? n, out JsonNode? replacement)
        {   // true = keep
            replacement = n;
            if (n == null) return false;
            if (n is JsonObject o)
            {
                foreach (var k in o.Select(kv => kv.Key).ToList())
                {
                    var c = o[k];
                    if (!Clean(c, out var rep)) o.Remove(k);
                    else if (!ReferenceEquals(rep, c)) o[k] = rep;
                }
                return o.Count > 0;
            }
            if (n is JsonArray a)
            {
                for (int i = a.Count - 1; i >= 0; i--)
                {
                    var c = a[i];
                    if (!Clean(c, out var rep)) a.RemoveAt(i);
                    else if (!ReferenceEquals(rep, c)) a[i] = rep;
                }
                return a.Count > 0;
            }
            if (n is JsonValue v && v.TryGetValue<string>(out var s))
            {
                if (s.Trim().Length == 0) return false;
                if (s.Contains('^') && !s.StartsWith("urn:") && !s.StartsWith("http"))
                    replacement = JsonValue.Create(string.Join(", ", s.Split('^').Select(x => x.Trim()).Where(x => x.Length > 0)));
            }
            return true;
        }

        private static bool HasValue(JsonArray? arr, string key, string value) =>
            arr != null && arr.OfType<JsonObject>().Any(o => (string?)o[key] == value);

        public static void Apply(JsonObject bundle, XDocument doc, string msgType)
        {
            if (bundle["entry"] is not JsonArray entries || doc.Root == null) return;
            var segs = Hl7Names.Build(doc.Root.Element("SourceMessage"));
            if (segs.Count == 0) return;
            var patientRes = FindRes(entries, "Patient");
            string patRef = entries.FirstOrDefault(e => (string?)e?["resource"]?["resourceType"] == "Patient")?["fullUrl"]?.ToString() ?? "";

            // dedupe Claim.diagnosis (the same visit diagnosis was repeated on every charge line)
            foreach (var claim in AllRes(entries, "Claim"))
                if (claim["diagnosis"] is JsonArray dg)
                {
                    var seen = new HashSet<string>(); var keep = new JsonArray(); int n = 0;
                    foreach (var d in dg.OfType<JsonObject>())
                    {
                        var code = d["diagnosisCodeableConcept"]?["coding"]?[0]?["code"]?.ToString() ?? d.ToJsonString();
                        if (!seen.Add(code)) continue;
                        var c = (JsonObject)d.DeepClone(); c["sequence"] = ++n; keep.Add(c);
                    }
                    claim["diagnosis"] = keep;
                    // the coverage a claim points at: the plan on the charge lines
                    var plan = Segments(segs, "FT1").Select(s => FS(s, "insurancePlanId", "identifier")).FirstOrDefault(x => x.Length > 0);
                    if (plan != null && claim["insurance"]?[0]?["coverage"] is JsonObject cov) cov["display"] = plan;
                }

            // ── Patient ──
            var pid = Segments(segs, "PID").FirstOrDefault();
            if (patientRes != null && pid != null)
            {
                var ids = patientRes["identifier"] as JsonArray ?? new JsonArray();
                foreach (var i in Reps(F(pid, "patientIdentifierList")).Concat(Reps(F(pid, "patientAccountNumber"))).Concat(Reps(F(pid, "alternatePatientId"))))
                {
                    var val = S(i, "idNumber"); if (val.Length == 0 || HasValue(ids, "value", val) && S(i, "identifierTypeCode") != "AN") continue;
                    var auth = S(i, "assigningAuthority");
                    var o = new JsonObject { ["value"] = val };
                    if (S(i, "identifierTypeCode").Length > 0) o["type"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v2-0203", ["code"] = S(i, "identifierTypeCode") }) };
                    if (auth.Length > 0) { o["system"] = $"urn:facility:{auth}:{S(i, "identifierTypeCode").ToLowerInvariant()}"; o["assigner"] = new JsonObject { ["display"] = auth }; }
                    ids.Add(o);
                }
                var ssn = FS(pid, "ssnNumber"); if (ssn.Length > 0 && !HasValue(ids, "value", ssn)) ids.Add(new JsonObject { ["system"] = "http://hl7.org/fhir/sid/us-ssn", ["value"] = ssn });
                var dl = FS(pid, "driversLicenseNumber"); if (dl.Length > 0) ids.Add(new JsonObject { ["system"] = "urn:careconnect:drivers-license", ["value"] = dl });
                if (ids.Count > 0) patientRes["identifier"] = ids;

                var nm = patientRes["name"] as JsonArray ?? new JsonArray();
                var reps = Reps(F(pid, "patientName")).ToList();
                if (nm.Count == 0)
                    foreach (var r in reps)
                        nm.Add(new JsonObject { ["use"] = "official", ["family"] = S(r, "familyName"), ["given"] = new JsonArray(new[] { S(r, "givenName"), S(r, "secondName") }.Where(x => x.Length > 0).Select(x => (JsonNode)x).ToArray()), ["prefix"] = S(r, "prefix").Length > 0 ? new JsonArray(S(r, "prefix")) : null, ["suffix"] = S(r, "suffix").Length > 0 ? new JsonArray(S(r, "suffix")) : null });
                else if (reps.Count > 0 && nm[0] is JsonObject n0)
                {
                    if (n0["prefix"] == null && S(reps[0], "prefix").Length > 0) n0["prefix"] = new JsonArray(S(reps[0], "prefix"));
                    if (n0["suffix"] == null && S(reps[0], "suffix").Length > 0) n0["suffix"] = new JsonArray(S(reps[0], "suffix"));
                }
                for (int i = 1; i < reps.Count; i++)
                    nm.Add(new JsonObject { ["use"] = S(reps[i], "nameTypeCode") == "A" ? "usual" : "nickname", ["family"] = S(reps[i], "familyName"), ["given"] = new JsonArray(new[] { S(reps[i], "givenName"), S(reps[i], "secondName") }.Where(x => x.Length > 0).Select(x => (JsonNode)x).ToArray()) });
                if (nm.Count > 0) patientRes["name"] = nm;

                var ad = patientRes["address"] as JsonArray ?? new JsonArray();
                var arep = Reps(F(pid, "patientAddress")).ToList();
                for (int i = 0; i < arep.Count; i++)
                {
                    var a = arep[i];
                    var o = i < ad.Count ? ad[i] as JsonObject ?? new JsonObject() : new JsonObject();
                    Set(o, "line", S(a, "streetAddress").Length > 0 ? new JsonArray(new[] { S(a, "streetAddress"), S(a, "otherDesignation") }.Where(x => x.Length > 0).Select(x => (JsonNode)x).ToArray()) : null);
                    Set(o, "city", S(a, "city").Length > 0 ? S(a, "city") : null); Set(o, "state", S(a, "stateOrProvince").Length > 0 ? S(a, "stateOrProvince") : null);
                    Set(o, "postalCode", S(a, "zipOrPostalCode").Length > 0 ? S(a, "zipOrPostalCode") : null); Set(o, "country", S(a, "country").Length > 0 ? S(a, "country") : null);
                    Set(o, "district", S(a, "countyParishCode").Length > 0 ? S(a, "countyParishCode") : null);
                    Set(o, "use", S(a, "addressType") == "H" ? "home" : S(a, "addressType") == "O" ? "work" : null);
                    if (i >= ad.Count) ad.Add(o);
                }
                if (ad.Count > 0) patientRes["address"] = ad;

                var tel = patientRes["telecom"] as JsonArray ?? new JsonArray();
                void AddTel(JsonNode? field, string use)
                {
                    foreach (var t in Reps(field))
                    {
                        var num = S(t, "telephoneNumber"); var mail = S(t, "emailAddress");
                        var ext = new JsonObject();
                        if (S(t, "areaCityCode").Length + S(t, "localNumber").Length > 0) { ext["areaCode"] = S(t, "areaCityCode"); ext["localNumber"] = S(t, "localNumber"); }
                        if (num.Length > 0 && !HasValue(tel, "value", num))
                        {
                            var o = new JsonObject { ["system"] = S(t, "telecommunicationEquipmentType") == "FX" ? "fax" : S(t, "telecommunicationEquipmentType") == "CP" ? "phone" : "phone", ["value"] = num, ["use"] = S(t, "telecommunicationUseCode") == "WPN" ? "work" : use };
                            if (S(t, "telecommunicationUseCode") == "PRN") o["use"] = "home";
                            if (S(t, "extension").Length > 0) o["rank"] = null;
                            tel.Add(o);
                        }
                        if (mail.Length > 0 && !HasValue(tel, "value", mail)) tel.Add(new JsonObject { ["system"] = "email", ["value"] = mail, ["use"] = use });
                    }
                }
                AddTel(F(pid, "phoneNumberHome"), "home"); AddTel(F(pid, "phoneNumberBusiness"), "work");
                if (tel.Count > 0) patientRes["telecom"] = tel;

                var ms = FS(pid, "maritalStatus", "identifier");
                if (ms.Length > 0 && patientRes["maritalStatus"] == null) patientRes["maritalStatus"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-MaritalStatus", ["code"] = ms, ["display"] = FS(pid, "maritalStatus", "text") }) };
                var lang = FS(pid, "primaryLanguage", "identifier");
                if (lang.Length > 0 && patientRes["communication"] == null) patientRes["communication"] = new JsonArray(new JsonObject { ["language"] = Cc(lang, FS(pid, "primaryLanguage", "text"), "urn:ietf:bcp:47"), ["preferred"] = true });

                var exts = patientRes["extension"] as JsonArray ?? new JsonArray();
                void PE(string url, string v) { if (v.Length > 0) exts.Add(new JsonObject { ["url"] = url, ["valueString"] = v }); }
                string CeText(string field) { var id = FS(pid, field, "identifier"); var tx = FS(pid, field, "text"); return tx.Length > 0 ? (id.Length > 0 ? $"{tx} ({id})" : tx) : id; }
                PE("http://hl7.org/fhir/us/core/StructureDefinition/us-core-race", CeText("race"));
                PE("http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity", CeText("ethnicGroup"));
                PE("http://hl7.org/fhir/StructureDefinition/patient-religion", CeText("religion"));
                PE("http://hl7.org/fhir/StructureDefinition/patient-citizenship", CeText("citizenship"));
                PE("http://hl7.org/fhir/StructureDefinition/patient-nationality", CeText("nationality"));
                PE("http://hl7.org/fhir/StructureDefinition/patient-birthPlace", FS(pid, "birthPlace"));
                var mm = Reps(F(pid, "mothersMaidenName")).FirstOrDefault(); if (mm != null) PE("http://hl7.org/fhir/StructureDefinition/patient-mothersMaidenName", $"{S(mm, "givenName")} {S(mm, "familyName")}".Trim());
                if (exts.Count > 0) patientRes["extension"] = exts;
                if (FS(pid, "multipleBirthIndicator").Length > 0) Set(patientRes, "multipleBirthBoolean", FS(pid, "multipleBirthIndicator") == "Y");
                if (FS(pid, "patientDeathDateAndTime").Length > 0) Set(patientRes, "deceasedDateTime", Iso(FS(pid, "patientDeathDateAndTime")));
                else if (FS(pid, "patientDeathIndicator") == "Y") Set(patientRes, "deceasedBoolean", true);
            }

            // ── Encounter ──
            var pv1 = Segments(segs, "PV1").FirstOrDefault(); var pv2 = Segments(segs, "PV2").FirstOrDefault();
            var enc = FindRes(entries, "Encounter");
            string encRef = entries.FirstOrDefault(e => (string?)e?["resource"]?["resourceType"] == "Encounter")?["fullUrl"]?.ToString() ?? "";
            if (enc != null && pv1 != null)
            {
                var vn = FS(pv1, "visitNumber", "idNumber");
                if (vn.Length > 0) { var ids = enc["identifier"] as JsonArray ?? new JsonArray(); if (!HasValue(ids, "value", vn)) ids.Add(new JsonObject { ["system"] = "urn:careconnect:visit-number", ["value"] = vn }); enc["identifier"] = ids; }
                var av = FS(pv1, "alternateVisitId", "idNumber"); if (av.Length > 0) { var ids = enc["identifier"] as JsonArray ?? new JsonArray(); ids.Add(new JsonObject { ["system"] = "urn:careconnect:alternate-visit-id", ["value"] = av }); enc["identifier"] = ids; }
                if (FS(pv1, "admitDateTime").Length > 0 || FS(pv1, "dischargeDateTime").Length > 0)
                { var per = enc["period"] as JsonObject ?? new JsonObject(); Set(per, "start", FS(pv1, "admitDateTime").Length > 0 ? Iso(FS(pv1, "admitDateTime")) : null); Set(per, "end", FS(pv1, "dischargeDateTime").Length > 0 ? Iso(FS(pv1, "dischargeDateTime")) : null); enc["period"] = per; }
                Set(enc, "serviceType", FS(pv1, "hospitalService").Length > 0 ? new JsonObject { ["text"] = FS(pv1, "hospitalService") } : null);
                var locs = new JsonArray();
                void L(string field, string status) { foreach (var l in Reps(F(pv1, field))) { var t = LocText(l); if (t.Length > 0) locs.Add(new JsonObject { ["location"] = new JsonObject { ["display"] = t }, ["status"] = status }); } }
                L("assignedPatientLocation", "active"); L("priorPatientLocation", "completed"); L("temporaryLocation", "active"); L("pendingLocation", "planned");
                if (locs.Count > 0) enc["location"] = locs;
                var parts = enc["participant"] as JsonArray ?? new JsonArray();
                void P(string field, string code, string disp)
                {
                    foreach (var d in Reps(F(pv1, field)))
                    {
                        var t = PersonText(d); if (t.Length == 0) continue;
                        if (parts.OfType<JsonObject>().Any(p => (p["individual"]?["display"]?.ToString() ?? "").StartsWith(S(d, "familyName") + ", " + S(d, "givenName")) && (p["type"]?[0]?["coding"]?[0]?["code"]?.ToString() ?? "") == code)) continue;
                        parts.Add(new JsonObject { ["type"] = new JsonArray(new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v3-ParticipationType", ["code"] = code, ["display"] = disp }) }), ["individual"] = new JsonObject { ["display"] = t } });
                    }
                }
                P("attendingDoctor", "ATND", "attender"); P("referringDoctor", "REF", "referrer"); P("consultingDoctor", "CON", "consultant"); P("admittingDoctor", "ADM", "admitter");
                foreach (var untyped in parts.OfType<JsonObject>().Where(x => x["type"] == null).ToList())
                    if (parts.OfType<JsonObject>().Any(x => x["type"] != null && (string?)x["individual"]?["display"] == (string?)untyped["individual"]?["display"])) parts.Remove(untyped);
                if (parts.Count > 0) enc["participant"] = parts;
                var exts = enc["extension"] as JsonArray ?? new JsonArray();
                void EX(string name, string v) { if (v.Length > 0) exts.Add(new JsonObject { ["url"] = $"urn:careconnect:hl7:PV1:{name}", ["valueString"] = v }); }
                EX("financialClass", FS(pv1, "financialClass", "identifier") + (FS(pv1, "financialClass", "text").Length > 0 ? " " + FS(pv1, "financialClass", "text") : ""));
                EX("patientType", FS(pv1, "patientType")); EX("vipIndicator", FS(pv1, "vipIndicator")); EX("accountStatus", FS(pv1, "accountStatus"));
                if (exts.Count > 0) enc["extension"] = exts;
                if (pv2 != null)
                {
                    var rc = enc["reasonCode"] as JsonArray ?? new JsonArray();
                    var ar = FS(pv2, "admitReason", "text"); var ac = FS(pv2, "admitReason", "identifier");
                    if ((ar + ac).Length > 0 && rc.Count == 0) rc.Add(Cc(ac, ar));
                    if (rc.Count > 0) enc["reasonCode"] = rc;
                }
            }

            // ── Condition (DG1) ──
            var dgSegs = Segments(segs, "DG1").ToList();
            var conds = AllRes(entries, "Condition");
            for (int i = 0; i < dgSegs.Count && i < conds.Count; i++)
            {
                var d = dgSegs[i]; var c = conds[i];
                if (encRef.Length > 0) Set(c, "encounter", new JsonObject { ["reference"] = encRef });
                Set(c, "recordedDate", FS(d, "diagnosisDateTime").Length > 0 ? Iso(FS(d, "diagnosisDateTime")) : null);
                var type = FS(d, "diagnosisType");
                if (type.Length > 0) Set(c, "category", new JsonArray(new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/v2-0052", ["code"] = type, ["display"] = type switch { "A" => "Admitting", "W" => "Working", "F" => "Final", _ => type } }) }));
                var clin = FS(d, "diagnosingClinician", "idNumber") + FS(d, "diagnosingClinician", "familyName");
                if (clin.Length > 0) Set(c, "asserter", new JsonObject { ["display"] = PersonText(Reps(F(d, "diagnosingClinician")).FirstOrDefault()) });
                var ex = c["extension"] as JsonArray ?? new JsonArray();
                void CE(string n, string v) { if (v.Length > 0) ex.Add(new JsonObject { ["url"] = $"urn:careconnect:hl7:DG1:{n}", ["valueString"] = v }); }
                CE("diagnosisPriority", FS(d, "diagnosisPriority")); CE("diagnosisClassification", FS(d, "diagnosisClassification")); CE("diagnosisDescription", FS(d, "diagnosisDescription")); CE("diagnosisCodingMethod", FS(d, "diagnosisCodingMethod"));
                if (ex.Count > 0) c["extension"] = ex;
            }

            // ── Coverage (IN1): one resource per IN1, merged ──
            var ins = Segments(segs, "IN1").ToList();
            var covs = AllRes(entries, "Coverage");
            // drop a duplicate: two Coverage resources for the same IN1 -> keep the first and fold the second into it
            if (ins.Count > 0 && covs.Count > ins.Count)
            {
                for (int i = covs.Count - 1; i >= ins.Count; i--)
                {
                    foreach (var kv in covs[i].ToList()) if (covs[i % ins.Count][kv.Key] == null && kv.Value != null) covs[i % ins.Count][kv.Key] = kv.Value.DeepClone();
                    var e = entries.FirstOrDefault(x => ReferenceEquals(x?["resource"], covs[i]));
                    if (e != null) entries.Remove(e);
                }
                covs = AllRes(entries, "Coverage");
            }
            for (int i = 0; i < ins.Count && i < covs.Count; i++)
            {
                var n = ins[i]; var c = covs[i];
                var start = FS(n, "planEffectiveDate"); var end = FS(n, "planExpirationDate");
                if ((start + end).Length > 0 && c["period"] == null) c["period"] = new JsonObject { ["start"] = Iso(start), ["end"] = Iso(end) };
                var gnum = FS(n, "groupNumber"); var gname = FS(n, "groupName", "organizationName");
                if ((gnum + gname).Length > 0) c["class"] = new JsonArray(new JsonObject { ["type"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/coverage-class", ["code"] = "group" }) }, ["value"] = gnum.Length > 0 ? gnum : gname, ["name"] = gname });
                var member = FS(n, "memberId"); if (member.Length == 0) member = FS(n, "policyNumber"); if (member.Length == 0) member = FS(n, "insuredsIdNumber", "idNumber");
                if (member.Length > 0) c["subscriberId"] = member;
                var who = FS(n, "nameOfInsured", "familyName");
                if (who.Length > 0 && c["subscriber"] == null) c["subscriber"] = new JsonObject { ["display"] = $"{who}, {FS(n, "nameOfInsured", "givenName")}".TrimEnd(',', ' ') };
                var rel = FS(n, "insuredsRelationshipToPatient", "identifier"); if (rel.Length > 0 && c["relationship"] == null) c["relationship"] = new JsonObject { ["text"] = rel };
                var sid = FS(n, "setId"); if (int.TryParse(sid, out var ord)) c["order"] = ord;
                var pt = FS(n, "planType"); if (pt.Length > 0) c["type"] = new JsonObject { ["text"] = pt };
                var ex = c["extension"] as JsonArray ?? new JsonArray();
                void CE(string nme, string v) { if (v.Length > 0) ex.Add(new JsonObject { ["url"] = $"urn:careconnect:hl7:IN1:{nme}", ["valueString"] = v }); }
                var addr = Reps(F(n, "insuranceCompanyAddress")).FirstOrDefault();
                if (addr != null) CE("insuranceCompanyAddress", string.Join(", ", new[] { S(addr, "streetAddress"), S(addr, "city"), S(addr, "stateOrProvince"), S(addr, "zipOrPostalCode") }.Where(x => x.Length > 0)));
                var ph = Reps(F(n, "insuranceCompanyPhoneNumber")).FirstOrDefault(); if (ph != null) CE("insuranceCompanyPhoneNumber", S(ph, "telephoneNumber"));
                CE("primaryInsuranceFlag", FS(n, "primaryInsuranceFlag"));
                if (ex.Count > 0) c["extension"] = ex;
            }

            // ── ChargeItem (FT1) ──
            var ft = Segments(segs, "FT1").ToList(); var ci = AllRes(entries, "ChargeItem");
            for (int i = 0; i < ft.Count && i < ci.Count; i++)
            {
                var f = ft[i]; var c = ci[i];
                if (FS(f, "transactionId").Length > 0) c["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:careconnect:transaction-id", ["value"] = FS(f, "transactionId") });
                if (FS(f, "transactionDate").Length > 0) c["occurrenceDateTime"] = Iso(FS(f, "transactionDate"));
                if (FS(f, "transactionPostingDate").Length > 0) c["enteredDate"] = Iso(FS(f, "transactionPostingDate"));
                var perf = Reps(F(f, "performedByCode")).FirstOrDefault(); if (perf != null) c["performer"] = new JsonArray(new JsonObject { ["actor"] = new JsonObject { ["display"] = PersonText(perf) } });
                var orderer = Reps(F(f, "orderedByCode")).FirstOrDefault(); if (orderer != null) c["requestingOrganization"] = null;
                var price = FS(f, "transactionAmountExtended", "price"); if (price.Length == 0) price = FS(f, "transactionAmountExtended");
                if (decimal.TryParse(price, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var amt)) c["priceOverride"] = new JsonObject { ["value"] = amt, ["currency"] = "USD" };
                if (encRef.Length > 0) c["context"] = new JsonObject { ["reference"] = encRef };
                var loc = LocText(Reps(F(f, "assignedPatientLocation")).FirstOrDefault()); if (loc.Length > 0) c["costCenter"] = null;
                var ex = new JsonArray();
                void CE(string nme, string v) { if (v.Length > 0) ex.Add(new JsonObject { ["url"] = $"urn:careconnect:hl7:FT1:{nme}", ["valueString"] = v }); }
                CE("transactionType", FS(f, "transactionType")); CE("transactionDescription", FS(f, "transactionDescription")); CE("assignedPatientLocation", loc);
                CE("insurancePlanId", FS(f, "insurancePlanId", "identifier")); CE("procedureCode", FS(f, "procedureCode"));
                c["extension"] = ex;
                c["note"] = FS(f, "transactionType").Length > 0 ? new JsonArray(new JsonObject { ["text"] = $"Transaction type {FS(f, "transactionType")}" }) : null;
            }

            // ── Practitioner (MFN) qualifications and languages from the named segments, not raw pipe text ──
            var pr = FindRes(entries, "Practitioner");
            if (pr != null && msgType == "MFN")
            {
                var q = new JsonArray();
                foreach (var s in segs.OfType<JsonObject>().Where(s => (string?)s["segment"] is "PRA" or "EDU" or "CER"))
                {
                    var flat = string.Join("; ", (s["fields"] as JsonObject)!.Select(kv => $"{kv.Key}: {string.Join(", ", Flatten(kv.Value))}"));
                    if (flat.Length > 0) q.Add(new JsonObject { ["code"] = new JsonObject { ["text"] = $"{(string?)s["segment"]} — {flat}" } });
                }
                if (q.Count > 0) pr["qualification"] = q;
                var comm = new JsonArray();
                foreach (var l in Segments(segs, "LAN"))
                    comm.Add(Cc(FS(l, "languageCode", "identifier"), FS(l, "languageCode", "text"), FS(l, "languageCode", "nameOfCodingSystem")));
                if (comm.Count > 0) pr["communication"] = comm;
                var staff = Segments(segs, "STF").FirstOrDefault();
                if (staff != null)
                {
                    var tel = pr["telecom"] as JsonArray ?? new JsonArray();
                    foreach (var t in Reps(F(staff, "phone"))) if (S(t, "telephoneNumber").Length > 0 && !HasValue(tel, "value", S(t, "telephoneNumber"))) tel.Add(new JsonObject { ["system"] = "phone", ["value"] = S(t, "telephoneNumber") });
                    var mail = FS(staff, "emailAddress"); if (mail.Length > 0 && !HasValue(tel, "value", mail)) tel.Add(new JsonObject { ["system"] = "email", ["value"] = mail });
                    if (tel.Count > 0) pr["telecom"] = tel;
                }
            }

            // ── the raw positional copies out, one named Basic per segment in ──
            foreach (var e in entries.OfType<JsonObject>().ToList())
                if (e["resource"] is JsonObject r && (string?)r["resourceType"] == "Basic" && r["extension"] is JsonArray ra && ra.OfType<JsonObject>().Any(x => (string?)x["url"] == "urn:careconnect:hl7-segment"))
                    entries.Remove(e);
            // Segments that became a real FHIR resource are not repeated as a raw copy: only the values the resource does not already carry
            // are added to it, as named extensions. Segments with no FHIR resource (message header, event, ...) stay as one named Basic each.
            var mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { ["PID"] = "Patient", ["PV1"] = "Encounter", ["PV2"] = "Encounter", ["DG1"] = "Condition", ["IN1"] = "Coverage", ["FT1"] = "ChargeItem", ["OBX"] = "Observation", ["SCH"] = "Appointment", ["SPM"] = "Specimen", ["STF"] = "Practitioner" };
            var segSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int seq = 0;
            foreach (var seg in segs.OfType<JsonObject>())
            {
                seq++;
                var name = (string?)seg["segment"] ?? "";
                segSeen.TryGetValue(name, out var idx); segSeen[name] = idx + 1;
                var fo = seg["fields"] as JsonObject; if (fo == null) continue;
                if (mapped.TryGetValue(name, out var rt))
                {
                    var res = AllRes(entries, rt);
                    var target = name is "PID" or "PV1" or "PV2" or "SCH" or "STF" ? res.FirstOrDefault() : (idx < res.Count ? res[idx] : null);
                    if (target != null)
                    {
                        var text = target.ToJsonString();
                        var ex = target["extension"] as JsonArray ?? new JsonArray();
                        foreach (var kv in fo)
                        {
                            var vals = Flatten(kv.Value).ToList();
                            if (vals.All(v => text.Contains(v.Replace("\\", "\\\\")) || (v.Trim().Length == 8 && text.Contains(Iso(v))))) continue;
                            var x = Ext($"urn:careconnect:hl7:{name}:{kv.Key}", kv.Value?.DeepClone());
                            if (x is JsonArray xa) foreach (var y in xa.ToList()) { xa.Remove(y); ex.Add(y); } else if (x != null) ex.Add(x);
                        }
                        if (ex.Count > 0) target["extension"] = ex;
                        continue;
                    }
                }
                foreach (var b in SegmentResources(new JsonArray((JsonNode)seg.DeepClone()), patRef.Length > 0 ? patRef : null))
                {
                    b["identifier"] = new JsonArray(new JsonObject { ["system"] = "urn:careconnect:hl7:segment-order", ["value"] = $"{seq}-{name}" });
                    entries.Add(new JsonObject { ["fullUrl"] = $"urn:uuid:{Guid.NewGuid()}", ["resource"] = b, ["request"] = new JsonObject { ["method"] = "POST", ["url"] = "Basic" } });
                }
            }

            Clean(bundle, out _);
        }

        private static IEnumerable<string> Flatten(JsonNode? n)
        {
            if (n is JsonValue v) { var s = v.ToString(); if (s.Length > 0) yield return s; }
            else if (n is JsonArray a) foreach (var x in a) foreach (var y in Flatten(x)) yield return y;
            else if (n is JsonObject o) foreach (var kv in o) foreach (var y in Flatten(kv.Value)) yield return y;
        }
    }
}
