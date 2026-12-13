using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CareConnect.Services
{
    /// <summary>
    /// Server-side auto-map for the Transformation workbench: fills each row's
    /// "Your XML Path" (client path) from a pasted client sample. The ProPM path and the
    /// HL7 target of each row never change; only the client path is worked out here.
    ///
    /// Works for every message type (ADT, BAR, DFT, SIU, MFN, ORU, OML, ORM) and any client
    /// node naming, because it matches on what the ProPM row means rather than on fixed tags:
    ///   1. leaf name: exact, then known vendor aliases, then a close/contained name;
    ///   2. context: the client node's parents must agree with the ProPM row's business object
    ///      (patient, guarantor, insurance, provider, order, specimen, observation, billing...),
    ///      so a Guarantor/FirstName is never used for the patient's first name;
    ///   3. repeating groups: rows with a loop marker ([n], [j], [i]) get the client's repeating
    ///      element marked with [n], so every repetition is carried (insurance, charges, results).
    /// HL7 v2 pipe text and HL7 v2 XML need no mapping (the engine reads them directly).
    /// Rules stay on the server; the browser only sends the sample and receives the paths.
    /// </summary>
    public static class ClientPathAutoMapper
    {
        public sealed class Row
        {
            public string PropmPath { get; set; } = "";
            public string Hl7Target { get; set; } = "";
        }

        public sealed class Result
        {
            public bool Ok { get; set; }
            public string Format { get; set; } = "";
            public bool NoMappingNeeded { get; set; }
            public int Filled { get; set; }
            public int Blank { get; set; }
            public string? Error { get; set; }
            /// <summary>ProPM path → client path (empty string = left blank / optional).</summary>
            public Dictionary<string, string> Paths { get; set; } = new();
        }

        private static readonly Regex LoopMarker = new(@"\[(?!\d+\])[^\]]*\]", RegexOptions.Compiled);
        private static readonly Regex NonAlnum = new(@"[^a-z0-9]", RegexOptions.Compiled);

        // ── Vendor aliases: ProPM leaf (normalised) → names clients use ──────────────
        private static readonly Dictionary<string, string[]> Aliases = new()
        {
            // patient / person
            ["firstname"] = new[] { "givenname", "fname", "first", "patientfirstname", "firstnm", "given", "forename", "namefirst", "namegiven" },
            ["lastname"] = new[] { "familyname", "lname", "last", "surname", "patientlastname", "lastnm", "family", "namelast", "namefamily" },
            ["middlename"] = new[] { "middle", "middleinitial", "mi", "middlenm", "namemiddle" },
            ["dateofbirth"] = new[] { "dob", "birthdate", "bdate", "patientdob", "birthdt", "birthday", "dateofbirth" },
            ["dob"] = new[] { "dateofbirth", "birthdate", "birthdt" },
            ["gender"] = new[] { "sex", "administrativesex", "patientgender", "gendercode", "sexcode" },
            ["sex"] = new[] { "gender", "administrativesex", "sexcode" },
            ["medicalrecordnumber"] = new[] { "mrn", "patientid", "patientidentifier", "memberid", "recordid", "recordnumber", "patientmrn", "mrnnumber", "chartnumber", "personid", "patientnumber" },
            ["accountnumber"] = new[] { "accountno", "account", "acctno", "acct", "accountid", "patientaccount", "visitnumber", "apptid", "appointmentid", "bookingid" },
            ["ssnumber"] = new[] { "ssn", "socialsecurity", "ssnnumber", "ssno", "socialsecuritynumber" },
            ["insuredsssnumber"] = new[] { "insuredssn", "subscriberssn", "ssn" },
            ["maritalstatus"] = new[] { "marital", "civilstatus" },
            ["suffix"] = new[] { "namesuffix" },
            ["prefix"] = new[] { "salutation", "title", "nameprefix" },
            ["degree"] = new[] { "credential", "credentials" },
            ["race"] = new[] { "racecode" },
            ["code"] = new[] { "racecode", "id" },
            ["ethnicitycode"] = new[] { "ethnicity", "ethnicgroup" },
            ["preferredcommunicationcode"] = new[] { "language", "preferredlanguage", "primarylanguage" },
            ["patientdeathindicator"] = new[] { "deceased", "deathindicator", "isdeceased" },
            // address / contact
            ["streetaddress1"] = new[] { "street", "address", "addressline1", "addr1", "streetaddress", "address1", "street1", "line1" },
            ["streetaddress2"] = new[] { "address2", "addressline2", "addr2", "street2", "line2", "suite", "aptno" },
            ["city"] = new[] { "municipality", "town", "cityname" },
            ["state"] = new[] { "region", "province", "statecode", "st" },
            ["postalcode"] = new[] { "zip", "zipcode", "postcode", "zip5" },
            ["country"] = new[] { "countrycode", "nation" },
            ["county"] = new[] { "district", "countycode" },
            ["number"] = new[] { "phone", "phonenumber", "homephone", "phone1", "tel", "telephone", "primaryphone", "contactphone" },
            ["homephone"] = new[] { "phone", "phonenumber", "phone1", "primaryphone", "tel" },
            ["workphone"] = new[] { "businessphone", "officephone", "phone2", "worktel" },
            ["emailaddress"] = new[] { "email", "emailaddr", "mail" },
            // header
            ["sendingapplication"] = new[] { "sendingapp", "sourceapp", "sendingsystem", "sourcesystem", "fromapp", "sender", "source", "application", "app", "sourceapplication" },
            ["sendingfacility"] = new[] { "facility", "sourcefacility", "fromfacility", "site", "sendingsite" },
            ["receivingapplication"] = new[] { "receivingapp", "targetapp", "destination", "toapp", "receiver" },
            ["receivingfacility"] = new[] { "targetfacility", "tofacility", "receivingsite" },
            ["messagecontrolid"] = new[] { "messageid", "controlid", "msgid", "messagectrlid", "transactionid", "controlno", "controlnumber", "msgcontrolid" },
            ["versionid"] = new[] { "version", "hl7version" },
            ["processingid"] = new[] { "processingmode", "mode", "environment" },
            ["message"] = new[] { "messagetype", "msgtype", "type", "messagecode" },
            ["submessage"] = new[] { "triggerevent", "event", "eventcode", "subtype", "trigger", "eventtype", "triggercode" },
            ["datetimeofmessage"] = new[] { "messagedatetime", "messagedate", "createddate", "timestamp", "sentdate" },
            // visit / provider
            ["patientclass"] = new[] { "class", "visittype", "encountertype", "encounterclass" },
            ["providercode"] = new[] { "providerid", "npi", "doctorid", "physicianid", "attendingid", "code" },
            ["referringprovidercode"] = new[] { "referringid", "referringnpi", "providerid", "providercode", "npi", "staffid", "practitionerid" },
            ["pcpcode"] = new[] { "pcpid", "primarycareid", "pcpnpi" },
            ["admitdatetime"] = new[] { "admitdate", "admissiondate", "visitstart", "startdate" },
            ["dischargedatetime"] = new[] { "dischargedate", "visitend", "enddate" },
            ["facilitycode"] = new[] { "locationcode", "sitecode", "facilityid" },
            ["facilityname"] = new[] { "locationname", "sitename" },
            ["assignednurseunit"] = new[] { "unit", "nurseunit", "pointofcare", "ward" },
            ["assignedroom"] = new[] { "room", "roomnumber" },
            ["assignedfacility"] = new[] { "facility", "location" },
            ["department"] = new[] { "dept", "specialty" },
            ["service"] = new[] { "specialty", "hospitalservice" },
            ["status"] = new[] { "activestatus", "state" },
            // insurance / guarantor
            ["insurancecompanycode"] = new[] { "payerid", "insurerid", "carriercode", "payercode", "insuranceid" },
            ["insurancecompanyname"] = new[] { "payername", "insurername", "carriername", "payer", "insurancename", "companyname" },
            ["insuranceid"] = new[] { "policynumber", "memberid", "subscriberid", "policyid" },
            ["insurancename"] = new[] { "payername", "carriername", "companyname" },
            ["policynumber"] = new[] { "policyid", "memberid", "subscriberid" },
            ["groupnumber"] = new[] { "groupid", "groupno" },
            ["planname"] = new[] { "plan", "groupname" },
            ["plantype"] = new[] { "plan", "coveragetype" },
            ["relationshiptopatient"] = new[] { "relationship", "relation", "subscriberrelationship" },
            ["guarantorcode"] = new[] { "guarantorid", "responsiblepartyid" },
            // appointment
            ["appointmentdatetime"] = new[] { "appointmentdate", "starttime", "start", "startdatetime", "apptdate", "appttime", "scheduledtime" },
            ["outtime"] = new[] { "endtime", "end", "enddatetime" },
            ["duration"] = new[] { "length", "minutes", "durationminutes" },
            ["appointmentstatus"] = new[] { "status", "apptstatus" },
            ["appointmentdescription"] = new[] { "reason", "visitreason", "description", "appttype" },
            ["appointmentdescriptioncode"] = new[] { "reasoncode", "appttypecode", "typecode" },
            ["encounternumber"] = new[] { "visitid", "encounterid", "visitnumber" },
            // order / specimen / observation
            ["orderid"] = new[] { "placerordernumber", "ordernumber", "orderno", "requisition", "accession" },
            ["placerordernumber"] = new[] { "orderid", "ordernumber", "orderno" },
            ["fillerordernumber"] = new[] { "fillerid", "accession", "accessionnumber", "labordernumber" },
            ["testcode"] = new[] { "ordercode", "loinc", "cptcode", "procedurecode", "code" },
            ["testname"] = new[] { "ordername", "description", "procedurename", "name" },
            ["ordercode"] = new[] { "testcode", "code" },
            ["ordername"] = new[] { "testname", "description" },
            ["orderdatetime"] = new[] { "orderdate", "ordereddate", "requestdate" },
            ["orderstatus"] = new[] { "status", "orderctrl", "ordercontrol" },
            ["priority"] = new[] { "urgency", "stat" },
            ["clinicalinfo"] = new[] { "clinicalnotes", "notes", "reasonforstudy", "indication" },
            ["specimenid"] = new[] { "specimennumber", "sampleid", "barcode" },
            ["specimentype"] = new[] { "specimensource", "sampletype", "source" },
            ["collectiondatetime"] = new[] { "collecteddate", "collectiondate", "collectedtime" },
            ["observationidentifier"] = new[] { "testcode", "resultcode", "loinc", "analytecode", "code" },
            ["observationname"] = new[] { "testname", "resultname", "analyte", "name" },
            ["observationvalue"] = new[] { "value", "result", "resultvalue" },
            ["units"] = new[] { "unit", "uom" },
            ["referencerange"] = new[] { "range", "normalrange", "refrange" },
            ["abnormalflags"] = new[] { "abnormalflag", "flag", "interpretation" },
            ["abnormalflag"] = new[] { "abnormalflags", "flag", "interpretation" },
            ["observationstatus"] = new[] { "resultstatus", "status" },
            ["observationdatetime"] = new[] { "resultdate", "observationdate", "collecteddate", "resultdatetime" },
            ["valuetype"] = new[] { "datatype", "type" },
            ["setid"] = new[] { "sequence", "seq", "index", "lineno" },
            // billing
            ["postingdate"] = new[] { "servicedate", "chargedate", "dateofservice", "dos", "transactiondate" },
            ["transactiontype"] = new[] { "chargetype", "type" },
            ["transactioncode"] = new[] { "chargecode", "cpt", "cptcode", "code" },
            ["transactionquantity"] = new[] { "quantity", "qty", "units" },
            ["transactionamount"] = new[] { "amount", "chargeamount", "total", "charge" },
            ["unitcharge"] = new[] { "unitprice", "price", "rate" },
            ["procedurecode"] = new[] { "cpt", "cptcode", "hcpcs" },
            ["modifiercode"] = new[] { "modifier", "cptmodifier" },
            ["icd10diagnosiscodeidentifier"] = new[] { "icd10", "icd10code", "diagnosiscode", "dxcode" },
            ["icd9diagnosiscodeidentifier"] = new[] { "icd9", "icd9code" },
        };

        // ── Business objects: ProPM path keyword → names clients use for that object ───
        private static readonly (string Key, string[] Words)[] Contexts =
        {
            ("guarantor",   new[] { "guarantor", "gurantor", "responsible", "responsibleparty", "gt1" }),
            ("insurance",   new[] { "insurance", "insurer", "coverage", "policy", "payer", "plan", "in1", "subscriber" }),
            ("nextofkin",   new[] { "nextofkin", "kin", "emergencycontact", "contact", "nk1" }),
            ("provider",    new[] { "provider", "doctor", "physician", "practitioner", "attending", "clinician", "referring",
                                    "referrer", "staff", "stf", "pcp", "primarycare", "orderingprovider", "resource" }),
            ("specimen",    new[] { "specimen", "sample", "spm" }),
            ("observation", new[] { "observation", "observations", "result", "results", "obx", "lab", "labresult", "test" }),
            ("order",       new[] { "order", "orders", "request", "requisition", "obr", "orc" }),
            ("billing",     new[] { "billing", "charge", "charges", "transaction", "financial", "ft1", "billingitem" }),
            ("appointment", new[] { "appointment", "appt", "schedule", "booking", "sch" }),
            ("visit",       new[] { "visit", "encounter", "admission", "pv1" }),
            ("patient",     new[] { "patient", "pt", "demographic", "demographics", "member", "person", "pid" }),
            ("header",      new[] { "header", "messageheader", "msh", "envelope" }),
        };

        // ── Public API ───────────────────────────────────────────────────────────────

        public static Result Map(string? sample, IReadOnlyList<Row>? rows)
        {
            var res = new Result();
            rows ??= Array.Empty<Row>();
            var text = (sample ?? "").TrimStart('﻿', '​').Trim();
            if (text.Length == 0) { res.Error = "Paste a sample message first."; return res; }

            if (text.TrimStart('\u000B').StartsWith("MSH", StringComparison.Ordinal))
                return NoMapping(res, "HL7v2");
            if (Hl7V2XmlConverter.TryConvertToEr7(text, out _))
                return NoMapping(res, "HL7v2-XML");

            XElement? root;
            bool isJson = text.StartsWith("{") || text.StartsWith("[");
            if (isJson)
            {
                root = JsonToXml(text);
                if (root == null) { res.Error = "The sample is not valid JSON."; return res; }
            }
            else
            {
                root = ParseXml(text);
                if (root == null) { res.Error = "The sample is not valid XML."; return res; }
            }

            var leaves = CollectLeaves(root);

            // Score every (row, client node) pair, then assign best-first so each client node
            // feeds only the row it fits best (one MRN never fills both MRN and phone rows).
            var propms = rows.Select(r => (r.PropmPath ?? "").Trim()).Where(p => p.Length > 0).Distinct().ToList();
            var cands = new List<(int Score, int Row, int Leaf)>();
            for (int r = 0; r < propms.Count; r++)
                foreach (var (leafIdx, score) in Score(propms[r], leaves))
                    cands.Add((score, r, leafIdx));

            var rowDone = new bool[propms.Count];
            var leafUsed = new bool[leaves.Count];
            foreach (var p in propms) res.Paths[p] = "";
            foreach (var c in cands.OrderByDescending(c => c.Score).ThenBy(c => c.Row))
            {
                if (rowDone[c.Row] || leafUsed[c.Leaf]) continue;
                rowDone[c.Row] = true;
                leafUsed[c.Leaf] = true;
                var lf = leaves[c.Leaf];
                var propm = propms[c.Row];
                res.Paths[propm] = isJson ? ToJsonDotPath(lf, LoopMarker.IsMatch(propm))
                                 : LoopMarker.IsMatch(propm) ? MarkRepeatingElement(lf, propm) : lf.Path;
            }
            res.Filled = res.Paths.Count(p => p.Value.Length > 0);
            res.Blank = res.Paths.Count - res.Filled;
            res.Ok = true;
            res.Format = isJson ? "JSON" : "XML";
            return res;
        }

        /// <summary>Default trigger event per message type, used when a client sends no event code.</summary>
        public static string DefaultSubType(string msgType) => (msgType ?? "").ToUpperInvariant() switch
        {
            "ADT" => "A08", "SIU" => "S12", "MFN" => "M02", "DFT" => "P03",
            "ORU" => "R01", "BAR" => "P01", "OML" => "O21", "ORM" => "O01", _ => ""
        };

        // ── Matching ─────────────────────────────────────────────────────────────────

        private sealed class Leaf
        {
            public string Path = "";            // client path from below the root, e.g. Patient/Name/First
            public string Name = "";            // normalised leaf name
            public List<string> Ancestors = new(); // normalised ancestor names (nearest first)
            public List<XElement> AncestorEls = new();
            public bool InJsonArray;
        }

        private static IEnumerable<(int Leaf, int Score)> Score(string propm, List<Leaf> leaves)
        {
            var propmNoLoop = LoopMarker.Replace(propm, "");
            var parts = propmNoLoop.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Norm).ToList();
            if (parts.Count == 0) yield break;
            var leafName = parts[^1];
            var rowCtx = ContextsOf(parts.Take(parts.Count - 1));
            // the business object a row is about; "patient" and "header" are the generic defaults
            var specific = rowCtx.Where(c => c != "patient" && c != "header").ToHashSet();
            if (specific.Count > 0) rowCtx.Remove("patient");
            var names = new List<string> { leafName };
            if (Aliases.TryGetValue(leafName, out var al)) names.AddRange(al);

            for (int li = 0; li < leaves.Count; li++)
            {
                var lf = leaves[li];
                int nameScore = NameScore(leafName, names, lf.Name);
                if (nameScore == 0) continue;

                // client context: its parents and its own name (e.g. ProviderLastName → provider)
                var leafCtx = ContextsOf(lf.Ancestors.Append(lf.Name));
                int ctxScore = 0;
                foreach (var c in rowCtx) if (leafCtx.Contains(c)) ctxScore += 25;
                // the client value sits under a different business object → not this field
                // (visit data sits under the patient in ADT/DFT ProPM, so a visit group is not "another object")
                foreach (var c in leafCtx)
                    if (!rowCtx.Contains(c) && c != "patient" && c != "header" && c != "visit") ctxScore -= 45;
                // a row about a specific object (insurance, order, provider...) needs that object on the client side
                // (a node under another person/object is ruled out; a node under an unknown group, e.g.
                //  Location/Room, is only marked down, since the client's grouping may simply differ)
                if (specific.Count > 0 && !specific.Overlaps(leafCtx))
                    ctxScore -= leafCtx.Count == 0 || leafCtx.SetEquals(new[] { "header" }) ? 20 : 50;
                // patient / header rows prefer values that are not under another object
                if (specific.Count == 0 && leafCtx.All(c => c == "patient" || c == "header")) ctxScore += 10;

                int depthPenalty = Math.Max(0, lf.Ancestors.Count - parts.Count) * 2;
                int score = nameScore + ctxScore - depthPenalty;
                if (score >= 55) yield return (li, score);
            }
        }

        private static int NameScore(string leafName, List<string> names, string candidate)
        {
            if (candidate == leafName) return 100;
            if (names.Skip(1).Contains(candidate)) return 85;
            // A client name that is exactly another field's name or alias (MessageId, Facility...)
            // is that other field, not a partial match for this one.
            if (OwnedNames.TryGetValue(candidate, out var owners) && !owners.Contains(leafName)) return 0;
            // contained names: the client name carries this field's name, e.g. PatientFirstName ⊃ FirstName
            foreach (var n in names)
                if (n.Length >= 5 && candidate.Length > n.Length && candidate.Contains(n))
                    return n == leafName ? 70 : 60;
            // object-prefixed flat names: patient_sex → sex, appt_start → start, order_date → date
            foreach (var prefix in ObjectPrefixes)
                if (candidate.Length > prefix.Length + 1 && candidate.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var rest = candidate[prefix.Length..];
                    if (rest == leafName) return 80;
                    if (names.Skip(1).Contains(rest)) return 75;
                }
            return 0;
        }

        private static readonly string[] ObjectPrefixes =
        {
            "patient", "pat", "pt", "person", "member", "appointment", "appt", "provider", "doctor", "physician",
            "order", "specimen", "sample", "result", "obs", "observation", "insurance", "ins", "guarantor",
            "visit", "encounter", "msg", "message", "charge", "billing", "staff", "practitioner"
        };

        // every ProPM field name and alias → the ProPM leaf names it belongs to
        private static readonly Dictionary<string, HashSet<string>> OwnedNames = BuildOwnedNames();
        private static Dictionary<string, HashSet<string>> BuildOwnedNames()
        {
            var d = new Dictionary<string, HashSet<string>>();
            void Add(string name, string owner)
            {
                if (!d.TryGetValue(name, out var set)) d[name] = set = new HashSet<string>();
                set.Add(owner);
            }
            foreach (var (leaf, al) in Aliases)
            {
                Add(leaf, leaf);
                foreach (var a in al) Add(a, leaf);
            }
            return d;
        }

        private static HashSet<string> ContextsOf(IEnumerable<string> normalisedNames)
        {
            var set = new HashSet<string>();
            foreach (var n in normalisedNames)
            {
                if (n.Length == 0) continue;
                foreach (var (key, words) in Contexts)
                {
                    if (words.Any(w => n == w || (w.Length >= 5 && n.Contains(w))))
                    {
                        set.Add(key);
                        break; // first (most specific) context wins for this name
                    }
                }
            }
            // ProPM wording: DemographicEntity/Patient is the patient; MessageHeader is the header
            return set;
        }

        /// <summary>
        /// For a looped ProPM row, put [n] on the client element that repeats: the nearest
        /// ancestor with same-named siblings, else the ancestor matching the row's loop object.
        /// </summary>
        private static string MarkRepeatingElement(Leaf leaf, string propm)
        {
            var parts = leaf.Path.Split('/');
            // AncestorEls are nearest-first; parts are root-first (leaf last)
            int depth = parts.Length - 1;
            for (int i = 0; i < leaf.AncestorEls.Count && i < depth; i++)
            {
                var el = leaf.AncestorEls[i];
                if (el.Parent != null && el.Parent.Elements().Count(s => s.Name.LocalName == el.Name.LocalName) > 1)
                    return Insert(parts, depth - 1 - i);
            }
            var m = LoopMarker.Match(propm);
            var loopObj = Norm(propm[..m.Index].Split('/').Last());
            var loopCtx = ContextsOf(new[] { loopObj });
            for (int i = 0; i < leaf.AncestorEls.Count && i < depth; i++)
                if (ContextsOf(new[] { leaf.Ancestors[i] }).Overlaps(loopCtx))
                    return Insert(parts, depth - 1 - i);
            return leaf.Path;

            static string Insert(string[] p, int idx)
            {
                var copy = (string[])p.Clone();
                copy[idx] += "[n]";
                return string.Join("/", copy);
            }
        }

        // ── Parsing helpers ──────────────────────────────────────────────────────────

        private static List<Leaf> CollectLeaves(XElement root)
        {
            var list = new List<Leaf>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var el in root.Descendants())
            {
                if (el.HasElements) continue;
                var anc = el.Ancestors().TakeWhile(a => a != root).ToList();   // nearest first
                var path = string.Join("/", anc.AsEnumerable().Reverse().Select(a => a.Name.LocalName).Append(el.Name.LocalName));
                if (!seen.Add(path)) continue;   // repetitions share one path
                list.Add(new Leaf
                {
                    Path = path,
                    Name = Norm(el.Name.LocalName),
                    Ancestors = anc.Select(a => Norm(a.Name.LocalName)).ToList(),
                    AncestorEls = anc,
                    InJsonArray = el.Attribute("_arr") != null || anc.Any(a => a.Attribute("_arr") != null)
                });
            }
            return list;
        }

        private static XElement? ParseXml(string text)
        {
            var doc = SafeParse(text);
            if (doc?.Root != null) return doc.Root;
            var decl = Regex.Match(text, @"^<\?xml[^>]*\?>");
            doc = SafeParse("<Root>" + (decl.Success ? text[decl.Length..] : text) + "</Root>");
            return doc?.Root;
        }

        private static XDocument? SafeParse(string text)
        {
            try
            {
                var s = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var xr = XmlReader.Create(new StringReader(text), s);
                return XDocument.Load(xr);
            }
            catch { return null; }
        }

        /// <summary>
        /// JSON → element tree for mapping: keys become element names (made XML-safe with
        /// <see cref="JsonKeyToXmlName"/>) and every array item repeats its key. Used by the engine
        /// so JSON clients get the same loop support as XML clients.
        /// </summary>
        public static XDocument? JsonToXmlDocument(string json)
        {
            var root = JsonToXml(json, allItems: true);
            return root == null ? null : new XDocument(root);
        }

        /// <summary>The XML element name used for a JSON key.</summary>
        public static string JsonKeyToXmlName(string key)
        {
            var s = Regex.Replace(key ?? "", @"[^A-Za-z0-9_.\-]", "_");
            return s.Length == 0 || (!char.IsLetter(s[0]) && s[0] != '_') ? "_" + s : s;
        }

        /// <summary>JSON → element tree (keys = element names; array items repeat the key, marked _arr).</summary>
        private static XElement? JsonToXml(string json, bool allItems = false)
        {
            try
            {
                using var d = JsonDocument.Parse(json);
                var root = new XElement("Root");
                Add(root, "Root", d.RootElement, false, allItems);
                return root;
            }
            catch { return null; }

            static void Add(XElement parent, string name, JsonElement v, bool isArrayItem, bool all)
            {
                switch (v.ValueKind)
                {
                    case JsonValueKind.Object:
                        var o = parent.Name.LocalName == "Root" && name == "Root" && !isArrayItem ? parent : new XElement(SafeName(name));
                        if (isArrayItem) o.SetAttributeValue("_arr", "1");
                        foreach (var p in v.EnumerateObject()) Add(o, p.Name, p.Value, false, all);
                        if (o != parent) parent.Add(o);
                        break;
                    case JsonValueKind.Array:
                        foreach (var item in v.EnumerateArray()) { Add(parent, name, item, true, all); if (!all) break; }
                        break;
                    default:
                        var leaf = new XElement(SafeName(name), v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString());
                        if (isArrayItem) leaf.SetAttributeValue("_arr", "1");
                        parent.Add(leaf);
                        break;
                }
            }
            static string SafeName(string n) => JsonKeyToXmlName(n);
        }

        /// <summary>Client path in the JSON dot form the engine flattens to (array items as [0]).</summary>
        private static string ToJsonDotPath(Leaf leaf, bool looped = false)
        {
            var els = leaf.AncestorEls.AsEnumerable().Reverse().ToList();
            var parts = new List<string>();
            // looped rows: the innermost array carries every item ([n]); other arrays use item [0]
            int loopAt = looped ? els.FindLastIndex(e => e.Attribute("_arr") != null) : -1;
            for (int i = 0; i < els.Count; i++)
                parts.Add(els[i].Name.LocalName + (els[i].Attribute("_arr") != null ? (i == loopAt ? "[n]" : "[0]") : ""));
            var last = leaf.Path.Split('/').Last();
            parts.Add(last);
            return string.Join(".", parts);
        }

        private static string Norm(string s) => NonAlnum.Replace((s ?? "").ToLowerInvariant(), "");

        private static Result NoMapping(Result r, string format)
        {
            r.Ok = true;
            r.NoMappingNeeded = true;
            r.Format = format;
            return r;
        }
    }
}
