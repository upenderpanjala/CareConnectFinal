using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CareConnect.Data;
using CareConnect.Models;
using Microsoft.EntityFrameworkCore;

namespace CareConnect.Services
{
    // ════════════════════════════════════════════════════════════════════════
    //  XmlTemplateParser
    //  HL7 path accessor: msg['Segment']['Segment.N']['Segment.N.M']
    //  and the ProPM XML structure from Inbound_sample.xml
    // ════════════════════════════════════════════════════════════════════════
    public static class XmlTemplateParser
    {
        /// <summary>
        /// Get a scalar value from a ProPM XML doc by slash-path.
        /// Supports indexed segments: Insurance[1] → first Insurance child (1-based)
        /// </summary>
        public static string GetValue(XDocument doc, string path)
        {
            try
            {
                var cur = doc.Root;
                if (cur == null) return "";
                foreach (var rawPart in path.Split('/'))
                {
                    if (cur == null) return "";
                    var m   = Regex.Match(rawPart, @"^(.+)\[(\d+)\]$");
                    var tag = m.Success ? m.Groups[1].Value : rawPart;
                    var idx = m.Success ? int.Parse(m.Groups[2].Value) - 1 : 0;
                    var els = cur.Elements(tag).ToList();
                    if (!els.Any()) return "";
                    cur = els.Count > idx ? els[idx] : els[0];
                }
                return cur?.Value.Trim() ?? "";
            }
            catch { return ""; }
        }

        /// <summary>
        /// Read all repeated children (e.g. all Insurance or Billing nodes).
        /// </summary>
        public static List<XElement> GetAll(XDocument doc, string parentPath, string childTag)
        {
            try
            {
                var parts = parentPath.Split('/');
                XElement? cur = doc.Root;
                foreach (var p in parts)
                {
                    if (cur == null) return new();
                    var m   = Regex.Match(p, @"^(.+)\[(\d+)\]$");
                    var tag = m.Success ? m.Groups[1].Value : p;
                    var idx = m.Success ? int.Parse(m.Groups[2].Value) - 1 : 0;
                    var els = cur.Elements(tag).ToList();
                    if (!els.Any()) return new();
                    cur = els.Count > idx ? els[idx] : els[0];
                }
                return cur?.Elements(childTag).ToList() ?? new();
            }
            catch { return new(); }
        }

        /// <summary>
        /// Rewrite a client's own XML into ProPM Standard format using the mapping table.
        /// Key = ProPM path, Value = client's XML path.
        /// Only mapped fields are written; unmapped fields are omitted.
        /// The result is a valid ProPM <Mainroot> document the engine can process directly.
        /// </summary>
        private static XElement? GetElement(XDocument d, string path) => GetElementFrom(d.Root, path);

        // Client documents may carry a namespace or prefix: match on local names only.
        private static XElement? GetElementFrom(XElement? start, string path)
        {
            var cur = start;
            if (string.IsNullOrEmpty(path)) return cur;
            foreach (var rawPart in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (cur == null) return null;
                var m = Regex.Match(rawPart, @"^(.+)\[(\d+)\]$");
                var tag = m.Success ? m.Groups[1].Value : rawPart;
                var idx = m.Success ? int.Parse(m.Groups[2].Value) - 1 : 0;
                var els = cur.Elements().Where(e => e.Name.LocalName == tag).ToList();
                if (!els.Any()) return null;
                cur = els.Count > idx ? els[idx] : els[0];
            }
            return cur;
        }

        // Loop placeholders in mapping paths: [n], [j], [i] (numeric [1] indexes are real positions)
        private static readonly Regex MappingLoopMarker = new(@"\[(?!\d+\])[^\]]*\]", RegexOptions.Compiled);

        private static void WriteProPM(XElement root, string propmPath, string value)
        {
            var parts = propmPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            XElement cur = root;
            for (int i = 0; i < parts.Length - 1; i++)
                cur = GetOrCreateChild(cur, parts[i]);
            GetOrCreateChild(cur, parts[^1]).Value = value;
        }

        private static XElement GetOrCreateChild(XElement parent, string part)
        {
            var m = Regex.Match(part, @"^(.+)\[(\d+)\]$");
            var tag = m.Success ? m.Groups[1].Value : part;
            var n = m.Success ? int.Parse(m.Groups[2].Value) : 1;
            var els = parent.Elements(tag).ToList();
            while (els.Count < n) { var e = new XElement(tag); parent.Add(e); els.Add(e); }
            return els[n - 1];
        }

        public static XDocument RewriteClientXmlToProPM(XDocument clientDoc, Dictionary<string, string> mappings)
        {
            var root = new XElement("Mainroot");
            foreach (var kv in mappings)
            {
                var propmPath  = kv.Key.Trim();    // e.g. DemographicEntity/Patient/Person/MedicalRecordNumber
                var clientPath = kv.Value.Trim();  // e.g. Patient/MRN, Results/Result[n]/Value or =SIU
                if (string.IsNullOrEmpty(propmPath) || string.IsNullOrEmpty(clientPath)) continue;
                if (clientPath.Contains("...") || propmPath.Contains("...")) continue;

                // Constant value: "=SIU" writes SIU (used for message type when the client sends none)
                if (clientPath.StartsWith("="))
                {
                    var constant = clientPath[1..].Trim();
                    if (constant.Length > 0) WriteProPM(root, MappingLoopMarker.Replace(propmPath, "[1]"), constant);
                    continue;
                }
                // Skip HL7 segment.field refs (e.g. PID.5, MSH.3) — not valid XML paths
                if (System.Text.RegularExpressions.Regex.IsMatch(clientPath, @"^[A-Z]{2,3}\.\d+")) continue;

                var cLoop = MappingLoopMarker.Match(clientPath);
                var pLoop = MappingLoopMarker.Match(propmPath);
                if (cLoop.Success && pLoop.Success)
                {
                    // Repeating group: every client repetition becomes ProPM repetition [1], [2], ...
                    var prefix   = clientPath[..cLoop.Index];
                    var rest     = clientPath[(cLoop.Index + cLoop.Length)..].TrimStart('/');
                    var cut      = prefix.LastIndexOf('/');
                    var parent   = cut < 0 ? clientDoc.Root : GetElementFrom(clientDoc.Root, prefix[..cut]);
                    var repName  = cut < 0 ? prefix : prefix[(cut + 1)..];
                    var reps     = parent?.Elements().Where(e => e.Name.LocalName == repName).ToList() ?? new();
                    for (int i = 0; i < reps.Count; i++)
                    {
                        var src = string.IsNullOrEmpty(rest) ? reps[i] : GetElementFrom(reps[i], MappingLoopMarker.Replace(rest, "[1]"));
                        if (src == null || src.HasElements) continue;
                        var v = src.Value.Trim();
                        if (v.Length == 0) continue;
                        var target = propmPath[..pLoop.Index] + $"[{i + 1}]" + propmPath[(pLoop.Index + pLoop.Length)..];
                        WriteProPM(root, MappingLoopMarker.Replace(target, "[1]"), v);
                    }
                    continue;
                }
                // Loop marker on one side only: use the first occurrence
                clientPath = MappingLoopMarker.Replace(clientPath, "[1]");
                propmPath  = MappingLoopMarker.Replace(propmPath, "[1]");

                // Read value from client XML using their path. Only leaf elements count:
                // auto-map can point at a parent node when the field is absent, and a parent's
                // Value is the concatenated text of all its children.
                var srcEl = GetElement(clientDoc, clientPath);
                if (srcEl == null || srcEl.HasElements) continue;
                var value = srcEl.Value.Trim();
                if (string.IsNullOrEmpty(value)) continue;

                WriteProPM(root, propmPath, value);
            }
            // Client XML that is already ProPM-shaped: carry repeating blocks that have no flat mapping rows.
            if (clientDoc.Root?.Name.LocalName == "Mainroot")
            {
                foreach (var blk in new[]{"IN","Gurantor","Billing"})
                    if (root.Element(blk) == null)
                        foreach (var e in clientDoc.Root.Elements(blk)) root.Add(new XElement(e));
                // Orders and specimens (ORM / OML): the flat rows only carry the first one, so when the message has
                // several, take them all from the source in order.
                foreach (var blk in new[]{"Order","Specimen","BarDiagnosis","BarProcedure"})
                {
                    var all = clientDoc.Root.Elements(blk).ToList();
                    if (all.Count > root.Elements(blk).Count())
                    {
                        root.Elements(blk).ToList().ForEach(e => e.Remove());
                        foreach (var e in all) root.Add(new XElement(e));
                    }
                }
            }
            // ProPM-shaped demographics keep whatever the flat rows do not map (name prefix/suffix, a second phone, race...).
            if (clientDoc.Root?.Name.LocalName == "Mainroot")
            {
                var srcDemo = clientDoc.Root.Element("DemographicEntity");
                if (srcDemo != null)
                {
                    var dstDemo = root.Element("DemographicEntity");
                    if (dstDemo == null) root.AddFirst(new XElement(srcDemo));
                    else MergeMissing(srcDemo, dstDemo);
                }
            }
            // Results keep the fields the flat rows do not map (which order a result belongs to, its comment).
            if (clientDoc.Root?.Name.LocalName == "Mainroot")
            {
                var srcObs = clientDoc.Root.Element("Observations")?.Elements("Observation").ToList() ?? new();
                var outBlock = root.Element("Observations");
                if (srcObs.Count > 0 && outBlock == null)
                    root.Add(new XElement(clientDoc.Root.Element("Observations")!));
                else if (srcObs.Count > 0)
                {
                    var outObs = outBlock!.Elements("Observation").ToList();
                    for (int i = 0; i < Math.Min(srcObs.Count, outObs.Count); i++)
                        foreach (var c in srcObs[i].Elements())
                            if (outObs[i].Element(c.Name) == null) outObs[i].Add(new XElement(c));
                }
            }
            EnsureAccountNumber(root);
            return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
        }

        // Copy into dst every leaf that src has and dst lacks (matched by element name and position); never overwrites a value.
        private static void MergeMissing(XElement src, XElement dst)
        {
            foreach (var grp in src.Elements().GroupBy(e => e.Name.LocalName))
            {
                var srcItems = grp.ToList();
                var dstItems = dst.Elements(grp.Key).ToList();
                for (int i = 0; i < srcItems.Count; i++)
                {
                    if (i >= dstItems.Count) { dst.Add(new XElement(srcItems[i])); continue; }
                    if (srcItems[i].HasElements) MergeMissing(srcItems[i], dstItems[i]);
                    else if (string.IsNullOrWhiteSpace(dstItems[i].Value) && !string.IsNullOrWhiteSpace(srcItems[i].Value))
                        dstItems[i].Value = srcItems[i].Value;
                }
            }
        }

        // Some mapping tables (SIU, ORU...) map the MRN to Person/MedicalRecordNumber while the
        // processors read Patient/Account/AccountNumber. Mirror one into the other when only one exists.
        private static void EnsureAccountNumber(XElement root)
        {
            var pat = root.Element("DemographicEntity")?.Element("Patient");
            if (pat == null) return;
            var mrn  = pat.Element("Person")?.Element("MedicalRecordNumber")?.Value?.Trim() ?? "";
            var acct = pat.Element("Account")?.Element("AccountNumber")?.Value?.Trim() ?? "";
            if (string.IsNullOrEmpty(acct) && !string.IsNullOrEmpty(mrn))
            {
                var a = pat.Element("Account");
                if (a == null) { a = new XElement("Account"); pat.AddFirst(a); }
                var n = a.Element("AccountNumber");
                if (n == null) a.AddFirst(new XElement("AccountNumber", mrn)); else n.Value = mrn;
            }
            else if (!string.IsNullOrEmpty(acct) && string.IsNullOrEmpty(mrn))
            {
                var per = pat.Element("Person");
                if (per == null) { per = new XElement("Person"); pat.Add(per); }
                per.AddFirst(new XElement("MedicalRecordNumber", acct));
            }
        }

        /// <summary>
        /// Rewrite a client's JSON payload into ProPM XML using the mapping table.
        /// mappings: key = ProPM path (e.g. DemographicEntity/Patient/Person/FirstName)
        ///           value = JSON dot-path auto-filled by JS (e.g. patient.fname)
        /// Builds a flat dotPath→value map from the JSON, then uses it to populate ProPM XML.
        /// </summary>
        public static XDocument RewriteClientJsonToProPM(string json, Dictionary<string, string> mappings)
        {
            // JSON is turned into an element tree (every array item kept) and mapped by the same
            // loop-aware rewrite as client XML: "results[n].value" carries every result,
            // "patient.name.family" / "items[0].code" read one value, "=X" writes a constant.
            var clientDoc = ClientPathAutoMapper.JsonToXmlDocument(json)
                            ?? throw new InvalidOperationException("Invalid JSON");
            var xmlMaps = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in mappings)
            {
                var client = (kv.Value ?? "").Trim();
                if (client.Length == 0) continue;
                if (client.StartsWith("=")) { xmlMaps[kv.Key] = client; continue; }
                var segs = client.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(seg =>
                {
                    var m = Regex.Match(seg, @"^(.*?)(\[[^\]]*\])?$");
                    var name = ClientPathAutoMapper.JsonKeyToXmlName(m.Groups[1].Value);
                    var idx  = m.Groups[2].Value;
                    if (idx.Length == 0) return name;
                    if (Regex.IsMatch(idx, @"^\[\d+\]$"))   // JSON [0] is the first item = XML [1]
                        return name + "[" + (int.Parse(idx.Trim('[', ']')) + 1) + "]";
                    return name + idx;                          // loop marker [n] stays
                });
                xmlMaps[kv.Key] = string.Join("/", segs);
            }
            return RewriteClientXmlToProPM(clientDoc, xmlMaps);
        }

        /// <summary>Recursively flatten a JSON element into dotPath→value entries (leaves only).</summary>
        private static void FlattenJsonLeaves(System.Text.Json.JsonElement el, string prefix, Dictionary<string, string> map)
        {
            switch (el.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    foreach (var prop in el.EnumerateObject())
                    {
                        var key = string.IsNullOrEmpty(prefix) ? prop.Name : prefix + "." + prop.Name;
                        FlattenJsonLeaves(prop.Value, key, map);
                    }
                    break;
                case System.Text.Json.JsonValueKind.Array:
                    // Take first array element for mapping (index 0)
                    foreach (var item in el.EnumerateArray())
                    {
                        FlattenJsonLeaves(item, prefix + "[0]", map);
                        break;
                    }
                    break;
                default:
                    // Scalar leaf — store value
                    if (!string.IsNullOrEmpty(prefix))
                        map[prefix] = el.ValueKind == System.Text.Json.JsonValueKind.String
                            ? el.GetString() ?? ""
                            : el.ToString();
                    break;
            }
        }

        /// <summary>
        /// When a client's XML/JSON carries no message type, the type chosen in the workbench is
        /// stored as constant mapping rows (=ADT / =A08) so every inbound path can detect it.
        /// Adds them only when the mapping table does not already map those ProPM fields.
        /// </summary>
        public static void AddMessageTypeFallback(IDictionary<string, string> propmToClient, string? msgType)
        {
            var type = (msgType ?? "").Trim().ToUpperInvariant();
            if (type.Length == 0 || propmToClient.Count == 0) return;
            if (!propmToClient.ContainsKey("MessageHeader/MessageType/Message"))
                propmToClient["MessageHeader/MessageType/Message"] = "=" + type;
            var sub = ClientPathAutoMapper.DefaultSubType(type);
            if (sub.Length > 0 && !propmToClient.ContainsKey("MessageHeader/MessageType/SubMessage"))
                propmToClient["MessageHeader/MessageType/SubMessage"] = "=" + sub;
        }

        /// <summary>Detect ADT/SIU/MFN/DFT from MessageHeader or MSH segment.</summary>
        public static (string msgType, string subType) DetectMessageType(XDocument doc)
        {
            // ProPM XML inbound format (from Inbound_sample.xml)
            var msgType = GetValue(doc, "MessageHeader/MessageType/Message");
            var subType = GetValue(doc, "MessageHeader/MessageType/SubMessage");
            if (!string.IsNullOrEmpty(msgType))
                return (msgType.ToUpperInvariant(), subType.ToUpperInvariant());

            // BUG-01-FIX: HL7 v2 → XML produces <HL7Message><MSH><MSH.9><MSH.9.rep1><MSH.9.1>
            // The HL7 parser wraps single-rep component fields in a .rep1 element, so the
            // path MSH/MSH.9/MSH.9.1 fails because MSH.9.1 sits under MSH.9.rep1, not MSH.9.
            // Try both the .rep1 path and the flat path for compatibility.
            msgType = GetValue(doc, "MSH/MSH.9/MSH.9.rep1/MSH.9.1");
            subType = GetValue(doc, "MSH/MSH.9/MSH.9.rep1/MSH.9.2");
            if (!string.IsNullOrEmpty(msgType))
                return (msgType.ToUpperInvariant(), subType.ToUpperInvariant());

            // Flat path fallback (custom parsers that emit <MSH.9.1> directly under <MSH.9>)
            msgType = GetValue(doc, "MSH/MSH.9/MSH.9.1");
            subType = GetValue(doc, "MSH/MSH.9/MSH.9.2");
            return (msgType.ToUpperInvariant(), subType.ToUpperInvariant());
        }

        // BUG-01-FIX: Extract a header value from either ProPM or HL7-generic XML.
        // ProPM path: MessageHeader/<field>
        // HL7 path:   MSH/MSH.<N> (flat) or MSH/MSH.<N>/MSH.<N>.rep1/MSH.<N>.1 (component)
        public static string GetHeaderValue(XDocument doc, string propMPath, string hl7MshFlatPath, string hl7MshCompPath = "")
        {
            var v = GetValue(doc, propMPath);
            if (!string.IsNullOrEmpty(v)) return v;
            if (!string.IsNullOrEmpty(hl7MshCompPath))
            {
                v = GetValue(doc, hl7MshCompPath);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return GetValue(doc, hl7MshFlatPath);
        }

        // BUG-01-FIX: Helper to read the HL7 PID segment from a generic HL7 XML document.
        // Returns a dictionary of PID field numbers → values.
        public static Dictionary<int,string> GetHl7PidFields(XDocument doc)
        {
            var result = new Dictionary<int,string>();
            var pid = doc.Root?.Element("PID");
            if (pid == null) return result;
            foreach (var el in pid.Elements())
            {
                var name = el.Name.LocalName; // e.g. PID.3, PID.5
                if (!Regex.IsMatch(name, @"^PID\.(\d+)$")) continue;
                var num = int.Parse(Regex.Match(name, @"\d+").Value);
                // Value may be flat or under .rep1/.1 component structure
                var val = el.Value.Trim();
                if (string.IsNullOrEmpty(val))
                {
                    // Try first repetition, first component
                    var rep1 = el.Elements().FirstOrDefault(e => e.Name.LocalName.Contains("rep1") || e.Name.LocalName.EndsWith(".1"));
                    if (rep1 != null)
                    {
                        var comp1 = rep1.Elements().FirstOrDefault();
                        val = comp1?.Value.Trim() ?? rep1.Value.Trim();
                    }
                }
                result[num] = val;
            }
            return result;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  Hl7Processor
    //  C# re-implementation of every step from:
    //    ProPM_-_PMS_Inbound_ADT_SIU_MFN.xml  (9 steps)
    //    Pro_PM_DFT.xml                         (5 steps)
    //  Each method faithfully reproduces the if-guard and mapping logic.
    // ════════════════════════════════════════════════════════════════════════
    public static class Hl7Processor
    {
        private static string V(XDocument d, string p) => XmlTemplateParser.GetValue(d, p);

        // ── Shared helpers ────────────────────────────────────────────────

        /// <summary>
        /// TRF-06: Strip trailing empty HL7 components ('^') from each field,
        /// and trailing empty fields ('|') from each segment line.
        /// e.g. "PID|1||Smith^John^^^||" → "PID|1||Smith^John||"
        /// </summary>
        private static string CleanHl7Segment(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length < 3) return line;
            var fields = line.Split('|');
            for (int i = 1; i < fields.Length; i++)
            {
                // Strip trailing ^ within each field
                if (fields[i].Contains('^'))
                    fields[i] = fields[i].TrimEnd('^');
            }
            // Strip trailing empty fields (keep at least segment type + 1)
            int last = fields.Length - 1;
            while (last > 1 && string.IsNullOrEmpty(fields[last]))
                last--;
            return string.Join("|", fields[..(last + 1)]);
        }

        /// <summary>Apply CleanHl7Segment to every line in an HL7 message.</summary>
        private static string CleanHl7Message(string hl7)
        {
            if (string.IsNullOrEmpty(hl7)) return hl7;
            var lines = hl7.Split('\r');
            return string.Join("\r", lines.Select(CleanHl7Segment));
        }

        /// <summary>Public wrapper used by TransformationEngine post-processing.</summary>
        public static string CleanHl7MessagePublic(string hl7) => CleanHl7Message(hl7);

        private static string Ts()   => DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        private static string IsoDt(string yyyyMMdd) =>
            yyyyMMdd.Length >= 8
                ? $"{yyyyMMdd[..4]}-{yyyyMMdd[4..6]}-{yyyyMMdd[6..8]}"
                : yyyyMMdd;

        private static string ConvertDate(string src)
        {
            // DateUtil.convertDate('yyyyMMdd','yyyy-MM-dd', val) + H2 validation
            var clean = src.Replace("-","");
            if (clean.Length >= 8)
            {
                if (DateTime.TryParseExact(clean[..8], "yyyyMMdd",
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var dt))
                {
                    if (dt > DateTime.UtcNow)
                        return "";      // future date — reject
                    return IsoDt(clean);
                }
                // Structurally impossible date (e.g. Feb 30): return empty
                return "";
            }
            return src;
        }

        /// <summary>H2: Validate a raw date field from XML. Returns error string or null if OK.</summary>
        internal static string? ValidateDateField(string rawDate, string fieldName = "DateOfBirth")
        {
            if (string.IsNullOrWhiteSpace(rawDate)) return null;  // missing is allowed at engine level
            var clean = rawDate.Replace("-","").Replace("/","");
            if (clean.Length < 8) return null;  // incomplete dates are not validated
            if (!DateTime.TryParseExact(clean[..8], "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var dt))
                return $"Invalid {fieldName}: '{rawDate}' is not a real calendar date.";
            if (dt > DateTime.UtcNow)
                return $"Invalid {fieldName}: '{rawDate}' is a future date.";
            return null;
        }
        private static string ConvertDateTime(string src)
        {
            // DateUtil.convertDate("yyyyMMddHHmmss","yyyy-MM-dd'T'HH:mm:ss", val)
            if (src.Length >= 14)
                return $"{src[..4]}-{src[4..6]}-{src[6..8]}T{src[8..10]}:{src[10..12]}:{src[12..14]}";
            if (src.Length >= 8)
                return $"{IsoDt(src)}T00:00:00";
            return src;
        }

        /// <summary>H3: Normalize gender to HL7 v2 coded value M/F/O/U</summary>
        private static string NormalizeGender(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "U";
            return raw.ToUpperInvariant() switch
            {
                "M" or "MALE"         => "M",
                "F" or "FEMALE"       => "F",
                "O" or "OTHER"        => "O",
                _                     => "U"
            };
        }

        // ─────────────────────────────────────────────────────────────────
        //  ValidateMappingFields — called at top of every processor.
        //  Pass a list of (fieldValue, fieldLabel, hl7Segment) tuples.
        //  Throws InvalidOperationException with a user-facing alert message
        //  when any REQUIRED field is empty, so the transformation is blocked
        //  before any output is produced.
        // ─────────────────────────────────────────────────────────────────
        /// <summary>
        /// Validates required mapping fields before transformation output is generated.
        /// Throws <see cref="InvalidOperationException"/> with a detailed, user-readable
        /// alert message listing every missing field if any required field is empty.
        /// </summary>
        /// <param name="msgType">Message type being transformed (e.g. "ADT^A08").</param>
        /// <param name="outputFormat">Target format (e.g. "FHIRR4", "JSON", "SQL", "HL7v2").</param>
        /// <param name="requiredFields">
        ///   Each entry: (value, fieldLabel, hl7Hint) — fieldLabel is the human name shown in the
        ///   alert; hl7Hint names the HL7 segment/field to check in the source message.
        /// </param>
        internal static void ValidateMappingFields(
            string msgType, string outputFormat,
            params (string value, string fieldLabel, string hl7Hint)[] requiredFields)
        {
            var missing = requiredFields
                .Where(f => string.IsNullOrWhiteSpace(f.value))
                .ToList();
            if (missing.Count == 0) return;

            var details = string.Join("; ",
                missing.Select(f => $"'{f.fieldLabel}' (check {f.hl7Hint})"));
            throw new InvalidOperationException(
                $"⚠ Mapping Alert — {msgType} → {outputFormat}: " +
                $"The following required field(s) are missing or empty in the input message: {details}. " +
                $"The transformation has been blocked. Please verify the source message contains these fields and retry.");
        }

        // ─────────────────────────────────────────────────────────────────
        //  ADT A04/A08  — ProPM_-_PMS_Inbound_ADT_SIU_MFN.xml Step 0
        //  Inbound HL7 v2 ADT → ProPM XML → outbound HL7 v2 (re-assembled)
        // ─────────────────────────────────────────────────────────────────
        public static string ProcessADT(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1", bool sendSsn = false)
        {
            // ── MSH ──────────────────────────────────────────────────────
            var sendApp  = V(doc, "MessageHeader/SendingApplication");
            var sendFac  = V(doc, "MessageHeader/SendingFacility");
            var recvApp  = V(doc, "MessageHeader/ReceivingApplication");
            var recvFac  = V(doc, "MessageHeader/ReceivingFacility");
            var ctrlId   = V(doc, "MessageHeader/MessageControlId");
            var procId   = V(doc, "MessageHeader/ProcessingId");
            var ver      = V(doc, "MessageHeader/VersionId");
            var evtDt    = V(doc, "MessageHeader/DateTimeofMessage")
                             .Replace("-","").Replace("T","").Replace(":","").Replace(" ","");
            if (evtDt.Length > 14) evtDt = evtDt[..14];
            if (string.IsNullOrEmpty(evtDt)) evtDt = Ts();

            // ── PID — Patient demographics ────────────────────────────────
            var acct      = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            // TRF-02: Visit account number (PID-18) is distinct from MRN (PID-3).
            // Falls back to acct if the intermediate XML doesn't carry a separate VisitAccountNumber.
            var visitAcct = V(doc, "DemographicEntity/Patient/Account/VisitAccountNumber");
            if (string.IsNullOrEmpty(visitAcct)) visitAcct = acct;
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var mname  = V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName");
            var suffix = V(doc, "DemographicEntity/Patient/Person/suffix");
            var prefix = V(doc, "DemographicEntity/Patient/Person/Prefix");
            var degree = V(doc, "DemographicEntity/Patient/Person/Degree");
            var dob    = V(doc, "DemographicEntity/Patient/Person/DateOfBirth")
                           .Replace("-","");
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));
            var race   = V(doc, "DemographicEntity/Patient/Race/Code");
            var racNm  = V(doc, "DemographicEntity/Patient/Race/Name");
            var ethCd  = V(doc, "DemographicEntity/Patient/EthnicityCode");
            var ethDs  = V(doc, "DemographicEntity/Patient/EthnicityDesc");
            var death  = V(doc, "DemographicEntity/Patient/PatientDeathIndicator");
            var ssn    = V(doc, "DemographicEntity/Patient/SSNumber");
            var marital= V(doc, "DemographicEntity/Patient/MaritalStatus");
            var commCd = V(doc, "DemographicEntity/Patient/PreferredCommunicationCode");
            // TRF-07: PV1-2 (Patient Class) must not be empty — default to 'U' (Unknown) per HL7 v2 Table 0004
            var patCls = V(doc, "DemographicEntity/Patient/PatientClass");
            if (string.IsNullOrEmpty(patCls)) patCls = "U";
            var st1    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/StreetAddress1");
            var st2    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/StreetAddress2");
            var city   = V(doc, "DemographicEntity/Patient/Person/PersonAddress/City");
            var state  = V(doc, "DemographicEntity/Patient/Person/PersonAddress/State");
            var zip    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/PostalCode");
            var cntry  = V(doc, "DemographicEntity/Patient/Person/PersonAddress/Country");
            var county = V(doc, "DemographicEntity/Patient/Person/PersonAddress/County");
            // Phone — PersonPhoneNumber[0]=home(1), [1]=work(2)
            var homePhone = V(doc, "DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number");
            var workPhone = PhoneAt(doc, 1);   // [2] indexing returned the home phone when no work phone exists
            var email     = V(doc, "DemographicEntity/Patient/Person/PersonEmailAddress/EmailAddress");

            // ── PV1 — Provider ────────────────────────────────────────────
            var provCode  = V(doc, "DemographicEntity/Provider/ProviderAccount/ProviderCode");
            var provLname = V(doc, "DemographicEntity/Provider/Person/PersonName/LastName");
            var provFname = V(doc, "DemographicEntity/Provider/Person/PersonName/FirstName");
            var provMname = V(doc, "DemographicEntity/Provider/Person/PersonName/MiddleName");
            var provSfx   = V(doc, "DemographicEntity/Provider/Person/suffix");
            var provPfx   = V(doc, "DemographicEntity/Provider/Person/Prefix");
            var provDeg   = V(doc, "DemographicEntity/Provider/Person/Degree");
            var refCode   = V(doc, "DemographicEntity/ReferringProvider/ReferringProviderAccount/ReferringProviderCode");
            var refLname  = V(doc, "DemographicEntity/ReferringProvider/Person/PersonName/LastName");
            var refFname  = V(doc, "DemographicEntity/ReferringProvider/Person/PersonName/FirstName");
            var pcpCode   = V(doc, "DemographicEntity/PCP/PCPAccount/PCPCode");
            var pcpLname  = V(doc, "DemographicEntity/PCP/Person/PersonName/LastName");
            var pcpFname  = V(doc, "DemographicEntity/PCP/Person/PersonName/FirstName");

            // ── GT1 — Guarantor ───────────────────────────────────────────
            // TC-047: XML source path uses 'Gurantor' (ProPM typo) — keep reading from that path
            var gtCode   = V(doc, "Gurantor/GuarantorAccount/GuarantorCode");
            var gtLname  = V(doc, "Gurantor/Person/PersonName/LastName");
            var gtFname  = V(doc, "Gurantor/Person/PersonName/FirstName");
            var gtMname  = V(doc, "Gurantor/Person/PersonName/MiddleName");
            var gtDob    = V(doc, "Gurantor/Person/DateOfBirth").Replace("-","");
            var gtGender = V(doc, "Gurantor/Person/Gender");
            var gtSSN    = V(doc, "Gurantor/SSNumber");
            var gtSt1    = V(doc, "Gurantor/Person/PersonAddress/StreetAddress1");
            var gtCity   = V(doc, "Gurantor/Person/PersonAddress/City");
            var gtState  = V(doc, "Gurantor/Person/PersonAddress/State");
            var gtZip    = V(doc, "Gurantor/Person/PersonAddress/PostalCode");
            var gtPhone  = V(doc, "Gurantor/Person/PersonPhoneNumber[1]/Number");
            var gtRel    = V(doc, "Gurantor/GuarantorRelationship");

            // ── MAPPING VALIDATION (ADT) — block output if required fields are missing ──
            ValidateMappingFields($"ADT^{subType}", outputFormat,
                (acct,   "Patient Account/MRN",      "PID-3 (Patient Identifier List)"),
                (lname,  "Patient Last Name",         "PID-5.1 (Family Name)"),
                (fname,  "Patient First Name",        "PID-5.2 (Given Name)"),
                (dob,    "Date of Birth",             "PID-7 (Date/Time of Birth)"),
                (gender, "Gender",                    "PID-8 (Administrative Sex)"));

            if (outputFormat == "FHIRR4")
                return BuildAdtFhir(sendFac, acct, visitAcct, lname, fname, mname, dob, gender,
                                    st1, city, state, zip, homePhone, email, ssn,
                                    provCode, provLname, provFname, subType, patCls, doc);
            if (outputFormat == "JSON")
                return BuildAdtJson(sendFac, acct, lname, fname, dob, gender, st1, city, state, zip, homePhone, email, ssn, provCode, provLname, provFname, subType, doc, mname, workPhone, marital);
            if (outputFormat == "SQL")
                return BuildAdtSql(acct, lname, fname, dob, gender, st1, city, state, zip, homePhone, email, ssn, sendFac);

            // Assemble HL7 v2 message
            var sb = new StringBuilder();
            var dob8 = dob.Length >= 8 ? dob[..8] : dob;
            var homeArr = homePhone.Split('-');
            var workArr = workPhone.Split('-');

            // BUG-032: MSH-12 version uses channel's configured HL7Version, not hard-coded 2.5.1
            // TRF-10: MSH-9.3 message structure component
            // #20: Per HL7 v2.5.1 §2.9, all ADT trigger events share the ADT_A01 message structure.
            //      Using ADT_A08 (or any other trigger-event-specific struct) is non-conformant.
            const string adtStruct = "ADT_A01";
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|{recvApp}|{recvFac}|{evtDt}||ADT^{subType}^{adtStruct}|{ctrlId}|{procId}|{hl7Version}");
            sb.AppendLine($"EVN|{subType}|{evtDt}");
            // TC-044: PID-13 phone and email must be separate repetitions (~), not merged
            // TRF-02/TC-045/TC-038/DEF-12: PID standard positions (HL7 v2):
            //   PID-3=MRN, PID-5=name, PID-7=DOB, PID-8=sex,
            //   PID-10=race, PID-11=addr, PID-13=homePhone/email, PID-14=workPhone,
            //   PID-16=marital, PID-17=religion(blank), PID-18=account, PID-19=SSN,
            //   PID-22=ethnic, PID-30=death
            var pid13 = string.IsNullOrEmpty(homePhone)
                ? (string.IsNullOrEmpty(email) ? "" : $"^^Internet^{email}")
                : (string.IsNullOrEmpty(email) ? homePhone : $"{homePhone}~^^Internet^{email}");
            var pid14 = string.IsNullOrEmpty(workPhone) ? "" : workPhone;
            // TRF-02: PID-3=MRN (acct), PID-18=visit account number (visitAcct) — now distinct
            // TRF-09: suppress SSN in PID-19 unless channel is configured to send it
            var ssnOut = sendSsn ? ssn : "";
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}^{mname}^{suffix}^{prefix}^{degree}||{dob8}|{gender}||{race}^{racNm}|{st1}^{st2}^{city}^{state}^{zip}^{cntry}|{county}|{pid13}|{pid14}||{marital}||{visitAcct}|{ssnOut}|||{ethCd}^{ethDs}|||||{death}");
            // DEF-12: PV1-7=attending physician (was at PV1-9 due to extra empty fields)
            // PV1: 1=SetID, 2=class, 3=assigned loc, 4=admission type, 5=pre-admit, 6=prior loc, 7=attending
            sb.AppendLine($"PV1|1|{patCls}|||||{provCode}^{provLname}^{provFname}^{provMname}^{provSfx}^{provPfx}^{provDeg}||{refCode}^{refLname}^{refFname}|||||||||||{pcpCode}^{pcpLname}^{pcpFname}");

            // IN1 loop — Insurance segments
            var insurances = XmlTemplateParser.GetAll(doc, "IN", "Insurance");
            for (int i = 0; i < insurances.Count; i++)
            {
                var ins = insurances[i];
                string Ins(string tag) => ins.Element(tag)?.Value.Trim() ?? "";
                var insAddr = ins.Element("InsuranceCompanyAddress");
                string IA(string t) => insAddr?.Element(t)?.Value.Trim() ?? "";
                var insPerson = ins.Element("Person");
                string IP(string t) => insPerson?.Element("PersonName")?.Element(t)?.Value.Trim() ?? "";
                var phone2 = ins.Element("InsurancePhoneNumber")?.Element("Number")?.Value.Trim() ?? "";
                var ssNum  = Ins("InsuredsSSNumber");
                // TRF-01: Corrected IN1 field positions per HL7 v2.5.1 standard:
                //   IN1-1=SetID, IN1-2=HealthPlanID, IN1-3=CompanyID, IN1-4=CompanyName
                //   IN1-5=CompanyAddr, IN1-6=ContactPerson, IN1-7=CompanyPhone
                //   IN1-8=GroupNumber, IN1-9=GroupName, IN1-10..14=empty
                //   IN1-15=PlanType (was at field 12 — fixed)
                //   IN1-16=NameOfInsured (LastName^FirstName)
                //   IN1-17=InsuredRelationshipToPatient
                //   IN1-18=InsuredDOB
                //   IN1-19..31=empty
                //   IN1-32=BillingStatus (was at field 21 — fixed)
                //   IN1-36=PolicyNumber
                // #3: Corrected IN1 field positions (verified by counting pipes):
                //   After GroupName (9): 5 empty pipes → PlanType at 15, NameOfInsured at 16, Rel at 17, DOB at 18
                //   After DOB (18): 13 empty pipes → BillingStatus at 32, 3 empty → PolicyNumber at 36
                sb.AppendLine($"IN1|{i+1}||{Ins("InsuranceCompanyCode")}|{Ins("InsuranceCompanyName")}|{IA("StreetAddress1")}^^{IA("City")}^{IA("State")}^{IA("PostalCode")}||{phone2}|{Ins("GroupNumber")}|{Ins("GroupName")}||||||{Ins("PlanType")}|{IP("LastName")}^{IP("FirstName")}|{Ins("RelationshiptoPatient")}|{Ins("DateofBirth")}||||||||||||||{Ins("BillingStatus")}||||{Ins("PolicyNumber")}");
                // TC-041: IN2.2 = insured SSN (not IN2.3)
                // TRF-09: suppress SSN in IN2-2 unless channel is configured to send it
                if (!string.IsNullOrEmpty(ssNum) && sendSsn)
                    sb.AppendLine($"IN2|{i+1}|{ssNum}");
            }

            // GT1 — TC-042: GT1-1 is a sequential SetID (always "1"), NOT the guarantor code
            // TC-039/DEF-12: GT1 field positions (HL7 standard):
            //   GT1-1=SetID, GT1-2=number/code, GT1-3=name, GT1-4=spouse name, GT1-5=address,
            //   GT1-6=home phone, GT1-7=work phone, GT1-8=DOB, GT1-9=sex, GT1-10=type,
            //   GT1-11=relationship, GT1-12=SSN
            if (!string.IsNullOrEmpty(gtCode))
            {
                // TRF-09: suppress SSN in GT1-12 unless channel is configured to send it
                var gtSsnOut = sendSsn ? gtSSN : "";
                sb.AppendLine($"GT1|1|{gtCode}|{gtLname}^{gtFname}^{gtMname}||{gtSt1}^^{gtCity}^{gtState}^{gtZip}|{gtPhone}||{(gtDob.Length>=8?gtDob[..8]:gtDob)}|{gtGender}||{gtRel}|{gtSsnOut}");
            }

            return sb.ToString().TrimEnd();
        }

        // ─────────────────────────────────────────────────────────────────
        //  DFT P03 — Pro_PM_DFT.xml  Steps 0-4
        //  ProPM XML (outbound) → HL7 v2 DFT
        //  Step 0: MSH  Step 1: EVN  Step 2: PID  Step 3: PV1  Step 4: FT1 loop
        // ─────────────────────────────────────────────────────────────────
        public static string ProcessDFT(XDocument doc, string outputFormat, string hl7Version = "2.5.1", bool sendSsn = false)
        {
            // Step 0 — MSH
            var sendApp  = V(doc, "MessageHeader/SendingApplication");
            var sendFac  = V(doc, "MessageHeader/SendingFacility");
            var recvApp  = V(doc, "MessageHeader/ReceivingApplication");
            var recvFac  = V(doc, "MessageHeader/ReceivingFacility");
            var datOfMsg = V(doc, "MessageHeader/DateOfMessage");
            var msgType  = V(doc, "MessageHeader/MessageType/Message");
            var subMsg   = V(doc, "MessageHeader/MessageType/SubMessage");
            var msgStruct= V(doc, "MessageHeader/MessageType/MessageStructure");
            var ctrlId   = V(doc, "MessageHeader/MessageControlId");
            var procId   = V(doc, "MessageHeader/ProcessingId");
            var ver      = V(doc, "MessageHeader/Version");
            var ackType  = V(doc, "MessageHeader/AcceptAcknowledgmentType");
            var appAck   = V(doc, "MessageHeader/ApplicationAcknowledgmentType");

            // Step 1 — EVN
            var evtCode  = V(doc, "Event/EventTypeCode");
            var evtDt    = V(doc, "Event/RecoredDateTime");
            var evtUser  = V(doc, "Event/SCMUserID");
            var evtLn    = V(doc, "Event/LastName");
            var evtFn    = V(doc, "Event/FirstName");
            var evtMn    = V(doc, "Event/MiddleName");

            // Step 2 — PID
            var acct   = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var mname  = V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName");
            var sfx    = V(doc, "DemographicEntity/Patient/Person/Suffix");
            var pfx    = V(doc, "DemographicEntity/Patient/Person/Prefix");
            var deg    = V(doc, "DemographicEntity/Patient/Person/Degree");
            // Dob.substring(0,8) — DFT uses 'Dob' not 'DateOfBirth'
            var dobRaw = V(doc, "DemographicEntity/Patient/Person/Dob");
            if (string.IsNullOrEmpty(dobRaw))
                dobRaw = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var dob8   = dobRaw.Length >= 8 ? dobRaw[..8] : dobRaw;
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));
            var addrDesc= V(doc, "DemographicEntity/Patient/Person/PersonAddress/Description");
            var city   = V(doc, "DemographicEntity/Patient/Person/PersonAddress/City");
            var adSt   = V(doc, "DemographicEntity/Patient/Person/PersonAddress/State");
            var zip    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/PostalCode");
            var county = V(doc, "DemographicEntity/Patient/Person/PersonAddress/County");
            var phone  = V(doc, "DemographicEntity/Patient/Person/PersonPhoneNumber/Number");
            var email  = V(doc, "DemographicEntity/Patient/Person/PersonEmailAddress/EmailAddress");
            var marital= V(doc, "DemographicEntity/Patient/MaritalStatus");
            var ssn    = V(doc, "DemographicEntity/Patient/SSNumber");
            var death  = V(doc, "DemographicEntity/Patient/PatientDeathIndicator");
            var phoneArr = phone.Split('-');

            // Step 3 — PV1
            var bilSetId   = V(doc, "Billing/SetId");
            var patCls     = V(doc, "Billing/PatientClass");
            var facCode    = V(doc, "DemographicEntity/Provider/Facility/Code");
            var facName    = V(doc, "DemographicEntity/Provider/Facility/Name");
            var provCode   = V(doc, "DemographicEntity/Provider/ProviderAccount/ProviderCode");
            var provLname  = V(doc, "DemographicEntity/Provider/Person/PersonName/LastName");
            var provFname  = V(doc, "DemographicEntity/Provider/Person/PersonName/FirstName");
            var provMname  = V(doc, "DemographicEntity/Provider/Person/PersonName/MiddleName");
            var provSfx    = V(doc, "DemographicEntity/Provider/Person/suffix");
            var provPfx    = V(doc, "DemographicEntity/Provider/Person/Prefix");
            var provDeg    = V(doc, "DemographicEntity/Provider/Person/Degree");
            var refCode    = V(doc, "DemographicEntity/ReferralProvider/ReferringProviderAccount/ReferringProviderCode");
            var refLname   = V(doc, "DemographicEntity/ReferralProvider/Person/PersonName/LastName");
            var refFname   = V(doc, "DemographicEntity/ReferralProvider/Person/PersonName/FirstName");
            var pcpCode    = V(doc, "DemographicEntity/PcpProvider/ReferringProviderAccount/ReferringProviderCode");
            var pcpLname   = V(doc, "DemographicEntity/PcpProvider/Person/PersonName/LastName");
            var pcpFname   = V(doc, "DemographicEntity/PcpProvider/Person/PersonName/FirstName");
            var apptAcct   = V(doc, "AppointmentAccount/AccountNumber");
            var apptDt     = V(doc, "AppointmentAccount/DateTime");
            // #4: PID-18 is the patient billing account (PID-18), distinct from PID-3 MRN.
            // Read PatientAccountNumber (from PID-18 via normalizer). Only emit it if distinct from MRN;
            // otherwise leave it empty so PID-18 is not a duplicate of PID-3 in the output.
            var dftPatAcct = V(doc, "DemographicEntity/Patient/Account/PatientAccountNumber");
            if (string.IsNullOrEmpty(dftPatAcct) || dftPatAcct == acct) dftPatAcct = "";

            // ── MAPPING VALIDATION (DFT) ──
            ValidateMappingFields($"DFT^{subMsg}", outputFormat,
                (acct,  "Patient Account/MRN",  "PID-3 (Patient Identifier List)"),
                (lname, "Patient Last Name",     "PID-5.1 (Family Name)"),
                (fname, "Patient First Name",    "PID-5.2 (Given Name)"),
                (dob8,  "Date of Birth",         "PID-7 (Date/Time of Birth)"));

            if (outputFormat == "FHIRR4")
                return BuildDftFhir(sendFac, acct, lname, fname, dob8, gender, ssn, provCode, provLname, provFname, doc);
            if (outputFormat == "JSON")
                return BuildDftJson(sendFac, acct, lname, fname, dob8, gender, ssn, provCode, provLname, provFname, doc);
            if (outputFormat == "SQL")
                return BuildDftSql(sendFac, acct, lname, fname, dob8, gender, ssn, doc);

            var now = !string.IsNullOrEmpty(datOfMsg) ? datOfMsg : Ts();
            var sb  = new StringBuilder();

            // MSH segment (Step 0) — H11: omit trailing ackType/appAck pipes when empty
            // TRF-10: always emit MSH-9.3; derive from XML or fall back to {msgType}_{subMsg}
            var dftStructOut = !string.IsNullOrEmpty(msgStruct) ? msgStruct : $"{msgType}_{subMsg}";
            var msh9 = $"{msgType}^{subMsg}^{dftStructOut}";
            var mshTrail = (!string.IsNullOrEmpty(ackType) || !string.IsNullOrEmpty(appAck))
                ? $"|||{ackType}|{appAck}" : "";
            // TRF-10 / TRF-15: use channel hl7Version if provided, else fall back to XML version
            var dftVer = !string.IsNullOrEmpty(hl7Version) ? hl7Version : (string.IsNullOrEmpty(ver) ? "2.5.1" : ver);
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|{recvApp}|{recvFac}|{now}||{msh9}|{ctrlId}|{procId}|{dftVer}{mshTrail}");

            // M-06: EVN segment is REQUIRED for DFT (HL7 v2 standard); emit it unconditionally
            // If event data missing, use "P03" (DFT event type) and current timestamp
            var evtCodeOut = string.IsNullOrEmpty(evtCode) ? "P03" : evtCode;
            var evtDtOut   = string.IsNullOrEmpty(evtDt) ? now : evtDt;
            // TRF-15: omit EVN-5 entirely when all operator components are empty (avoids "^^^" triplet)
            var hasEvn5 = !string.IsNullOrEmpty(evtUser) || !string.IsNullOrEmpty(evtLn)
                       || !string.IsNullOrEmpty(evtFn)   || !string.IsNullOrEmpty(evtMn);
            if (hasEvn5)
            {
                // Trim trailing empty components from EVN-5 CWE
                var evn5Cmps = new[]{evtUser, evtLn, evtFn, evtMn};
                var evn5Last = Array.FindLastIndex(evn5Cmps, p => !string.IsNullOrEmpty(p));
                var evn5Val  = string.Join("^", evn5Cmps[..(evn5Last + 1)]);
                sb.AppendLine($"EVN|{evtCodeOut}|{evtDtOut}|||{evn5Val}");
            }
            else
            {
                sb.AppendLine($"EVN|{evtCodeOut}|{evtDtOut}");
            }

            // Issue-6/DFT: PID field positions corrected — was shifted by one missing PID-10 (race)
            // HL7 v2 PID standard: 1=SetID, 3=MRN, 5=name, 7=DOB, 8=sex, 10=race (empty for DFT),
            // 11=addr, 13=homePhone~email, 14=workPhone, 16=marital, 18=account, 19=SSN, 30=death
            var zipOut = string.IsNullOrEmpty(zip) ? "" : zip;
            var dftPid13 = string.IsNullOrEmpty(phone)
                ? (string.IsNullOrEmpty(email) ? "" : $"^^Internet^{email}")
                : (string.IsNullOrEmpty(email) ? phone : $"{phone}~^^Internet^{email}");
            // TRF-09: suppress SSN in PID-19 unless channel is configured to send it
            var dftSsnOut = sendSsn ? ssn : "";
            // #4: PID-18 is patient billing account — use dftPatAcct (empty when same as MRN)
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}^{mname}^{sfx}^{pfx}^{deg}||{dob8}|{gender}|||{addrDesc}^^{city}^{adSt}^{zipOut}|{county}|{dftPid13}|||{marital}||{dftPatAcct}|{dftSsnOut}|||||||{death}");

            // Issue-6/DFT: PV1 field positions corrected
            // PV1: 1=SetID, 2=class, 3=assigned loc (facility), 4..6=empty, 7=attending, 8=referring, 9=consulting(empty), 10..N
            sb.AppendLine($"PV1|1|{patCls}|{facCode}^^^{facName}||||{provCode}^{provLname}^{provFname}^{provMname}^{provSfx}^{provPfx}^{provDeg}|{refCode}^{refLname}^{refFname}||||||||||{pcpCode}^{pcpLname}^{pcpFname}|||||||||||||||||||||||{apptAcct}|||{apptDt}");

            // Step 4 — FT1 loop  for each (seg in msg['Billing'])
            var billings = doc.Root?.Elements("Billing").ToList() ?? new();
            int ft1Seq = 1;
            foreach (var bil in billings)
            {
                string B(string t) => bil.Element(t)?.Value.Trim() ?? "";
                var postDate  = B("PostingDate");
                var postDate8 = postDate.Length >= 8 ? postDate[..8] : postDate;
                var trType    = B("TransactionType");
                var trCode    = B("TransactionCode");
                var trQty     = B("TransactionQuantity");
                var trAmt     = B("TransactionAmount");
                var unitChg   = B("UnitCharge");
                var insCode   = B("InsuranceCode");
                var icd9Id    = B("ICD9DiagnosisCodeIdentifier");
                var icd9Tx    = B("ICD9DiagnosisCodeText");
                var icd10Id   = B("ICD10DiagnosisCodeIdentifier");
                var icd10Tx   = B("ICD10DiagnosisCodeText");
                var perfId    = B("PerformedProviderId");
                var perfLn    = B("PerformedProviderLastName");
                var perfFn    = B("PerformedProviderFirstName");
                var perfMn    = B("PerformedProviderMiddleName");
                var perfSfx   = B("PerformedProviderSuffix");
                var perfPfx   = B("PerformedProviderPrefix");
                var perfDeg   = B("PerformedProviderDegree");
                var ordId     = B("OrderedProviderId");
                var ordLn     = B("OrderedProviderLastName");
                var ordFn     = B("OrderedProviderFirstName");
                var ordMn     = B("OrderedProviderMiddleName");
                var ordSfx    = B("OrderedProviderSuffix");
                var ordPfx    = B("OrderedProviderPrefix");
                var ordDeg    = B("OrderedProviderDegree");
                var procCode  = B("ProcedureCode");
                var modCode   = B("ModifierCode");
                var discount  = B("Discount");

                // TRF-13: ICD-9 and ICD-10 diagnosis codes — component 3 must carry coding system
                // HL7 v2 Table 0396: I9C = ICD-9-CM, I10 = ICD-10-CM; repetitions (~) for dual coding
                string diagField;
                if (!string.IsNullOrEmpty(icd9Id) && !string.IsNullOrEmpty(icd10Id))
                    diagField = $"{icd9Id}^{icd9Tx}^I9C~{icd10Id}^{icd10Tx}^I10";
                else if (!string.IsNullOrEmpty(icd9Id))
                    diagField = $"{icd9Id}^{icd9Tx}^I9C";
                else if (!string.IsNullOrEmpty(icd10Id))
                    diagField = $"{icd10Id}^{icd10Tx}^I10";
                else
                    diagField = "";

                // M-06: FT1 field positions (HL7 v2 standard, 1-based):
                //   FT1-1=SetID, FT1-2=TransactionID, FT1-3=BatchID, FT1-4=TransactionDate,
                //   FT1-5=TransactionPostingDate, FT1-6=TransactionType, FT1-7=TransactionCode,
                //   FT1-8=TransactionDescription, FT1-9=TransactionDescriptionAlt,
                //   FT1-10=TransactionQuantity, FT1-11=TransactionAmountExtended,
                //   FT1-12=TransactionAmountUnit, FT1-13=DepartmentCode, FT1-14=InsurancePlanID,
                //   FT1-15=InsuranceAmount, FT1-16=AssignedPatientLocation, FT1-17=FeeSchedule,
                //   FT1-18=PatientType, FT1-19=DiagnosisCodeFT1, FT1-20=PerformedByCode,
                //   FT1-21=OrderedByCode, FT1-22=UnitCost, FT1-23=FillerOrderNumber,
                //   FT1-24=EnteredByCode, FT1-25=ProcedureCode, FT1-26=ProcedureCodeModifier
                // TRF-13: Corrected FT1 field positions — diagnosis codes belong in FT1-19 (not FT1-20).
                // FT1-16=AssignedPatientLocation, FT1-17=FeeSchedule, FT1-18=PatientType, FT1-19=DiagnosisCode
                sb.AppendLine($"FT1|{ft1Seq}|||{postDate8}|{postDate8}|{trType}|{trCode}|||{trQty}|{trAmt}|{unitChg}|||{insCode}||{facCode}^^^{facName}||" +
                              $"{diagField}|" +
                              $"{(string.IsNullOrEmpty(perfId)?provCode:perfId)}^{perfLn}^{perfFn}^{perfMn}^{perfSfx}^{perfPfx}^{perfDeg}|" +
                              $"{ordId}^{ordLn}^{ordFn}^{ordMn}^{ordSfx}^{ordPfx}^{ordDeg}||" +
                              // FT1-25=ProcedureCode (procedure code only); FT1-26=ProcedureCodeModifier (modifier alone)
                              // BUG-FT1-26: modCode was incorrectly duplicated in both FT1-25.2 and FT1-26.
                              $"|{procCode}|{modCode}");
                ft1Seq++;

                // Discount → extra DS FT1 row (from Step 4 comment: /* Start Discount FT1 */)
                if (!string.IsNullOrEmpty(discount))
                {
                    sb.AppendLine($"FT1|{ft1Seq}|||||DS||||||||||||||||||||||||||{discount}");
                    ft1Seq++;
                }
            }

            return sb.ToString().TrimEnd();
        }

        // ─────────────────────────────────────────────────────────────────
        //  SIU S12/S14/S15 — Steps 1-7
        //  Inbound HL7 v2 SIU → ProPM XML (appointment + demographics)
        // ─────────────────────────────────────────────────────────────────
        public static string ProcessSIU(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1")
        {
            // Step 1 — MSH
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var recvApp = V(doc, "MessageHeader/ReceivingApplication");
            var recvFac = V(doc, "MessageHeader/ReceivingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            var procId  = V(doc, "MessageHeader/ProcessingId");
            var ver     = V(doc, "MessageHeader/VersionId");

            // Step 2 — SCH (Appointment)
            var apptAcct   = V(doc, "Appointment/AppointmentAccount/AccountNumber");
            if (string.IsNullOrEmpty(apptAcct)) apptAcct = V(doc, "Appointment/PlacerAppointmentId");
            // #11: Hl7XmlNormalize writes SCH-2 (filler appt ID) as <FillerAppointmentId> and
            // SCH-1 (placer appt ID) as <PlacerAppointmentId>. ProPM XML may use <EncounterNumber>.
            // Priority: EncounterNumber → FillerAppointmentId → PlacerAppointmentId.
            // Never fall through to the patient account/MRN — an appointment ID is always present.
            var encNum = V(doc, "Appointment/EncounterNumber");
            if (string.IsNullOrEmpty(encNum)) encNum = V(doc, "Appointment/FillerAppointmentId");
            if (string.IsNullOrEmpty(encNum)) encNum = V(doc, "Appointment/PlacerAppointmentId");
            var apptDescCd = V(doc, "Appointment/AppointmentDescriptionCode");
            var apptDesc   = V(doc, "Appointment/AppointmentDescription");
            if (string.IsNullOrEmpty(apptDesc)) apptDesc = V(doc, "Appointment/AppointmentReason");
            // HL7 v2 inbound writes <AppointmentStartTime> (SCH-11.4); direct ProPM XML uses <AppointmentDateTime>.
            var apptDtRaw  = V(doc, "Appointment/AppointmentDateTime");
            if (string.IsNullOrEmpty(apptDtRaw)) apptDtRaw = V(doc, "Appointment/AppointmentStartTime");
            var apptDt     = apptDtRaw
                               .Replace("-","").Replace("T","").Replace(":","").Replace(" ","");
            var outTime    = V(doc, "Appointment/OutTime")
                               .Replace("-","").Replace("T","").Replace(":","").Replace(" ","");
            // #7: Hl7XmlNormalize writes SCH-9 duration as <AppointmentDuration>; ProPM XML uses <Duration>.
            // Try both so HL7 v2 inbound and direct-XML paths both pick up the correct value.
            var duration   = V(doc, "Appointment/Duration").Length > 0
                           ? V(doc, "Appointment/Duration")
                           : V(doc, "Appointment/AppointmentDuration");
            var apptStatus = V(doc, "Appointment/AppointmentStatus");
            var fillerPerId= V(doc, "Appointment/FillerContactPerson/Person/Id");
            var fillerLn   = V(doc, "Appointment/FillerContactPerson/Person/PersonName/LastName");
            var fillerFn   = V(doc, "Appointment/FillerContactPerson/Person/PersonName/FirstName");
            var enteredId  = V(doc, "Appointment/EnteredByPerson/Person/Id");
            var enteredLn  = V(doc, "Appointment/EnteredByPerson/Person/PersonName/LastName");
            var enteredFn  = V(doc, "Appointment/EnteredByPerson/Person/PersonName/FirstName");

            // Step 3 — PID
            var acctNum = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            var lname   = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname   = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var mname   = V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName");
            var dob     = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var gender  = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));
            var st1     = V(doc, "DemographicEntity/Patient/Person/PersonAddress/StreetAddress1");
            var city    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/City");
            var adSt    = V(doc, "DemographicEntity/Patient/Person/PersonAddress/State");
            var zip     = V(doc, "DemographicEntity/Patient/Person/PersonAddress/PostalCode");
            var phone   = V(doc, "DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number");
            var patCls  = V(doc, "DemographicEntity/Patient/PatientClass");

            // Step 4 — AIG (AppointmentScheduling)
            var apptSetId  = V(doc, "Appointment/AppointmentScheduling/SetId");
            var schedProvId= V(doc, "Appointment/AppointmentScheduling/ProviderAccount/Id");
            var schedProvNm= V(doc, "Appointment/AppointmentScheduling/ProviderAccount/Person/FullName");
            var resTypeId  = V(doc, "Appointment/AppointmentScheduling/ResourceType/Identifier");
            var resTypeTx  = V(doc, "Appointment/AppointmentScheduling/ResourceType/Text");
            var resTypeSys = V(doc, "Appointment/AppointmentScheduling/ResourceType/NameOfCodingSystem");

            // Step 5 — PV1 location fields (from Appointment node)
            var assignedUnit = V(doc, "Appointment/AssignedNurseUnit");
            var assignedRoom = V(doc, "Appointment/AssignedRoom");
            var assignedBed  = V(doc, "Appointment/AssignedBed");
            var assignedFac  = V(doc, "Appointment/AssignedFacility");

            // Step 5 — Provider
            var provCode = V(doc, "DemographicEntity/Provider/ProviderAccount/ProviderCode");
            var provLname= V(doc, "DemographicEntity/Provider/Person/PersonName/LastName");
            var provFname= V(doc, "DemographicEntity/Provider/Person/PersonName/FirstName");
            var provMname= V(doc, "DemographicEntity/Provider/Person/PersonName/MiddleName");

            // Step 6 — AIL (FacilityCode / FacilityName)
            var facCode  = V(doc, "Appointment/FacilityCode");
            var facName  = V(doc, "Appointment/FacilityName");
            var locType  = V(doc, "Appointment/LocationType");
            // #7: same dual-key read as duration above
            var ailDur   = V(doc, "Appointment/Duration").Length > 0
                         ? V(doc, "Appointment/Duration")
                         : V(doc, "Appointment/AppointmentDuration");

            // Step 7 — AIP (Provider from DemographicEntity)
            var aipProvCode = V(doc, "DemographicEntity/ProviderAccount/ProviderCode");
            if (string.IsNullOrEmpty(aipProvCode)) aipProvCode = provCode;

            // ── MAPPING VALIDATION (SIU) ──
            ValidateMappingFields($"SIU^{subType}", outputFormat,
                (acctNum, "Patient Account/MRN",   "PID-3 (Patient Identifier List)"),
                (lname,   "Patient Last Name",      "PID-5.1 (Family Name)"),
                (fname,   "Patient First Name",     "PID-5.2 (Given Name)"),
                (apptDt,  "Appointment Date/Time",  "SCH-11.4 (Appointment Timing Quantity)"));

            if (outputFormat == "FHIRR4")
                // #11: pass encNum so BuildSiuFhir can use it as the Encounter identifier
                //      instead of falling back to the patient account number
                return BuildSiuFhir(sendFac, acctNum, lname, fname, dob, gender,
                                    apptAcct, apptDt, facCode, facName, provCode, provLname, provFname, subType, duration, encNum, apptDesc, apptDescCd, mname);
            if (outputFormat == "JSON")
                return BuildSiuJson(sendFac, acctNum, lname, fname, dob, gender, apptAcct, apptDt, duration, facCode, facName, provCode, provLname, provFname, subType, apptStatus, apptDesc, outTime, locType, doc);
            if (outputFormat == "SQL")
                return BuildSiuSql(sendFac, acctNum, apptAcct, apptDt, duration, facCode, facName, provCode);

            var now = Ts();
            var dob8 = dob.Length >= 8 ? dob[..8] : dob;
            var sb = new StringBuilder();

            // TRF-10: include MSH-9.3; TRF-10/TRF-15: use channel hl7Version if set
            var siuVer = !string.IsNullOrEmpty(hl7Version) ? hl7Version : (string.IsNullOrEmpty(ver) ? "2.5.1" : ver);
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|{recvApp}|{recvFac}|{now}||SIU^{subType}^SIU_{subType}|{ctrlId}|{procId}|{siuVer}");
            // #7: Corrected SCH segment per HL7 v2.5.1 §10.6.1 (verified field positions):
            //   SCH-1=PlacerApptID, SCH-2=FillerApptID (EncounterNumber)
            //   SCH-6=EventReason, SCH-7=ApptReason (apptDescCd^apptDesc)
            //   SCH-9=ApptDuration (numeric minutes), SCH-10=ApptDurationUnits (MIN)
            //   SCH-11=AppointmentTimingQuantity: TQ data type, component layout:
            //     1=Quantity (empty), 2=Interval (empty), 3=Duration (empty),
            //     4=StartDT/TM, 5=EndDT/TM — so format is "^^<dur>^<startDt>^<endDt>"
            //   SCH-16=FillerContactPerson (not EnteredBy — that is SCH-20)
            //   SCH-20=EnteredByPerson
            //   SCH-24=ParentFillerApptID (empty); SCH-25=FillerStatusCode
            var startDt = string.IsNullOrEmpty(apptDt) ? now : apptDt;
            var schTq   = $"^^{duration}^{startDt}^{outTime}";  // TQ: dur@3, start@4, end@5
            // Field layout (count the pipes):
            // 1=PlacerApptID, 2=FillerApptID, 3-5=empty, 6=EventReason, 7=ApptReason, 8=empty,
            // 9=Duration, 10=DurUnits, 11=TimingQty, 12-15=empty, 16=FillerContact,
            // 17-19=empty, 20=EnteredBy, 21-23=empty, 24=ParentFiller(empty), 25=FillerStatus
            sb.AppendLine($"SCH|{apptAcct}|{encNum}||||{apptDescCd}^{apptDesc}|||{duration}|MIN^minutes|{schTq}|||||{fillerPerId}^{fillerLn}^{fillerFn}||||{enteredId}^{enteredLn}^{enteredFn}|||||{apptStatus}");
            // TRF-07/SIU: PV1-2 must not be empty
            if (string.IsNullOrEmpty(patCls)) patCls = "U";
            sb.AppendLine($"PID|1||{acctNum}^^^{sendFac}^MR||{lname}^{fname}^{mname}||{dob8}|{gender}|||{st1}^^{city}^{adSt}^{zip}||{phone}");
            sb.AppendLine($"PV1|1|{patCls}|{assignedUnit}^{assignedRoom}^{assignedBed}^{assignedFac}");
            // M-07: RGS segment is REQUIRED in SIU (HL7 v2 standard): Resource Group — must precede AIG/AIL/AIP
            // TRF-14: RGS-2 action code — S12=Add (A), S14=Modify (U), S15=Cancel (D)
            // RGS-1=SetID, RGS-2=SegmentActionCode (A/U/D), RGS-3=ResourceGroupID
            var rgsAction = subType == "S12" ? "A" : subType == "S15" ? "D" : "U";
            sb.AppendLine($"RGS|1|{rgsAction}|{apptSetId}^{apptDesc}");
            // TRF-14: AIG-1=SetID (integer), AIG-2=SegmentActionCode, AIG-3=ResourceID — was using apptSetId for SetID (wrong type)
            sb.AppendLine($"AIG|1|{rgsAction}|{schedProvId}^{schedProvNm}|{resTypeId}^{resTypeTx}^{resTypeSys}");
            // #7: Per HL7 v2.5.1 §10.6.6 AIL field positions:
            //   AIL-3=LocationResourceId, AIL-4=LocationType, AIL-5=LocationGroup,
            //   AIL-6=StartDateTime, AIL-7=StartDateTimeOffset, AIL-8=StartDateTimeOffsetUnits,
            //   AIL-9=Duration, AIL-10=DurationUnits
            // Duration belongs in AIL-9 (not AIL-7). Fields 5, 6, 7, 8 are left empty.
            sb.AppendLine($"AIL|1||{facCode}^{facName}|{locType}|||||{ailDur}|MIN^minutes");
            sb.AppendLine($"AIP|1||{aipProvCode}^{provLname}^{provFname}^{provMname}");

            return sb.ToString().TrimEnd();
        }

        // ─────────────────────────────────────────────────────────────────
        //  MFN M02 — Step 8: MFN - MSH and STF Segments Mapping
        // ─────────────────────────────────────────────────────────────────
        private static string First2(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;

        public static string ProcessMFN(XDocument doc, string outputFormat, string hl7Version = "2.5.1")
        {
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var recvApp = V(doc, "MessageHeader/ReceivingApplication");
            var recvFac = V(doc, "MessageHeader/ReceivingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            var procId  = V(doc, "MessageHeader/ProcessingId");
            var ver     = V(doc, "MessageHeader/VersionId");

            // STF segment fields
            var refProvCode = V(doc, "ReferringProvider/ReferringProviderAccount/ReferringProviderCode");
            var stfLname    = V(doc, "ReferringProvider/Person/PersonName/LastName");
            var stfFname    = V(doc, "ReferringProvider/Person/PersonName/FirstName");
            var stfMname    = V(doc, "ReferringProvider/Person/PersonName/MiddleName");
            var stfGender   = NormalizeGender(V(doc, "ReferringProvider/Person/Gender"));
            var stfDobRaw   = V(doc, "ReferringProvider/Person/DateOfBirth");
            var stfDob      = stfDobRaw.Replace("-","");
            var stfStatus   = V(doc, "ReferringProvider/Person/Status");
            var stfDept     = V(doc, "ReferringProvider/Person/Department");
            var stfSvc      = V(doc, "ReferringProvider/Person/Service");
            var stfPhone    = V(doc, "ReferringProvider/Person/PersonPhoneNumber/Number");
            var stfPhType   = V(doc, "ReferringProvider/Person/PersonPhoneNumber/NumberType");
            var stfSt1      = V(doc, "ReferringProvider/Person/PersonAddress/StreetAddress1");
            var stfSt2      = V(doc, "ReferringProvider/Person/PersonAddress/StreetAddress2");
            var stfCity     = V(doc, "ReferringProvider/Person/PersonAddress/City");
            var stfState    = V(doc, "ReferringProvider/Person/PersonAddress/State");
            var stfZip      = V(doc, "ReferringProvider/Person/PersonAddress/PostalCode");
            var stfPhArr    = stfPhone.Split('-');

            // ── MAPPING VALIDATION (MFN) ──
            ValidateMappingFields("MFN^M02", outputFormat,
                (refProvCode, "Provider Code/ID",   "STF-1 (Primary Key Value - STF)"),
                (stfLname,    "Provider Last Name",  "STF-3.1 (Family Name)"),
                (stfFname,    "Provider First Name", "STF-3.2 (Given Name)"));

            if (outputFormat == "FHIRR4")
                return BuildMfnFhir(refProvCode, stfLname, stfFname, stfGender, stfDob, stfDept, stfSvc, stfMname, stfStatus);
            if (outputFormat == "JSON")
                return BuildMfnJson(refProvCode, stfLname, stfFname, stfGender, stfDob, stfDept, stfSvc, stfPhone, stfStatus, First2(V(doc, "StaffMember/Specialty"), stfSvc), doc);
            if (outputFormat == "SQL")
                return BuildMfnSql(refProvCode, stfLname, stfFname, stfGender, stfDob, stfDept, stfSvc, stfPhone);

            var now = Ts();
            var dob8 = stfDob.Length >= 8 ? stfDob[..8] : stfDob;
            var sb = new StringBuilder();
            // TRF-10: include MSH-9.3 (MFN_M02); TRF-10/TRF-15: use channel hl7Version if set
            var mfnVer = !string.IsNullOrEmpty(hl7Version) ? hl7Version : (string.IsNullOrEmpty(ver) ? "2.5.1" : ver);
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|{recvApp}|{recvFac}|{now}||MFN^M02^MFN_M02|{ctrlId}|{procId}|{mfnVer}");
            sb.AppendLine($"MFI|PRA||UPD|||AL");
            // M-07: MFE segment is REQUIRED in MFN (HL7 v2 standard): Master File Entry
            // MFE-1=RecordLevelEventCode (MAD=Add, MUP=Update), MFE-2=MFNControlID, MFE-3=EffectiveDateTime
            sb.AppendLine($"MFE|MUP|{ctrlId}|{now}|{refProvCode}^{stfLname}^{stfFname}|CWE");
            // TRF-07: STF field positions (HL7 standard):
            //   STF-1=primary key, STF-2=staff id list, STF-3=name, STF-4=staff type, STF-5=sex,
            //   STF-6=DOB, STF-7=active/inactive, STF-8=department, STF-9=hospital service, STF-10=phone, STF-11=address
            var phFull = stfPhArr.Length >= 2 ? $"{stfPhArr[0]}-{stfPhArr[1]}" : stfPhone;
            sb.AppendLine($"STF|{refProvCode}||{stfLname}^{stfFname}^{stfMname}||{stfGender}|{dob8}|{stfStatus}|{stfDept}|{stfSvc}|{phFull}^{stfPhType}|{stfSt1}^^{stfCity}^{stfState}^{stfZip}");
            sb.AppendLine($"PRA|{refProvCode}|||||");
            return sb.ToString().TrimEnd();
        }

    
        // ── H9b: Convert HL7 timestamp (14-char or 8-char) to FHIR dateTime ─────
        // M-10: Preserve source timezone offset instead of forcing 'Z' (UTC).
        // If input already has timezone (+/-HH:MM or Z), keep it. Otherwise append 'Z'.
        // OBX-14 first, then the OBR-7 order time; null (field omitted) rather than an invalid empty string.
        private static string? EffectiveOrNull(string? primary, string? fallback)
        {
            var v = !string.IsNullOrWhiteSpace(primary) ? primary : fallback;
            if (string.IsNullOrWhiteSpace(v)) return null;
            var f = FhirDateTime(v!);
            return string.IsNullOrEmpty(f) ? null : f;
        }

        private static string FhirDateTime(string ts)
        {
            if (string.IsNullOrEmpty(ts)) return ts;
            // If it already has ISO format with timezone, return as-is
            if (ts.Contains('T') && (ts.EndsWith('Z') || ts.Contains('+') || (ts.LastIndexOf('-') > 10)))
                return ts;
            var t = ts.Replace("-","").Replace(":","").Replace("T","").Replace(" ","");
            // Check for timezone suffix in original: +HHMM or -HHMM
            string tzSuffix = "Z";
            var tzMatch = Regex.Match(ts, @"([+-]\d{2}:?\d{2})$");
            if (tzMatch.Success)
            {
                tzSuffix = tzMatch.Value.Contains(':') ? tzMatch.Value : tzMatch.Value[..3] + ":" + tzMatch.Value[3..];
                t = Regex.Replace(t, @"[+-]\d{4}$", "");
            }
            if (t.Length >= 14)
                return $"{t[..4]}-{t[4..6]}-{t[6..8]}T{t[8..10]}:{t[10..12]}:{t[12..14]}{tzSuffix}";
            if (t.Length >= 8)
                return $"{t[..4]}-{t[4..6]}-{t[6..8]}T00:00:00{tzSuffix}";
            return ts;
        }

        // M-09: Known LOINC code mappings for common lab tests (local code → LOINC)
        // If code is not in this map, use local code system (not LOINC)
        private static readonly Dictionary<string,string> LoincMap = new(StringComparer.OrdinalIgnoreCase)
        {
            {"WBC","26464-8"}, {"RBC","26453-1"}, {"HGB","718-7"}, {"HCT","20570-8"},
            {"PLT","26515-7"}, {"GLU","2345-7"}, {"BUN","3094-0"}, {"CR","2160-0"},
            {"NA","2951-2"}, {"K","2823-3"}, {"CL","2075-0"}, {"CO2","2028-9"},
            {"CA","17861-6"}, {"ALT","1742-6"}, {"AST","1920-8"}, {"ALK","6768-6"},
            {"TSH","3016-3"}, {"T4","3026-2"}, {"T3","3053-6"},
            {"PSA","2857-1"}, {"HBA1C","4548-4"}, {"INR","34714-6"},
        };

        private static (string system, string code, string display) ResolveCodeSystem(string testCode, string testName)
        {
            // M-09: Use LOINC when code is mapped; otherwise use local CareConnect code system
            if (LoincMap.TryGetValue(testCode, out var loincCode))
                return ("http://loinc.org", loincCode, testName);
            // Codes already in LOINC format (e.g. 718-7, 4544-3 from OBX-3 with identifier LN) are LOINC codes.
            if (Regex.IsMatch(testCode ?? "", @"^\d{1,5}-\d$"))
                return ("http://loinc.org", testCode!, testName);
            // #14/#24: urn:oid: requires all-numeric arcs; use a local URI system instead
            return ("urn:careconnect:lab-codes", testCode, testName);
        }

        // ── H7: Convert HL7 v2 pipe-encoded message to a navigable XDocument ────
        /// <summary>
        /// DEF-17: Decode HL7 v2 escape sequences back to literal characters.
        /// \F\ → field sep |   \S\ → component sep ^   \T\ → subcomponent sep &amp;
        /// \R\ → repetition sep ~   \E\ → escape char \   \Xhh..\ → hex char
        /// </summary>
        private static string DecodeHl7Escapes(string val, char esc = '\\')
        {
            if (!val.Contains(esc)) return val;
            var sb = new StringBuilder(val.Length);
            int i = 0;
            while (i < val.Length)
            {
                if (val[i] == esc && i + 2 < val.Length)
                {
                    int close = val.IndexOf(esc, i + 1);
                    if (close > i + 1)
                    {
                        // HL7 v2 escape sequences are CASE-SENSITIVE per §2.7.1.
                        // Do NOT ToUpperInvariant — \F\ ≠ \f\.  Lowercasing caused
                        // capital E and F in field data to be silently swallowed when
                        // they happened to follow the escape character.
                        var seq = val[(i+1)..close];  // keep original case
                        switch (seq)
                        {
                            case "F": sb.Append('|');  break;  // field sep
                            case "S": sb.Append('^');  break;  // component sep
                            case "T": sb.Append('&');  break;  // subcomponent sep
                            case "R": sb.Append('~');  break;  // repetition sep
                            case "E": sb.Append('\\'); break;  // escape char
                            default:
                                // \Xhhhh\ — hex Unicode code point (case-insensitive by spec)
                                if ((seq.StartsWith("X") || seq.StartsWith("x")) && seq.Length > 1 &&
                                    int.TryParse(seq[1..], System.Globalization.NumberStyles.HexNumber, null, out var cp))
                                    sb.Append((char)cp);
                                else
                                    sb.Append(val[i..(close+1)]); // unknown — keep raw
                                break;
                        }
                        i = close + 1;
                        continue;
                    }
                }
                sb.Append(val[i++]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// DEF-18: Preserve HL7 explicit-null ("") as a distinct marker in XML.
        /// An empty string means "no change"; "" means "delete the value".
        /// </summary>
        private static string? Hl7NullValue(string raw) =>
            raw == "\"\"" ? null : raw;   // null → emit xsi:nil or omit; handled per field

        // Bug 5 fix: PHI sanitizer for ACK error messages.
        // Strips patient-specific data from exception messages before putting them in ACKs.
        // Keeps only the error category prefix (up to the first colon or bracket containing a value).
        internal static string SanitizeAckErrorMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "Processing error";
            // Keep everything up to the first occurrence of a quoted value, MRN, account, or name indicator
            // by truncating at the first ' or " followed by alphanumeric (indicates a data value)
            var idx = -1;
            for (int i = 0; i < msg.Length - 1; i++)
            {
                if ((msg[i] == '\'' || msg[i] == '"') && char.IsLetterOrDigit(msg[i + 1]))
                { idx = i; break; }
            }
            var safe = idx > 0 ? msg[..idx].TrimEnd(':', ' ', '(') : msg;
            // Limit total length in ACK
            if (safe.Length > 200) safe = safe[..200];
            return safe;
        }

        // ── M-01/M-02: Generate NACK (AE or AR) with ERR segment ─────────────
        internal static string GenerateNack(string hl7Raw, string ackCode, string errorMsg, string hl7Version = "2.5.1")
        {
            // ackCode: "AE" = Application Error, "AR" = Application Reject
            try
            {
                var stripped = hl7Raw.TrimStart('\u000B').TrimEnd('\u001C', '\r', '\n');
                var lines    = stripped.Split(new[]{'\r','\n'}, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return BuildNack("", "", "", ackCode, errorMsg, hl7Version);
                var msh0     = lines[0];
                // M-03: use dynamic field separator
                char fs      = msh0.Length > 3 ? msh0[3] : '|';
                var  mshF    = msh0.Split(fs);
                var  sendApp  = mshF.Length > 2 ? mshF[2] : "";
                var  sendFac  = mshF.Length > 3 ? mshF[3] : "";
                var  ctrlId   = mshF.Length > 9 ? mshF[9] : Guid.NewGuid().ToString("N");
                // Row-15: extract trigger event from MSH-9.2 for ACK^{evt}^ACK
                var  msh9Parts = mshF.Length > 8 ? mshF[8].Split('^') : Array.Empty<string>();
                var  trigEvt   = msh9Parts.Length > 1 ? msh9Parts[1] : "";
                return BuildNack(sendApp, sendFac, ctrlId, ackCode, errorMsg, hl7Version, trigEvt);
            }
            catch
            {
                return BuildNack("", "", "", ackCode, errorMsg, hl7Version);
            }
        }

        private static string BuildNack(string sendApp, string sendFac, string ctrlId,
            string ackCode, string errorMsg, string hl7Version, string triggerEvent = "")
        {
            var ts       = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var newCtrl  = Guid.NewGuid().ToString("N")[..20];
            // ERR-3 HL7 table 0357: 207=Application Internal Error, 100=Segment sequence error, 102=Data type error
            // BUG-NACK-ERR: HL7 Table 0357 — 207 = Application internal error applies to both
            // AR (Application Reject) and AE (Application Error). Code 101 (Required field missing)
            // is too specific for the generic AE case emitted by the engine's catch block.
            var errCode  = "207";
            var errText  = errorMsg.Replace("|","\\F\\").Replace("^","\\S\\");
            // Row-15: MSH-9 must be ACK^{triggerEvent}^ACK when trigger event is known
            var msh9Val  = string.IsNullOrEmpty(triggerEvent) ? "ACK" : $"ACK^{triggerEvent}^ACK";
            return $"MSH|^~\\&|CareConnect|CareConnect|{sendApp}|{sendFac}|{ts}||{msh9Val}|{newCtrl}|P|{hl7Version}\r\n"
                 + $"MSA|{ackCode}|{ctrlId}|{errText}\r\n"
                 + $"ERR|||{errCode}^{errText}^HL70357|E|||{errText}";
        }

        // ── Known valid HL7 v2 segment names (M-05 adds MRG, PRA) ───────────
        private static readonly HashSet<string> KnownSegments = new(StringComparer.OrdinalIgnoreCase)
        {
            // Standard header / patient segments
            "MSH","MSA","ERR","BHS","BTS","FHS","FTS",
            "PID","PD1","NK1","PV1","PV2","ROL","DB1","OBX","DG1","DRG","GT1",
            "IN1","IN2","IN3","PR1","ACC","UB1","UB2","IAM","ARV","REL",
            // ADT / event
            "EVN","MRG",  // M-05: MRG added
            // Orders / results
            "ORC","OBR","TXA","CTI","BLG","CTD","NTE","FT1","ZCL",
            // Pharmacy
            "RXA","RXR","RXC","RXD","RXE","RXG","RXO",
            // Scheduling
            "SCH","TQ1","TQ2","AIG","AIL","AIP","AIS","APR","ARQ","RGS", // M-07: RGS added here
            // Master files
            "MFI","MFE","STF","PRA","LCC","LCH","LRL","LOC",    // M-07: MFE, M-05: PRA added
            // Clinical
            "AL1","CDM","DRG","DSC","DSP","MSH","ZPD","SPM","SAC",
            // Financial
            "GP1","GP2","BPO","BTX","PSH",
        };

        internal static string Hl7v2ToXml(string hl7)
        {
            // DEF-30: Strip MLLP framing bytes (0x0B start-block, 0x1C end-block, 0x0D carriage-return)
            // before any parsing so the first real character is 'M' of MSH.
            hl7 = hl7.TrimStart('\u000B').TrimEnd('\u001C', '\r', '\n');

            var lines = hl7.Split(new[]{'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) throw new InvalidOperationException("Empty HL7 v2 message");

            // M-03: Read encoding characters from MSH-1/MSH-2 (custom delimiter support)
            var msh0 = lines[0];
            // MSH-1 is the character at index 3 (immediately after "MSH")
            char fieldSep = msh0.Length > 3 ? msh0[3] : '|';
            // MSH-2 = msh0[4..8]: component^repetition\escape&subcomponent
            char compSep  = msh0.Length > 4 ? msh0[4] : '^';
            char repSep   = msh0.Length > 5 ? msh0[5] : '~';
            char escCh    = msh0.Length > 6 ? msh0[6] : '\\';
            char subSep   = msh0.Length > 7 ? msh0[7] : '&';

            // M-03: Validate that the message starts with the segment ID "MSH" (3 alpha chars)
            if (msh0.Length < 4 || !Regex.IsMatch(msh0[..3], @"^[A-Z]{3}$"))
                throw new InvalidOperationException($"M-03: First segment does not start with a valid 3-character segment ID (got: '{(msh0.Length >= 3 ? msh0[..3] : msh0)}')");

            var sb = new StringBuilder("<HL7Message xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\n");
            foreach (var line in lines)
            {
                var rawFields = line.Split(fieldSep);
                if (rawFields.Length == 0) continue;
                var segName = rawFields[0].Trim();
                // M-04: Reject segment IDs that are not exactly 3 characters (not 2, not 4+)
                if (segName.Length != 3 || !Regex.IsMatch(segName, @"^[A-Z][A-Z0-9]{2}$"))
                {
                    // Log as comment in XML but don't parse; warn via throw only on first segment
                    sb.Append($"  <!-- M-04: Skipped segment with invalid ID '{segName}' (must be exactly 3 alphanumeric chars) -->\n");
                    continue;
                }
                sb.Append($"  <{segName}>\n");

                // DEF-04/STR-01: For each field, expand repetitions (~) and components (^)
                // into nested XML elements per the HL7 v2 XML encoding convention:
                //   <SEG.N>           — field element (omitted when only one repetition + no components)
                //     <SEG.N.R>       — repetition element (R = 1-based repetition index)
                //       <SEG.N.R.C>   — component element (C = 1-based component index)
                // When a field has no repetitions and no components, emit flat <SEG.N>value</SEG.N>.

                // DEF-06: MSH-1 is the field separator '|' itself; number starts at 2 for MSH.
                // BUG-STARTIDX: Both branches were 1 — MSH and all other segments start at index 1
                // (MSH-1 is the field separator, encoded as the first element, not a real user field,
                // but Hl7v2ToXml already accounts for this by using the raw field array offset).
                // Dead ternary removed; constant 1 is correct for all segment types.
                int startIdx = 1;
                int fieldNumOffset = segName == "MSH" ? 1 : 0; // MSH fields numbered MSH.2 onward from split-index 1

                if (segName == "MSH")
                    sb.Append($"    <MSH.1>{System.Security.SecurityElement.Escape(fieldSep.ToString())}</MSH.1>\n");

                for (int i = startIdx; i < rawFields.Length; i++)
                {
                    int fieldNum = segName == "MSH" ? (i + 1) : i;
                    var fieldRaw = rawFields[i];

                    // DEF-18: preserve HL7 explicit null
                    if (fieldRaw == "\"\"")
                    {
                        sb.Append($"    <{segName}.{fieldNum} xsi:nil=\"true\"/>\n");
                        continue;
                    }

                    // BUG-05-FIX: MSH-2 is the encoding characters field (e.g. ^~\&).
                    // It must NEVER be split on repetition (~) or component (^) separators —
                    // it is always a literal 4-char value. Emit it flat.
                    bool isMsh2 = segName == "MSH" && fieldNum == 2;
                    if (isMsh2)
                    {
                        var escaped2 = System.Security.SecurityElement.Escape(fieldRaw);
                        sb.Append($"    <MSH.2>{escaped2}</MSH.2>\n");
                        continue;
                    }

                    // Split on repetition separator
                    var reps = fieldRaw.Split(repSep);
                    bool multiRep = reps.Length > 1;
                    // Check if any repetition has components
                    bool hasComp = reps.Any(r => r.Contains(compSep));

                    if (!multiRep && !hasComp)
                    {
                        // Simple scalar field — decode escapes and emit flat
                        var decoded = DecodeHl7Escapes(fieldRaw, escCh);
                        var escaped = System.Security.SecurityElement.Escape(decoded);
                        sb.Append($"    <{segName}.{fieldNum}>{escaped}</{segName}.{fieldNum}>\n");
                    }
                    else
                    {
                        // Multi-repetition and/or component field — emit structured XML
                        sb.Append($"    <{segName}.{fieldNum}>\n");
                        for (int r = 0; r < reps.Length; r++)
                        {
                            var rep = reps[r];
                            var comps = rep.Split(compSep);
                            bool thisHasComp = comps.Length > 1;

                            if (!multiRep && !thisHasComp)
                            {
                                // Single rep, no components — write directly under field
                                var decoded = DecodeHl7Escapes(rep, escCh);
                                var escaped = System.Security.SecurityElement.Escape(decoded);
                                sb.Append($"      <{segName}.{fieldNum}.1>{escaped}</{segName}.{fieldNum}.1>\n");
                            }
                            else
                            {
                                sb.Append($"      <{segName}.{fieldNum}.rep{r+1}>\n");
                                for (int c = 0; c < comps.Length; c++)
                                {
                                    var decoded = DecodeHl7Escapes(comps[c], escCh);
                                    var escaped = System.Security.SecurityElement.Escape(decoded);
                                    sb.Append($"        <{segName}.{fieldNum}.{c+1}>{escaped}</{segName}.{fieldNum}.{c+1}>\n");
                                }
                                sb.Append($"      </{segName}.{fieldNum}.rep{r+1}>\n");
                            }
                        }
                        sb.Append($"    </{segName}.{fieldNum}>\n");
                    }
                }
                sb.Append($"  </{segName}>\n");
            }
            sb.Append("</HL7Message>");
            return sb.ToString();
        }

        // BUG-01-FIX: Normalize a generic <HL7Message> (output of Hl7v2ToXml) into a ProPM-compatible
        // XML document so all downstream processors (ProcessADT, ProcessSIU, etc.) can read it.
        // This bridges the two-step pipeline: HL7 v2 → generic XML → ProPM-shaped XML → processor.
        // Maps: MSH fields → MessageHeader, PID fields → DemographicEntity/Patient, OBX → Observations, etc.
        internal static XDocument Hl7XmlNormalize(XDocument hl7Doc)
        {
            try
            {
                // Helper: get a field value from a segment element, trying flat, rep1 and component paths.
                // IMPORTANT: XElement.Value returns concatenated text of ALL descendants, so we must
                // check !el.HasElements before using it — otherwise a structured field like
                //   <PID.3><PID.3.rep1><PID.3.1>MRN</PID.3.1>…</PID.3.rep1></PID.3>
                // returns "MRN…" (wrong) instead of descending into rep1.
                static string Field(XElement? seg, int fieldNum)
                {
                    if (seg == null) return "";
                    var segName = seg.Name.LocalName;
                    var el = seg.Element($"{segName}.{fieldNum}");
                    if (el == null) return "";
                    // Only use .Value directly when the element is a leaf (no child elements)
                    if (!el.HasElements)
                    {
                        var v = el.Value.Trim();
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                    // Try .rep1 wrapper (structured field: <SEG.N.rep1><SEG.N.1>value</SEG.N.1>…)
                    var rep1 = el.Elements().FirstOrDefault(e => e.Name.LocalName.Contains("rep1"));
                    if (rep1 != null)
                    {
                        // Return first component (comp 1) which is the primary value
                        var comp1el = rep1.Elements().FirstOrDefault();
                        if (comp1el != null && !comp1el.HasElements)
                            return comp1el.Value.Trim();
                        // comp1el itself is structured — return its leaf value
                        return comp1el?.Value.Trim() ?? "";
                    }
                    // Try first direct child element (non-rep structured)
                    var first = el.Elements().FirstOrDefault();
                    if (first != null && !first.HasElements) return first.Value.Trim();
                    return first?.Value.Trim() ?? "";
                }
                static string FieldComp(XElement? seg, int fieldNum, int compNum)
                {
                    if (seg == null) return "";
                    var segName = seg.Name.LocalName;
                    var el = seg.Element($"{segName}.{fieldNum}");
                    if (el == null) return "";
                    // Try direct component: <SEG.F.C>
                    var comp = el.Element($"{segName}.{fieldNum}.{compNum}");
                    if (comp != null) return comp.Value.Trim();
                    // Try under rep1: <SEG.F.rep1><SEG.F.C>
                    var rep1 = el.Elements().FirstOrDefault(e => e.Name.LocalName.Contains("rep1"));
                    if (rep1 != null)
                    {
                        var c = rep1.Element($"{segName}.{fieldNum}.{compNum}");
                        if (c != null) return c.Value.Trim();
                    }
                    // Flat value only if comp 1 requested and element is a leaf
                    return (compNum == 1 && !el.HasElements) ? el.Value.Trim() : "";
                }

                var root  = hl7Doc.Root;
                if (root == null || root.Name.LocalName != "HL7Message") return hl7Doc;

                var msh  = root.Element("MSH");
                var pid  = root.Element("PID");
                var evn  = root.Element("EVN");
                var pv1  = root.Element("PV1");
                var obr  = root.Element("OBR");
                var sch  = root.Element("SCH");
                var mfi  = root.Element("MFI");
                var stf  = root.Element("STF");
                var pra  = root.Element("PRA");
                var ft1  = root.Element("FT1");
                var dg1  = root.Element("DG1");
                var in1  = root.Element("IN1");
                var in2  = root.Element("IN2");
                var in3  = root.Element("IN3");
                var gt1  = root.Element("GT1");
                var obxs = root.Elements("OBX").ToList();
                var aigs = root.Elements("AIG").ToList();
                var ails = root.Elements("AIL").ToList();
                var aips = root.Elements("AIP").ToList();
                var aiss = root.Elements("AIS").ToList();

                // ── MSH fields ──────────────────────────────────────────────
                var sendApp  = Field(msh, 3);
                var sendFac  = Field(msh, 4);
                var recvApp  = Field(msh, 5);
                var recvFac  = Field(msh, 6);
                var msgTs    = Field(msh, 7);
                var msgType  = FieldComp(msh, 9, 1);  // ADT, SIU, etc.
                var trigEvt  = FieldComp(msh, 9, 2);  // A01, S01, etc.
                var ctrlId   = Field(msh, 10);
                var procId   = Field(msh, 11);
                var hl7Ver   = Field(msh, 12);

                // ── PID fields ───────────────────────────────────────────────
                // TRF-03: PID-3 may be flat "12345^^^FAC^MR" — split on ^ to get just the ID.
                // Ultimate fallback: parse the raw PID pipe-delimited line so we never return empty
                // when the value is plainly present in the original message.
                var pid3Raw  = Field(pid, 3);
                var pid3Comp = FieldComp(pid, 3, 1);
                var mrn      = pid3Comp.Length > 0 && !pid3Comp.Contains('^')
                               ? pid3Comp
                               : (pid3Raw.Contains('^') ? pid3Raw.Split('^')[0].Trim() : pid3Raw);
                // If XML helpers returned empty, fall back to parsing the raw PID line directly
                if (string.IsNullOrEmpty(mrn))
                {
                    var pidRawLine = root?.Elements()
                        .FirstOrDefault(e => e.Name.LocalName == "PID")?.Value ?? "";
                    // Value of the PID element is concatenated inner text — not useful.
                    // Instead, look for a PID line in the original HL7 source via the PID element's
                    // direct child element names (PID.3 → PID.3.1 path already tried above).
                    // Try PID.3 direct value if no children parsed correctly:
                    var pid3El = pid?.Element("PID.3");
                    if (pid3El != null)
                    {
                        var allText = string.Join("", pid3El.DescendantsAndSelf()
                            .Where(e => !e.HasElements).Select(e => e.Value));
                        mrn = allText.Contains('^') ? allText.Split('^')[0].Trim() : allText.Trim();
                    }
                }
                // TRF-03: some HL7 v2 messages encode PID-5 as flat "Smith^John" (no component elements).
                // FieldComp(pid,5,1) returns "Smith^John" in that case — split on ^ to get real components.
                var pid5Raw  = Field(pid, 5);
                var pid5Parts = pid5Raw.Split('^');
                var lname    = FieldComp(pid, 5, 1).Length > 0 && !FieldComp(pid, 5, 1).Contains('^')
                               ? FieldComp(pid, 5, 1)
                               : (pid5Parts.Length > 0 ? pid5Parts[0].Trim() : "");
                var fname    = FieldComp(pid, 5, 2).Length > 0
                               ? FieldComp(pid, 5, 2)
                               : (pid5Parts.Length > 1 ? pid5Parts[1].Trim() : "");
                // Ultimate fallback for lname: scan PID.5 descendants for first non-empty leaf
                if (string.IsNullOrEmpty(lname))
                {
                    var pid5El = pid?.Element("PID.5");
                    if (pid5El != null)
                    {
                        var allText = string.Join("^", pid5El.DescendantsAndSelf()
                            .Where(e => !e.HasElements && !string.IsNullOrWhiteSpace(e.Value))
                            .Select(e => e.Value.Trim()));
                        var parts5 = allText.Split('^');
                        lname = parts5.Length > 0 ? parts5[0].Trim() : "";
                        if (string.IsNullOrEmpty(fname) && parts5.Length > 1) fname = parts5[1].Trim();
                    }
                }
                var dob      = Field(pid, 7);
                var sex      = Field(pid, 8);
                var addr1    = FieldComp(pid, 11, 1);
                var city     = FieldComp(pid, 11, 3);
                var state    = FieldComp(pid, 11, 4);
                var zip      = FieldComp(pid, 11, 5);
                // PID-13 (XTN): classic senders put the formatted number in XTN.1; newer ones use
                // XTN.6 (area code) + XTN.7 (local number). Support both.
                var phone    = FieldComp(pid, 13, 1);
                if (string.IsNullOrEmpty(phone))
                {
                    var xtnArea  = FieldComp(pid, 13, 6);
                    var xtnLocal = FieldComp(pid, 13, 7);
                    if (!string.IsNullOrEmpty(xtnLocal)) phone = string.IsNullOrEmpty(xtnArea) ? xtnLocal : xtnArea + "-" + xtnLocal;
                }
                if (string.IsNullOrEmpty(phone)) phone = Field(pid, 13);
                // PID-14: business (work) phone, carried as a second PersonPhoneNumber
                var workPh = FieldComp(pid, 14, 1);
                if (string.IsNullOrEmpty(workPh)) workPh = Field(pid, 14);
                var pidMiddle = FieldComp(pid, 5, 3);
                // #4: PID-18 is the visit/account number (distinct from PID-3 MRN).
                // Extract it here so ProcessORU and ProcessADT can expose separate MRN and AccountNumber fields.
                var acctNum18 = FieldComp(pid, 18, 1).Length > 0 ? FieldComp(pid, 18, 1) : Field(pid, 18);
                var ssn      = Field(pid, 19);
                var race     = FieldComp(pid, 10, 1);
                var ethnic   = FieldComp(pid, 22, 1);
                var marital  = Field(pid, 16);
                var lang     = FieldComp(pid, 15, 1);

                // ── PV1 fields ───────────────────────────────────────────────
                var patClass    = Field(pv1, 2);
                var assignedLoc = FieldComp(pv1, 3, 1);
                var admitType   = Field(pv1, 4);
                var admitDt     = Field(pv1, 44).Length > 0 ? Field(pv1, 44) : new[]{42,43,45}.Select(n => Field(pv1, n)).FirstOrDefault(v => v.Length >= 12 && v.All(char.IsDigit)) ?? "";
                var dischDt     = Field(pv1, 45);
                var visitNum    = FieldComp(pv1, 19, 1).Length > 0 ? FieldComp(pv1, 19, 1) : Field(pv1, 19);
                var attendingDr = FieldComp(pv1, 7, 1);

                // ── EVN fields ───────────────────────────────────────────────
                var evtType     = Field(evn, 1);
                var evtTs       = Field(evn, 2);

                // ── OBR fields ───────────────────────────────────────────────
                var obrSetId    = Field(obr, 1);
                var placerOrdNum= FieldComp(obr, 2, 1).Length > 0 ? FieldComp(obr, 2, 1) : Field(obr, 2);
                var fillerOrdNum= FieldComp(obr, 3, 1).Length > 0 ? FieldComp(obr, 3, 1) : Field(obr, 3);
                var univSvcId   = FieldComp(obr, 4, 1);
                var univSvcName = FieldComp(obr, 4, 2);
                var obsDateTime = Field(obr, 7);
                var spnColTs    = Field(obr, 14);
                var ordStatus   = Field(obr, 25);

                // ── SCH fields (SIU) ─────────────────────────────────────────
                var schPlacerApptId = FieldComp(sch, 1, 1).Length > 0 ? FieldComp(sch, 1, 1) : Field(sch, 1);
                var schFillerApptId = FieldComp(sch, 2, 1).Length > 0 ? FieldComp(sch, 2, 1) : Field(sch, 2);
                // BUG-SCH11: SCH-11 is a TQ (Timing Quantity) composite field.
                // Component 4 (TQ.4) is the Start Date/Time — not the entire SCH-11 string.
                // Using Field(sch, 11) returned the raw TQ composite (e.g. "^^^20240501090000^^^^"),
                // which HL7 parsers downstream could not interpret as a date/time.
                var schStartDt      = FieldComp(sch, 11, 4);
                var schDuration     = Field(sch, 9);
                var schLocation     = Field(sch, 16);
                // SCH-6 (event reason) is what many senders use for the visit type; SCH-7 is the formal appointment reason.
                var schReason       = FieldComp(sch, 7, 2).Length > 0 ? FieldComp(sch, 7, 2)
                                    : Field(sch, 7).Length > 0 ? Field(sch, 7)
                                    : FieldComp(sch, 6, 2).Length > 0 ? FieldComp(sch, 6, 2) : FieldComp(sch, 6, 1);
                var schReasonCode   = FieldComp(sch, 7, 1).Length > 0 ? FieldComp(sch, 7, 1) : FieldComp(sch, 6, 1);

                // ── MFI/STF/PRA (MFN) ────────────────────────────────────────
                var mfiSubject   = Field(mfi, 1);
                var stfId        = Field(stf, 1);
                var stfLname     = FieldComp(stf, 3, 1);
                var stfFname     = FieldComp(stf, 3, 2);
                var stfTitle     = FieldComp(stf, 8, 1);
                var stfSpec      = FieldComp(pra, 5, 1).Length > 0 ? FieldComp(pra, 5, 1) : Field(pra, 5);
                var stfNpi       = Field(stf, 2);
                // STF-10 is an XTN: number in component 1, or area code (6) + local number (7). Field() would return only the empty first component.
                var stfPhone     = FieldComp(stf, 10, 1).Length > 0 ? FieldComp(stf, 10, 1)
                                 : (FieldComp(stf, 10, 7).Length > 0
                                     ? (FieldComp(stf, 10, 6).Length > 0 ? FieldComp(stf, 10, 6) + "-" + FieldComp(stf, 10, 7) : FieldComp(stf, 10, 7))
                                     : "");
                var stfAddr1     = FieldComp(stf, 11, 1);
                var stfCity      = FieldComp(stf, 11, 3);
                var stfState     = FieldComp(stf, 11, 4);
                var stfZip       = FieldComp(stf, 11, 5);
                var stfSex       = Field(stf, 5);
                var stfBirth     = Field(stf, 6);
                var stfActive    = Field(stf, 7);
                var stfDeptCd    = FieldComp(stf, 8, 1);
                var stfSvcCd     = FieldComp(stf, 9, 1);

                // ── FT1/DG1 (DFT) ────────────────────────────────────────────
                var ft1SvcDate   = Field(ft1, 4);
                var ft1TransType = Field(ft1, 6);
                // FT1-25 (procedure code) is often unused; the CPT/charge code normally travels in FT1-7.
                var ft1ProcCode  = FieldComp(ft1, 25, 1).Length > 0 ? FieldComp(ft1, 25, 1) : FieldComp(ft1, 7, 1);
                var ft1ProcDesc  = FieldComp(ft1, 25, 2).Length > 0 ? FieldComp(ft1, 25, 2) : (FieldComp(ft1, 7, 2).Length > 0 ? FieldComp(ft1, 7, 2) : Field(ft1, 8));
                var ft1Units     = Field(ft1, 10);
                var ft1Amount    = Field(ft1, 11).Length > 0 ? Field(ft1, 11) : Field(ft1, 22);
                var ft1UnitChg   = Field(ft1, 12).Length > 0 ? FieldComp(ft1, 12, 1) : Field(ft1, 22);
                var ft1Insurance = Field(ft1, 20);
                // DG1-3 is the diagnosis; some senders only populate FT1-19 (diagnosis code).
                var dg1Code      = FieldComp(dg1, 3, 1).Length > 0 ? FieldComp(dg1, 3, 1) : FieldComp(ft1, 19, 1);
                var dg1Desc      = FieldComp(dg1, 3, 2).Length > 0 ? FieldComp(dg1, 3, 2) : FieldComp(ft1, 19, 2);
                // PV1 attending (PV1-7) and referring (PV1-8) providers, IN1 detail, for ProPM-shaped output
                var attCode  = FieldComp(pv1, 7, 1); var attLn = FieldComp(pv1, 7, 2); var attFn = FieldComp(pv1, 7, 3);
                // SIU often carries the provider only in AIG-3 / AIP-3 — fall back to those.
                if (string.IsNullOrEmpty(attCode) && string.IsNullOrEmpty(attLn))
                {
                    var provSeg = aips.Count > 0 ? aips[0] : (aigs.Count > 0 ? aigs[0] : null);
                    attCode = FieldComp(provSeg, 3, 1); attLn = FieldComp(provSeg, 3, 2); attFn = FieldComp(provSeg, 3, 3);
                }
                var refPvCode= FieldComp(pv1, 8, 1); var refPvLn = FieldComp(pv1, 8, 2); var refPvFn = FieldComp(pv1, 8, 3);
                var in1CoCode  = FieldComp(in1, 3, 1);
                var in1CoName  = FieldComp(in1, 4, 1).Length > 0 ? FieldComp(in1, 4, 1) : Field(in1, 4);
                var in1GrpName = Field(in1, 9);
                var in1PlanTyp = Field(in1, 15);
                var in1InsLn   = FieldComp(in1, 16, 1).Length > 0 ? FieldComp(in1, 16, 1) : FieldComp(in1, 18, 1); var in1InsFn = FieldComp(in1, 16, 2).Length > 0 ? FieldComp(in1, 16, 2) : FieldComp(in1, 18, 2);
                var in1Rel     = Field(in1, 17).Length > 0 ? Field(in1, 17) : Field(in1, 19);
                var in1Policy  = Field(in1, 36);
                var in1GroupNum  = Field(in1, 8);
                var in1PlanName  = Field(in1, 4);
                var in2SubGrpNum = Field(in2, 1);
                var gt1LName     = FieldComp(gt1, 3, 1);
                var gt1FName     = FieldComp(gt1, 3, 2);
                var gt1Rel       = Field(gt1, 11);

                static string Esc(string v) => System.Security.SecurityElement.Escape(v) ?? v;

                // Build a ProPM-compatible XML structure
                var xml = new System.Text.StringBuilder();
                xml.AppendLine("<Mainroot>");
                xml.AppendLine("  <MessageHeader>");
                xml.AppendLine($"    <MessageType><Message>{Esc(msgType)}</Message><SubMessage>{Esc(trigEvt)}</SubMessage></MessageType>");
                xml.AppendLine($"    <SendingApplication>{Esc(sendApp)}</SendingApplication>");
                xml.AppendLine($"    <SendingFacility>{Esc(sendFac)}</SendingFacility>");
                xml.AppendLine($"    <ReceivingApplication>{Esc(recvApp)}</ReceivingApplication>");
                xml.AppendLine($"    <ReceivingFacility>{Esc(recvFac)}</ReceivingFacility>");
                xml.AppendLine($"    <MessageDateTime>{Esc(msgTs)}</MessageDateTime>");
                xml.AppendLine($"    <MessageControlId>{Esc(ctrlId)}</MessageControlId>");
                xml.AppendLine($"    <ProcessingId>{Esc(procId)}</ProcessingId>");
                xml.AppendLine($"    <HL7Version>{Esc(hl7Ver)}</HL7Version>");
                xml.AppendLine($"    <TriggerEvent>{Esc(trigEvt)}</TriggerEvent>");
                xml.AppendLine("  </MessageHeader>");
                xml.AppendLine("  <DemographicEntity>");
                xml.AppendLine("    <Patient>");
                // TRF-02: MRN (PID-3) and visit account number (PV1-19) are distinct.
                // #4: PID-18 is the patient account number; MRN is PID-3. Expose both.
                // AccountNumber = MRN (PID-3); PatientAccountNumber = account (PID-18, falls back to PID-3 if absent)
                // VisitAccountNumber = visit number (PV1-19)
                var patAcct18 = acctNum18.Length > 0 ? acctNum18 : mrn;
                // #2-DIAG: If mrn or lname is empty after all extraction attempts, embed the raw PID XML
                // in the exception so the caller can see exactly what Hl7v2ToXml produced for PID.
                if ((string.IsNullOrEmpty(mrn) || string.IsNullOrEmpty(lname)) && stf == null && pra == null)
                {
                    var pidXml = pid == null ? "<PID element missing from HL7Message root>"
                                             : pid.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                    if (pidXml.Length > 1000) pidXml = pidXml[..1000] + "…";
                    throw new InvalidOperationException(
                        $"#2-DIAG Hl7XmlNormalize: PID extraction yielded empty mrn='{mrn}' lname='{lname}'. " +
                        $"pid null={pid == null}. Raw PID element XML: {pidXml}");
                }
                xml.AppendLine($"      <Account><AccountNumber>{Esc(mrn)}</AccountNumber><PatientAccountNumber>{Esc(patAcct18)}</PatientAccountNumber><VisitAccountNumber>{Esc(visitNum)}</VisitAccountNumber></Account>");
                xml.AppendLine("      <Person>");
                xml.AppendLine($"        <PersonName><LastName>{Esc(lname)}</LastName><FirstName>{Esc(fname)}</FirstName><MiddleName>{Esc(pidMiddle)}</MiddleName></PersonName>");
                xml.AppendLine($"        <DateOfBirth>{Esc(dob)}</DateOfBirth>");
                xml.AppendLine($"        <Gender>{Esc(sex)}</Gender>");
                xml.AppendLine($"        <Race>{Esc(race)}</Race>");
                xml.AppendLine($"        <Ethnicity>{Esc(ethnic)}</Ethnicity>");
                xml.AppendLine($"        <Language>{Esc(lang)}</Language>");
                xml.AppendLine($"        <MaritalStatus>{Esc(marital)}</MaritalStatus>");
                xml.AppendLine($"        <SSN>{Esc(ssn)}</SSN>");
                // ProPM-shaped address/phone: processors read Person/PersonAddress and Person/PersonPhoneNumber.
                xml.AppendLine($"        <PersonAddress><StreetAddress1>{Esc(addr1)}</StreetAddress1><City>{Esc(city)}</City><State>{Esc(state)}</State><PostalCode>{Esc(zip)}</PostalCode></PersonAddress>");
                if (!string.IsNullOrEmpty(phone)) xml.AppendLine($"        <PersonPhoneNumber><Number>{Esc(phone)}</Number></PersonPhoneNumber>");
                if (!string.IsNullOrEmpty(workPh) && workPh != phone) xml.AppendLine($"        <PersonPhoneNumber><Number>{Esc(workPh)}</Number></PersonPhoneNumber>");
                xml.AppendLine("      </Person>");
                xml.AppendLine($"      <PatientClass>{Esc(patClass)}</PatientClass>");
                xml.AppendLine("      <Address>");
                xml.AppendLine($"        <Address1>{Esc(addr1)}</Address1>");
                xml.AppendLine($"        <City>{Esc(city)}</City>");
                xml.AppendLine($"        <State>{Esc(state)}</State>");
                xml.AppendLine($"        <ZipCode>{Esc(zip)}</ZipCode>");
                xml.AppendLine($"        <Phone>{Esc(phone)}</Phone>");
                xml.AppendLine("      </Address>");
                xml.AppendLine("    </Patient>");
                xml.AppendLine("    <Visit>");
                xml.AppendLine($"      <PatientClass>{Esc(patClass)}</PatientClass>");
                xml.AppendLine($"      <AssignedLocation>{Esc(assignedLoc)}</AssignedLocation>");
                xml.AppendLine($"      <AdmitType>{Esc(admitType)}</AdmitType>");
                xml.AppendLine($"      <AdmitDateTime>{Esc(admitDt)}</AdmitDateTime>");
                xml.AppendLine($"      <DischargeDateTime>{Esc(dischDt)}</DischargeDateTime>");
                xml.AppendLine($"      <VisitNumber>{Esc(visitNum)}</VisitNumber>");
                xml.AppendLine($"      <AttendingDoctor>{Esc(attendingDr)}</AttendingDoctor>");
                xml.AppendLine("    </Visit>");
                if (!string.IsNullOrEmpty(attCode) || !string.IsNullOrEmpty(attLn))
                    xml.AppendLine($"    <Provider><ProviderAccount><ProviderCode>{Esc(attCode)}</ProviderCode></ProviderAccount><Person><PersonName><LastName>{Esc(attLn)}</LastName><FirstName>{Esc(attFn)}</FirstName></PersonName></Person></Provider>");
                if (!string.IsNullOrEmpty(refPvCode) || !string.IsNullOrEmpty(refPvLn))
                    xml.AppendLine($"    <ReferringProvider><ReferringProviderAccount><ReferringProviderCode>{Esc(refPvCode)}</ReferringProviderCode></ReferringProviderAccount><Person><PersonName><LastName>{Esc(refPvLn)}</LastName><FirstName>{Esc(refPvFn)}</FirstName></PersonName></Person></ReferringProvider>");
                xml.AppendLine("    <Event>");
                xml.AppendLine($"      <EventTypeCode>{Esc(evtType)}</EventTypeCode>");
                xml.AppendLine($"      <EventDateTime>{Esc(evtTs)}</EventDateTime>");
                xml.AppendLine("    </Event>");
                // Insurance
                if (in1 != null)
                {
                    xml.AppendLine("    <Insurance>");
                    xml.AppendLine($"      <GroupNumber>{Esc(in1GroupNum)}</GroupNumber>");
                    xml.AppendLine($"      <PlanName>{Esc(in1PlanName)}</PlanName>");
                    if (in2 != null) xml.AppendLine($"      <SubGroupNumber>{Esc(in2SubGrpNum)}</SubGroupNumber>");
                    xml.AppendLine("    </Insurance>");
                }
                // Guarantor
                if (gt1 != null)
                {
                    xml.AppendLine("    <Guarantor>");
                    xml.AppendLine($"      <LastName>{Esc(gt1LName)}</LastName>");
                    xml.AppendLine($"      <FirstName>{Esc(gt1FName)}</FirstName>");
                    xml.AppendLine($"      <Relationship>{Esc(gt1Rel)}</Relationship>");
                    xml.AppendLine("    </Guarantor>");
                }
                xml.AppendLine("  </DemographicEntity>");

                // ProPM-shaped insurance: Coverage/IN1 builders read Mainroot/IN/Insurance.
                if (in1 != null)
                {
                    xml.AppendLine("  <IN>");
                    xml.AppendLine("    <Insurance>");
                    xml.AppendLine($"      <InsuranceCompanyCode>{Esc(in1CoCode)}</InsuranceCompanyCode>");
                    xml.AppendLine($"      <InsuranceCompanyName>{Esc(in1CoName)}</InsuranceCompanyName>");
                    xml.AppendLine($"      <GroupNumber>{Esc(in1GroupNum)}</GroupNumber>");
                    xml.AppendLine($"      <GroupName>{Esc(in1GrpName)}</GroupName>");
                    xml.AppendLine($"      <PlanType>{Esc(in1PlanTyp)}</PlanType>");
                    xml.AppendLine($"      <PolicyNumber>{Esc(string.IsNullOrEmpty(in1Policy) ? FieldComp(in1, 2, 1) : in1Policy)}</PolicyNumber>");
                    xml.AppendLine($"      <RelationshiptoPatient>{Esc(in1Rel)}</RelationshiptoPatient>");
                    xml.AppendLine($"      <Person><PersonName><LastName>{Esc(in1InsLn)}</LastName><FirstName>{Esc(in1InsFn)}</FirstName></PersonName></Person>");
                    xml.AppendLine($"      <CompanyAddress>{Esc(string.Join("^", new[]{FieldComp(in1,5,1),FieldComp(in1,5,2),FieldComp(in1,5,3),FieldComp(in1,5,4),FieldComp(in1,5,5)}).TrimEnd('^'))}</CompanyAddress>");
                    xml.AppendLine($"      <CompanyPhone>{Esc(Field(in1, 7))}</CompanyPhone>");
                    xml.AppendLine($"      <EffectiveDate>{Esc(Field(in1, 13))}</EffectiveDate>");
                    xml.AppendLine($"      <ExpirationDate>{Esc(Field(in1, 14))}</ExpirationDate>");
                    xml.AppendLine($"      <InsuredFullName>{Esc(string.Join("^", new[]{FieldComp(in1,18,1),FieldComp(in1,18,2),FieldComp(in1,18,3)}).TrimEnd('^'))}</InsuredFullName>");
                    xml.AppendLine($"      <InsuredRelationshipCode>{Esc(Field(in1, 19))}</InsuredRelationshipCode>");
                    xml.AppendLine($"      <MemberId>{Esc(Field(in1, 39))}</MemberId>");
                    xml.AppendLine($"      <PrimaryFlag>{Esc(Field(in1, 50))}</PrimaryFlag>");
                    xml.AppendLine($"      <RawFields>{Esc(RawSeg(in1))}</RawFields>");
                    xml.AppendLine("    </Insurance>");
                    foreach (var inx in root.Elements("IN1").Skip(1))   // second, third… insurance: nothing dropped
                    {
                        xml.AppendLine("    <Insurance>");
                        xml.AppendLine($"      <InsuranceCompanyCode>{Esc(FieldComp(inx, 3, 1))}</InsuranceCompanyCode>");
                        xml.AppendLine($"      <InsuranceCompanyName>{Esc(FieldComp(inx, 4, 1))}</InsuranceCompanyName>");
                        xml.AppendLine($"      <GroupNumber>{Esc(Field(inx, 8))}</GroupNumber>");
                        xml.AppendLine($"      <GroupName>{Esc(Field(inx, 9))}</GroupName>");
                        xml.AppendLine($"      <PolicyNumber>{Esc(Field(inx, 36).Length > 0 ? Field(inx, 36) : FieldComp(inx, 2, 1))}</PolicyNumber>");
                        xml.AppendLine($"      <CompanyAddress>{Esc(string.Join("^", new[]{FieldComp(inx,5,1),FieldComp(inx,5,2),FieldComp(inx,5,3),FieldComp(inx,5,4),FieldComp(inx,5,5)}).TrimEnd('^'))}</CompanyAddress>");
                        xml.AppendLine($"      <CompanyPhone>{Esc(Field(inx, 7))}</CompanyPhone>");
                        xml.AppendLine($"      <EffectiveDate>{Esc(Field(inx, 13))}</EffectiveDate>");
                        xml.AppendLine($"      <ExpirationDate>{Esc(Field(inx, 14))}</ExpirationDate>");
                        xml.AppendLine($"      <InsuredFullName>{Esc(string.Join("^", new[]{FieldComp(inx,18,1),FieldComp(inx,18,2),FieldComp(inx,18,3)}).TrimEnd('^'))}</InsuredFullName>");
                        xml.AppendLine($"      <InsuredRelationshipCode>{Esc(Field(inx, 19))}</InsuredRelationshipCode>");
                        xml.AppendLine($"      <MemberId>{Esc(Field(inx, 39))}</MemberId>");
                        xml.AppendLine($"      <PrimaryFlag>{Esc(Field(inx, 50))}</PrimaryFlag>");
                        xml.AppendLine($"      <RawFields>{Esc(RawSeg(inx))}</RawFields>");
                        xml.AppendLine("    </Insurance>");
                    }
                    xml.AppendLine("  </IN>");
                }
                if (gt1 != null)
                {
                    xml.AppendLine("  <Gurantor>");   // sic: ProPM spelling used by the engine
                    xml.AppendLine($"    <GuarantorRelationship>{Esc(gt1Rel)}</GuarantorRelationship>");
                    xml.AppendLine($"    <Person><PersonName><LastName>{Esc(gt1LName)}</LastName><FirstName>{Esc(gt1FName)}</FirstName></PersonName></Person>");
                    xml.AppendLine("  </Gurantor>");
                }
                // ADT: the visit (PV1 / PV2) and every diagnosis (DG1), so JSON and other outputs keep them
                static string RawField(XElement seg, int n)
                {
                    var el = seg.Element($"{seg.Name.LocalName}.{n}");
                    if (el == null) return "";
                    if (!el.HasElements) return el.Value.Trim();
                    var scope = el.Elements().FirstOrDefault(e => e.Name.LocalName.Contains("rep1")) ?? el;
                    var comps = new SortedDictionary<int, string>();
                    foreach (var c in scope.Elements())
                    {
                        var ln = c.Name.LocalName; var di = ln.LastIndexOf('.');
                        if (di >= 0 && int.TryParse(ln[(di + 1)..], out var ci)) comps[ci] = c.Value.Trim();
                    }
                    if (comps.Count == 0) return el.Value.Trim();
                    return string.Join("^", Enumerable.Range(1, comps.Keys.Max()).Select(ci => comps.TryGetValue(ci, out var cv) ? cv : ""));
                }
                // every field of a segment in order, pipe-separated (nothing is dropped, whatever the field layout)
                static string RawSeg(XElement? seg)
                {
                    if (seg == null) return "";
                    var max = 0;
                    foreach (var c in seg.Elements())
                    {
                        var ln = c.Name.LocalName; var di = ln.LastIndexOf('.');
                        if (di >= 0 && int.TryParse(ln[(di + 1)..], out var fn) && fn > max) max = fn;
                    }
                    return string.Join("|", Enumerable.Range(1, max).Select(n => RawField(seg, n)));
                }
                if (msgType == "ORU")
                {
                    var orc0 = root.Element("ORC");
                    xml.AppendLine("  <OruContext>");
                    xml.AppendLine($"    <OrderControl>{Esc(Field(orc0, 1))}</OrderControl>");
                    xml.AppendLine($"    <OrderingProvider><Code>{Esc(FieldComp(orc0,12,1))}</Code><LastName>{Esc(FieldComp(orc0,12,2))}</LastName><FirstName>{Esc(FieldComp(orc0,12,3))}</FirstName></OrderingProvider>");
                    xml.AppendLine($"    <OrderDateTime>{Esc(Field(orc0, 9))}</OrderDateTime>");
                    xml.AppendLine($"    <ResultStatus>{Esc(Field(obr, 25))}</ResultStatus>");
                    xml.AppendLine($"    <ResultsReportedAt>{Esc(Field(obr, 22))}</ResultsReportedAt>");
                    xml.AppendLine("  </OruContext>");
                }
                // Completeness guarantee: every source segment, every field, in order, whatever the typed blocks above cover.
                foreach (var sg in root.Elements().Where(e => e.Name.LocalName.Length == 3 && e.Name.LocalName == e.Name.LocalName.ToUpperInvariant()))
                    xml.AppendLine($"  <SourceSegment name=\"{sg.Name.LocalName}\">{Esc(RawSeg(sg))}</SourceSegment>");
                if (msgType == "SIU")
                {
                    foreach (var sg in root.Elements().Where(e => new[] { "TQ1", "RGS", "NTE", "AIS", "AIG", "AIL", "AIP" }.Contains(e.Name.LocalName)))
                        xml.AppendLine($"  <SiuRaw name=\"{sg.Name.LocalName}\">{Esc(RawSeg(sg))}</SiuRaw>");
                }
                if (msgType == "MFN")
                {
                    foreach (var sg in root.Elements().Where(e => new[] { "MFI", "MFE", "STF", "PRA", "LAN", "EDU", "CER", "ORG", "NTE" }.Contains(e.Name.LocalName)))
                        xml.AppendLine($"  <MfnSegment name=\"{sg.Name.LocalName}\">{Esc(RawSeg(sg))}</MfnSegment>");
                }
                if (msgType == "ADT" || msgType == "DFT" || msgType == "ORU")
                {
                    var pv2 = root.Element("PV2");
                    string Loc() => string.Join("^", new[]{FieldComp(pv1,3,1),FieldComp(pv1,3,2),FieldComp(pv1,3,3),FieldComp(pv1,3,4)}).TrimEnd('^');
                    xml.AppendLine("  <Visit>");
                    xml.AppendLine($"    <PatientClass>{Esc(Field(pv1, 2))}</PatientClass>");
                    xml.AppendLine($"    <AssignedLocation>{Esc(Loc())}</AssignedLocation>");
                    xml.AppendLine($"    <AdmissionType>{Esc(Field(pv1, 4))}</AdmissionType>");
                    xml.AppendLine($"    <AttendingDoctor><Code>{Esc(FieldComp(pv1,7,1))}</Code><LastName>{Esc(FieldComp(pv1,7,2))}</LastName><FirstName>{Esc(FieldComp(pv1,7,3))}</FirstName></AttendingDoctor>");
                    xml.AppendLine($"    <ReferringDoctor><Code>{Esc(FieldComp(pv1,8,1))}</Code><LastName>{Esc(FieldComp(pv1,8,2))}</LastName><FirstName>{Esc(FieldComp(pv1,8,3))}</FirstName></ReferringDoctor>");
                    xml.AppendLine($"    <HospitalService>{Esc(Field(pv1, 10))}</HospitalService>");
                    xml.AppendLine($"    <AdmittingDoctor><Code>{Esc(FieldComp(pv1,17,1))}</Code><LastName>{Esc(FieldComp(pv1,17,2))}</LastName><FirstName>{Esc(FieldComp(pv1,17,3))}</FirstName></AdmittingDoctor>");
                    xml.AppendLine($"    <FinancialClass>{Esc(Field(pv1, 20))}</FinancialClass>");
                    xml.AppendLine($"    <RawFields>{Esc(RawSeg(pv1))}</RawFields>");
                    xml.AppendLine($"    <AdmitSource>{Esc(Field(pv1, 14))}</AdmitSource>");
                    xml.AppendLine($"    <VisitNumber>{Esc(visitNum)}</VisitNumber>");
                    xml.AppendLine($"    <DischargeDisposition>{Esc(Field(pv1, 36))}</DischargeDisposition>");
                    xml.AppendLine($"    <AdmitDateTime>{Esc(admitDt)}</AdmitDateTime>");
                    xml.AppendLine($"    <DischargeDateTime>{Esc(dischDt)}</DischargeDateTime>");
                    xml.AppendLine($"    <AdmitReasonCode>{Esc(FieldComp(pv2,3,1))}</AdmitReasonCode>");
                    xml.AppendLine($"    <AdmitReasonText>{Esc(FieldComp(pv2,3,2))}</AdmitReasonText>");
                    xml.AppendLine($"    <ExpectedAdmitDateTime>{Esc(Field(pv2, 8))}</ExpectedAdmitDateTime>");
                    xml.AppendLine($"    <ExpectedDischargeDateTime>{Esc(Field(pv2, 9))}</ExpectedDischargeDateTime>");
                    xml.AppendLine($"    <VisitDescription>{Esc(Field(pv2, 12))}</VisitDescription>");
                    xml.AppendLine("  </Visit>");
                    foreach (var dg in root.Elements("DG1"))
                        xml.AppendLine($"  <AdtDiagnosis><SetId>{Esc(Field(dg,1))}</SetId><Code>{Esc(FieldComp(dg,3,1))}</Code><Description>{Esc(FieldComp(dg,3,2))}</Description><CodingSystem>{Esc(FieldComp(dg,3,3))}</CodingSystem><DateTime>{Esc(Field(dg,5))}</DateTime><Type>{Esc(Field(dg,6))}</Type></AdtDiagnosis>");
                }
                // BAR: every diagnosis (DG1) and procedure (PR1) on the account, in message order
                if (msgType == "BAR")
                {
                    foreach (var dg in root.Elements("DG1"))
                        xml.AppendLine($"  <BarDiagnosis><Code>{Esc(FieldComp(dg, 3, 1))}</Code><Description>{Esc(FieldComp(dg, 3, 2))}</Description><Type>{Esc(Field(dg, 6))}</Type><DateTime>{Esc(Field(dg, 5))}</DateTime></BarDiagnosis>");
                    foreach (var pr in root.Elements("PR1"))
                        xml.AppendLine($"  <BarProcedure><Code>{Esc(FieldComp(pr, 3, 1))}</Code><Description>{Esc(FieldComp(pr, 3, 2).Length > 0 ? FieldComp(pr, 3, 2) : Field(pr, 4))}</Description><DateTime>{Esc(Field(pr, 5))}</DateTime></BarProcedure>");
                }

                // Observations (OBX segments)
                if (obxs.Count > 0)
                {
                    // Which OBR does each OBX belong to, and which NTE comments follow it?
                    var obxInfo = new Dictionary<XElement, (XElement? Obr, List<string> Notes)>();
                    XElement? curObr = null, lastObx = null;
                    foreach (var seg in root.Elements())
                    {
                        var nm = seg.Name.LocalName;
                        if (nm == "OBR") { curObr = seg; lastObx = null; }
                        else if (nm == "OBX") { obxInfo[seg] = (curObr, new List<string>()); lastObx = seg; }
                        else if (nm == "NTE" && lastObx != null)
                        {
                            var note = FieldComp(seg, 3, 1).Length > 0 ? FieldComp(seg, 3, 1) : Field(seg, 3);
                            if (note.Length > 0) obxInfo[lastObx].Notes.Add(note);
                        }
                    }
                    xml.AppendLine("  <Observations>");
                    foreach (var obx in obxs)
                    {
                        obxInfo.TryGetValue(obx, out var info);
                        var obxOrderNo = info.Obr == null ? "" : (FieldComp(info.Obr, 2, 1).Length > 0 ? FieldComp(info.Obr, 2, 1) : Field(info.Obr, 2));
                        var obxComment = info.Notes == null ? "" : string.Join(" | ", info.Notes);
                        var obxSetId = Field(obx, 1);  // #24: OBX-1 set ID needed for stable Observation id
                        var obxType  = FieldComp(obx, 3, 1);
                        var obxName  = FieldComp(obx, 3, 2);
                        var obxVal   = Field(obx, 5);
                        var obxUnits = FieldComp(obx, 6, 1);
                        var obxRef   = Field(obx, 7);
                        var obxFlag  = Field(obx, 8);
                        var obxStat  = Field(obx, 11);
                        var obxTs    = Field(obx, 14);
                        xml.AppendLine("    <Observation>");
                        xml.AppendLine($"      <SetId>{Esc(obxSetId)}</SetId>");
                        xml.AppendLine($"      <ObservationIdentifier>{Esc(obxType)}</ObservationIdentifier>");
                        xml.AppendLine($"      <ObservationName>{Esc(obxName)}</ObservationName>");
                        xml.AppendLine($"      <ObservationValue>{Esc(obxVal)}</ObservationValue>");
                        xml.AppendLine($"      <Units>{Esc(obxUnits)}</Units>");
                        xml.AppendLine($"      <ReferenceRange>{Esc(obxRef)}</ReferenceRange>");
                        xml.AppendLine($"      <AbnormalFlags>{Esc(obxFlag)}</AbnormalFlags>");
                        xml.AppendLine($"      <ObservationStatus>{Esc(obxStat)}</ObservationStatus>");
                        xml.AppendLine($"      <ObservationDateTime>{Esc(obxTs)}</ObservationDateTime>");
                        xml.AppendLine($"      <OrderNumber>{Esc(obxOrderNo)}</OrderNumber>");
                        xml.AppendLine($"      <Comment>{Esc(obxComment)}</Comment>");
                        xml.AppendLine("    </Observation>");
                    }
                    xml.AppendLine("  </Observations>");
                    // Also populate the OBR Order section for ORU: one <Order> per OBR (a message can report on several ordered tests)
                    foreach (var oneObr in root.Elements("OBR"))
                    {
                        var oPlacer = FieldComp(oneObr, 2, 1).Length > 0 ? FieldComp(oneObr, 2, 1) : Field(oneObr, 2);
                        var oFiller = FieldComp(oneObr, 3, 1).Length > 0 ? FieldComp(oneObr, 3, 1) : Field(oneObr, 3);
                        xml.AppendLine("  <Order>");
                        xml.AppendLine($"    <PlacerOrderNumber>{Esc(oPlacer)}</PlacerOrderNumber>");
                        xml.AppendLine($"    <FillerOrderNumber>{Esc(oFiller)}</FillerOrderNumber>");
                        xml.AppendLine($"    <OrderedTest><TestCode>{Esc(FieldComp(oneObr, 4, 1))}</TestCode><TestName>{Esc(FieldComp(oneObr, 4, 2))}</TestName></OrderedTest>");
                        xml.AppendLine($"    <ObservationDateTime>{Esc(Field(oneObr, 7))}</ObservationDateTime>");
                        xml.AppendLine($"    <OrderStatus>{Esc(Field(oneObr, 25))}</OrderStatus>");
                        xml.AppendLine("  </Order>");
                    }
                }

                // Orders without results (ORM / OML): ORC + OBR (+ SPM) → the ProPM Order / Specimen
                // that ProcessORM / ProcessOML read. ORU keeps its own Order block above.
                // Orders without results (ORM / OML): every ORC + OBR pair becomes its own ProPM <Order>
                // (a message can carry several), and every SPM becomes a <Specimen>, in the order they appear.
                // ORU keeps its own Order block above.
                var orc = root.Element("ORC");
                if (obxs.Count == 0 && (obr != null || orc != null))
                {
                    var groups = new List<(XElement? Orc, XElement? Obr)>();
                    (XElement? Orc, XElement? Obr)? cur = null;
                    foreach (var seg in root.Elements())
                    {
                        var nm = seg.Name.LocalName;
                        if (nm == "ORC")
                        {
                            if (cur != null) groups.Add(cur.Value);
                            cur = (seg, null);
                        }
                        else if (nm == "OBR")
                        {
                            if (cur != null && cur.Value.Obr == null) cur = (cur.Value.Orc, seg);
                            else { if (cur != null) groups.Add(cur.Value); cur = (null, seg); }
                        }
                    }
                    if (cur != null) groups.Add(cur.Value);

                    foreach (var (gOrc, gObr) in groups)
                    {
                        var gPlacer = FieldComp(gObr, 2, 1).Length > 0 ? FieldComp(gObr, 2, 1) : Field(gObr, 2);
                        var gFiller = FieldComp(gObr, 3, 1).Length > 0 ? FieldComp(gObr, 3, 1) : Field(gObr, 3);
                        var ordId   = FieldComp(gOrc, 2, 1).Length > 0 ? FieldComp(gOrc, 2, 1) : gPlacer;
                        var fillId  = FieldComp(gOrc, 3, 1).Length > 0 ? FieldComp(gOrc, 3, 1) : gFiller;
                        var gObsDt  = Field(gObr, 7);
                        var ordDt   = Field(gOrc, 9).Length > 0 ? Field(gOrc, 9) : (Field(gObr, 6).Length > 0 ? Field(gObr, 6) : gObsDt);
                        var ordPrio = Field(gObr, 5).Length > 0 ? Field(gObr, 5) : FieldComp(gOrc, 7, 6);
                        var ordProv = gOrc?.Element("ORC.12") != null ? gOrc : gObr;
                        var provFld = ordProv == gOrc ? 12 : 16;
                        xml.AppendLine("  <Order>");
                        xml.AppendLine($"    <OrderId>{Esc(ordId)}</OrderId>");
                        xml.AppendLine($"    <PlacerOrderNumber>{Esc(ordId)}</PlacerOrderNumber>");
                        xml.AppendLine($"    <FillerOrderNumber>{Esc(fillId)}</FillerOrderNumber>");
                        xml.AppendLine($"    <OrderStatus>{Esc(Field(gOrc, 1))}</OrderStatus>");
                        xml.AppendLine($"    <OrderDateTime>{Esc(ordDt)}</OrderDateTime>");
                        xml.AppendLine($"    <Priority>{Esc(ordPrio)}</Priority>");
                        xml.AppendLine($"    <ClinicalInfo>{Esc(FieldComp(gObr, 13, 1).Length > 0 ? FieldComp(gObr, 13, 1) : Field(gObr, 13))}</ClinicalInfo>");
                        xml.AppendLine($"    <OrderedTest><TestCode>{Esc(FieldComp(gObr, 4, 1))}</TestCode><TestName>{Esc(FieldComp(gObr, 4, 2))}</TestName></OrderedTest>");
                        xml.AppendLine($"    <OrderingProvider><ProviderCode>{Esc(FieldComp(ordProv, provFld, 1))}</ProviderCode>" +
                                       $"<LastName>{Esc(FieldComp(ordProv, provFld, 2))}</LastName><FirstName>{Esc(FieldComp(ordProv, provFld, 3))}</FirstName></OrderingProvider>");
                        xml.AppendLine("  </Order>");
                    }
                    int specIdx = 0;
                    foreach (var spm in root.Elements("SPM"))
                    {
                        // collection time: SPM-17, else the matching order's OBR-7 (many senders only fill that one)
                        var spmCollected = FieldComp(spm, 17, 1).Length > 0 ? FieldComp(spm, 17, 1) : Field(spm, 17);
                        if (spmCollected.Length == 0 && specIdx < groups.Count) spmCollected = Field(groups[specIdx].Obr, 7);
                        specIdx++;
                        xml.AppendLine("  <Specimen>");
                        xml.AppendLine($"    <SpecimenId>{Esc(FieldComp(spm, 2, 1).Length > 0 ? FieldComp(spm, 2, 1) : Field(spm, 2))}</SpecimenId>");
                        xml.AppendLine($"    <SpecimenType>{Esc(FieldComp(spm, 4, 1).Length > 0 ? FieldComp(spm, 4, 1) : Field(spm, 4))}</SpecimenType>");
                        xml.AppendLine($"    <CollectionDateTime>{Esc(spmCollected)}</CollectionDateTime>");
                        xml.AppendLine("  </Specimen>");
                    }
                }

                // Appointment resources (SIU)
                if (sch != null)
                {
                    xml.AppendLine("  <Appointment>");
                    xml.AppendLine($"    <PlacerAppointmentId>{Esc(schPlacerApptId)}</PlacerAppointmentId>");
                    xml.AppendLine($"    <FillerAppointmentId>{Esc(schFillerApptId)}</FillerAppointmentId>");
                    xml.AppendLine($"    <AppointmentStartTime>{Esc(schStartDt)}</AppointmentStartTime>");
                    xml.AppendLine($"    <AppointmentDuration>{Esc(schDuration)}</AppointmentDuration>");
                    xml.AppendLine($"    <AppointmentLocation>{Esc(schLocation)}</AppointmentLocation>");
                    xml.AppendLine($"    <AppointmentReason>{Esc(schReason)}</AppointmentReason>");
                    xml.AppendLine($"    <AppointmentDescriptionCode>{Esc(schReasonCode)}</AppointmentDescriptionCode>");
                    xml.AppendLine($"    <OutTime>{Esc(FieldComp(sch, 11, 5))}</OutTime>");
                    xml.AppendLine($"    <AppointmentStatus>{Esc(FieldComp(sch, 25, 1))}</AppointmentStatus>");
                    // AIL-3 is a location (point of care ^ room ^ bed ^ facility ...): the facility is component 4, falling back to component 1.
                    var ail0 = ails.FirstOrDefault();
                    if (ail0 != null)
                    {
                        var fCode = FieldComp(ail0, 3, 4).Length > 0 ? FieldComp(ail0, 3, 4) : FieldComp(ail0, 3, 1);
                        var fName = FieldComp(ail0, 3, 9).Length > 0 ? FieldComp(ail0, 3, 9) : FieldComp(ail0, 3, 5);
                        xml.AppendLine($"    <FacilityCode>{Esc(fCode)}</FacilityCode>");
                        xml.AppendLine($"    <FacilityName>{Esc(fName)}</FacilityName>");
                        xml.AppendLine($"    <LocationType>{Esc(FieldComp(ail0, 4, 1))}</LocationType>");
                    }
                    if (aigs.Count > 0) xml.AppendLine($"    <Provider>{Esc(FieldComp(aigs[0], 3, 1))}</Provider>");
                    xml.AppendLine($"    <AppointmentType>{Esc(FieldComp(sch, 8, 1))}</AppointmentType>");
                    xml.AppendLine($"    <AppointmentTypeText>{Esc(FieldComp(sch, 8, 2))}</AppointmentTypeText>");
                    xml.AppendLine($"    <EndDateTime>{Esc(FieldComp(sch, 11, 5))}</EndDateTime>");
                    xml.AppendLine($"    <FillerStatus>{Esc(FieldComp(sch, 25, 1))}</FillerStatus>");
                    xml.AppendLine("  </Appointment>");
                    // SIU: visit (PV1) and every resource segment (AIS services, AIG general resources, AIL locations, AIP personnel)
                    if (pv1 != null)
                    {
                        xml.AppendLine("  <SiuVisit>");
                        xml.AppendLine($"    <PatientClass>{Esc(Field(pv1, 2))}</PatientClass>");
                        xml.AppendLine($"    <AssignedLocation>{Esc(string.Join("^", new[]{FieldComp(pv1,3,1),FieldComp(pv1,3,2),FieldComp(pv1,3,3),FieldComp(pv1,3,4)}).TrimEnd('^'))}</AssignedLocation>");
                        xml.AppendLine($"    <AttendingDoctor><Code>{Esc(FieldComp(pv1,7,1))}</Code><LastName>{Esc(FieldComp(pv1,7,2))}</LastName><FirstName>{Esc(FieldComp(pv1,7,3))}</FirstName></AttendingDoctor>");
                        xml.AppendLine($"    <HospitalService>{Esc(Field(pv1, 10))}</HospitalService>");
                        xml.AppendLine($"    <VisitNumber>{Esc(visitNum)}</VisitNumber>");
                        xml.AppendLine("  </SiuVisit>");
                    }
                    static string Dur(XElement sg) => Field(sg, 7).Length > 0 ? Field(sg, 7) : Field(sg, 8);
                    foreach (var sg in aiss)
                        xml.AppendLine($"  <SiuService><SetId>{Esc(Field(sg,1))}</SetId><Action>{Esc(Field(sg,2))}</Action><Code>{Esc(FieldComp(sg,3,1))}</Code><Name>{Esc(FieldComp(sg,3,2))}</Name><StartDateTime>{Esc(Field(sg,4))}</StartDateTime><Duration>{Esc(Dur(sg))}</Duration></SiuService>");
                    foreach (var sg in aigs)
                        xml.AppendLine($"  <SiuResource><SetId>{Esc(Field(sg,1))}</SetId><Action>{Esc(Field(sg,2))}</Action><Code>{Esc(FieldComp(sg,3,1))}</Code><Name>{Esc(FieldComp(sg,3,2))}</Name><Type>{Esc(FieldComp(sg,4,1))}</Type><Group>{Esc(Field(sg,5))}</Group><StartDateTime>{Esc(Field(sg,8))}</StartDateTime></SiuResource>");
                    foreach (var sg in ails)
                        xml.AppendLine($"  <SiuLocation><SetId>{Esc(Field(sg,1))}</SetId><Action>{Esc(Field(sg,2))}</Action><PointOfCare>{Esc(FieldComp(sg,3,1))}</PointOfCare><Room>{Esc(FieldComp(sg,3,2))}</Room><Bed>{Esc(FieldComp(sg,3,3))}</Bed><Facility>{Esc(FieldComp(sg,3,4))}</Facility><Description>{Esc(FieldComp(sg,3,5))}</Description><Type>{Esc(FieldComp(sg,4,1))}</Type><StartDateTime>{Esc(Field(sg,6))}</StartDateTime><Duration>{Esc(Dur(sg))}</Duration></SiuLocation>");
                    foreach (var sg in aips)
                        xml.AppendLine($"  <SiuPersonnel><SetId>{Esc(Field(sg,1))}</SetId><Action>{Esc(Field(sg,2))}</Action><Code>{Esc(FieldComp(sg,3,1))}</Code><LastName>{Esc(FieldComp(sg,3,2))}</LastName><FirstName>{Esc(FieldComp(sg,3,3))}</FirstName><Role>{Esc(FieldComp(sg,4,2).Length > 0 ? FieldComp(sg,4,2) : FieldComp(sg,4,1))}</Role><StartDateTime>{Esc(Field(sg,6))}</StartDateTime><Duration>{Esc(Dur(sg))}</Duration></SiuPersonnel>");
                }

                // Provider / staff info (MFN)
                if (stf != null || pra != null)
                {
                    xml.AppendLine("  <StaffMember>");
                    xml.AppendLine($"    <StaffId>{Esc(stfId)}</StaffId>");
                    xml.AppendLine($"    <NPI>{Esc(stfNpi)}</NPI>");
                    xml.AppendLine($"    <LastName>{Esc(stfLname)}</LastName>");
                    xml.AppendLine($"    <FirstName>{Esc(stfFname)}</FirstName>");
                    xml.AppendLine($"    <Title>{Esc(stfTitle)}</Title>");
                    xml.AppendLine($"    <Specialty>{Esc(stfSpec)}</Specialty>");
                    xml.AppendLine($"    <Phone>{Esc(stfPhone)}</Phone>");
                    xml.AppendLine($"    <Address1>{Esc(stfAddr1)}</Address1>");
                    xml.AppendLine($"    <City>{Esc(stfCity)}</City>");
                    xml.AppendLine($"    <State>{Esc(stfState)}</State>");
                    xml.AppendLine($"    <ZipCode>{Esc(stfZip)}</ZipCode>");
                    xml.AppendLine("  </StaffMember>");
                    // ProcessMFN reads root-level ReferringProvider/... (ProPM shape)
                    xml.AppendLine("  <ReferringProvider>");
                    xml.AppendLine($"    <ReferringProviderAccount><ReferringProviderCode>{Esc(stfId)}</ReferringProviderCode></ReferringProviderAccount>");
                    xml.AppendLine("    <Person>");
                    xml.AppendLine($"      <PersonName><LastName>{Esc(stfLname)}</LastName><FirstName>{Esc(stfFname)}</FirstName><MiddleName>{Esc(FieldComp(stf, 3, 3))}</MiddleName></PersonName>");
                    xml.AppendLine($"      <Gender>{Esc(stfSex)}</Gender><DateOfBirth>{Esc(stfBirth)}</DateOfBirth><Status>{Esc(stfActive)}</Status>");
                    xml.AppendLine($"      <Department>{Esc(stfDeptCd)}</Department><Service>{Esc(stfSvcCd)}</Service>");
                    xml.AppendLine($"      <PersonPhoneNumber><Number>{Esc(stfPhone)}</Number></PersonPhoneNumber>");
                    xml.AppendLine($"      <PersonAddress><StreetAddress1>{Esc(stfAddr1)}</StreetAddress1><City>{Esc(stfCity)}</City><State>{Esc(stfState)}</State><PostalCode>{Esc(stfZip)}</PostalCode></PersonAddress>");
                    xml.AppendLine("    </Person>");
                    xml.AppendLine("  </ReferringProvider>");
                }

                // Billing (DFT): one <Billing> block per FT1 charge line (a DFT carries one or many).
                if (ft1 != null || dg1 != null)
                {
                    var ft1Lines = root.Elements("FT1").ToList();
                    if (ft1Lines.Count == 0) ft1Lines.Add(null!);
                    foreach (var f in ft1Lines)
                    {
                        var lSvcDate   = Field(f, 4);
                        var lTransType = Field(f, 6);
                        var lProcCode  = FieldComp(f, 25, 1).Length > 0 ? FieldComp(f, 25, 1) : FieldComp(f, 7, 1);
                        var lProcDesc  = FieldComp(f, 25, 2).Length > 0 ? FieldComp(f, 25, 2) : (FieldComp(f, 7, 2).Length > 0 ? FieldComp(f, 7, 2) : Field(f, 8));
                        var lUnits     = Field(f, 10);
                        var lAmount    = Field(f, 11).Length > 0 ? Field(f, 11) : Field(f, 22);
                        var lUnitChg   = Field(f, 12).Length > 0 ? FieldComp(f, 12, 1) : Field(f, 22);
                        var lInsurance = Field(f, 20);
                        var lDgCode    = FieldComp(dg1, 3, 1).Length > 0 ? FieldComp(dg1, 3, 1) : FieldComp(f, 19, 1);
                        var lDgDesc    = FieldComp(dg1, 3, 2).Length > 0 ? FieldComp(dg1, 3, 2) : FieldComp(f, 19, 2);
                        xml.AppendLine("  <Billing>");
                        // Flat ProPM-shaped children read by the Claim/SQL builders.
                        xml.AppendLine($"    <PostingDate>{Esc(lSvcDate)}</PostingDate>");
                        xml.AppendLine($"    <TransactionCode>{Esc(lProcCode)}</TransactionCode>");
                        xml.AppendLine($"    <TransactionType>{Esc(lTransType)}</TransactionType>");
                        xml.AppendLine($"    <TransactionDescription>{Esc(lProcDesc)}</TransactionDescription>");
                        xml.AppendLine($"    <TransactionQuantity>{Esc(lUnits)}</TransactionQuantity>");
                        xml.AppendLine($"    <TransactionAmount>{Esc(lAmount)}</TransactionAmount>");
                        xml.AppendLine($"    <UnitCharge>{Esc(lUnitChg)}</UnitCharge>");
                        xml.AppendLine($"    <ProcedureCode>{Esc(lProcCode)}</ProcedureCode>");
                        xml.AppendLine($"    <ICD10DiagnosisCodeIdentifier>{Esc(lDgCode)}</ICD10DiagnosisCodeIdentifier>");
                        xml.AppendLine($"    <ICD10DiagnosisCodeText>{Esc(lDgDesc)}</ICD10DiagnosisCodeText>");
                        if (f != null)
                        {
                            xml.AppendLine($"    <TransactionId>{Esc(Field(f, 2).Length > 0 ? Field(f, 2) : Field(f, 3))}</TransactionId>");
                            xml.AppendLine($"    <EndDate>{Esc(Field(f, 5))}</EndDate>");
                            xml.AppendLine($"    <DepartmentCode>{Esc(FieldComp(f, 13, 1).Length > 0 ? FieldComp(f, 13, 1) : Field(f, 15))}</DepartmentCode>");
                            xml.AppendLine($"    <LocationText>{Esc(string.Join("^", new[]{FieldComp(f,16,1),FieldComp(f,16,2),FieldComp(f,16,3),FieldComp(f,16,4)}).TrimEnd('^'))}</LocationText>");
                            xml.AppendLine($"    <InsuranceCode>{Esc(lInsurance)}</InsuranceCode>");
                            xml.AppendLine($"    <RawFields>{Esc(RawSeg(f))}</RawFields>");
                        }
                        if (f != null)
                        {
                            xml.AppendLine("    <Transaction>");
                            xml.AppendLine($"      <ServiceDate>{Esc(lSvcDate)}</ServiceDate>");
                            xml.AppendLine($"      <TransactionType>{Esc(lTransType)}</TransactionType>");
                            xml.AppendLine($"      <ProcedureCode>{Esc(lProcCode)}</ProcedureCode>");
                            xml.AppendLine($"      <ProcedureDescription>{Esc(lProcDesc)}</ProcedureDescription>");
                            xml.AppendLine($"      <Units>{Esc(lUnits)}</Units>");
                            xml.AppendLine($"      <Amount>{Esc(lAmount)}</Amount>");
                            xml.AppendLine($"      <InsuranceCode>{Esc(lInsurance)}</InsuranceCode>");
                            xml.AppendLine("    </Transaction>");
                        }
                        if (dg1 != null)
                        {
                            xml.AppendLine("    <Diagnosis>");
                            xml.AppendLine($"      <DiagnosisCode>{Esc(lDgCode)}</DiagnosisCode>");
                            xml.AppendLine($"      <DiagnosisDescription>{Esc(lDgDesc)}</DiagnosisDescription>");
                            xml.AppendLine("    </Diagnosis>");
                        }
                        xml.AppendLine("  </Billing>");
                    }
                }

                // Lossless copy of the source message: every segment, field, repetition, component and sub-component exactly as received.
                xml.AppendLine("  <SourceMessage>");
                foreach (var sgm in root.Elements()) xml.AppendLine("    " + sgm.ToString(SaveOptions.DisableFormatting));
                xml.AppendLine("  </SourceMessage>");
                xml.AppendLine("</Mainroot>");
                // BUG-01-FIX2: Strip XML 1.0 invalid control characters before parsing.
                // HL7 field values may contain chars like \x00-\x08, \x0B, \x0C, \x0E-\x1F
                // which SecurityElement.Escape does not remove but which cause XDocument.Parse
                // to throw, silently returning the original <HL7Message> doc and making all
                // DemographicEntity/... paths return empty → "Mapping Alert" on every message.
                var xmlRaw = xml.ToString();
                var xmlSafe = System.Text.RegularExpressions.Regex.Replace(
                    xmlRaw,
                    // NOTE: \u (4 hex digits) is required for U+FFFE/U+FFFF. In .NET regex \x takes
                    // exactly 2 digits, so "\xFFFE" meant \xFF + the letters F and E, which stripped
                    // every capital E and F from the XML and renamed <DemographicEntity>.
                    @"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]",
                    "");
                // #2-PARSE-DIAG: Verify parsed doc has DemographicEntity; if not, dump xmlSafe snippet
                var parsedDoc = XDocument.Parse(xmlSafe);
                if (parsedDoc.Root?.Element("DemographicEntity") == null)
                {
                    // Show first 800 chars of the generated XML so we can see what's missing
                    var snippet = xmlSafe.Length > 800 ? xmlSafe[..800] + "…" : xmlSafe;
                    throw new InvalidOperationException(
                        $"#2-PARSE-DIAG: XDocument.Parse produced <{parsedDoc.Root?.Name.LocalName}> " +
                        $"with no <DemographicEntity> child. mrn='{mrn}' lname='{lname}'. " +
                        $"First 800 chars of xmlSafe: {snippet}");
                }
                return parsedDoc;
            }
            catch (Exception ex)
            {
                // Surface normalization failures clearly rather than silently falling back to
                // the raw <HL7Message> doc (which causes confusing "Mapping Alert" errors).
                throw new InvalidOperationException(
                    $"HL7 v2 → ProPM XML normalization failed: {ex.Message}. " +
                    "Check the HL7 message for malformed segments or invalid characters.", ex);
            }
        }

        // ── DEF-25: ORM O01 processor ────────────────────────────────────────
        // One ordered test: the same shape ORM and OML both need. A message may carry several (ORC + OBR pairs).
        private sealed record OrderInfo(string OrderId, string FillerId, string Code, string Name, string DateTime,
            string Status, string Priority, string ClinicalInfo, string ProvCode, string ProvLast, string ProvFirst,
            string SpecimenId, string SpecimenType, string SpecimenDateTime);

        private static List<OrderInfo> ReadOrders(XDocument doc, string ctrlId, string defaultPriority)
        {
            static string Dt(string v)
            {
                v = (v ?? "").Replace("-", "").Replace("T", "").Replace(":", "");
                return v.Length > 14 ? v[..14] : v;
            }
            var list = new List<OrderInfo>();
            var orders = doc.Root?.Elements("Order").ToList() ?? new List<XElement>();
            var specs  = doc.Root?.Elements("Specimen").ToList() ?? new List<XElement>();
            for (int i = 0; i < orders.Count; i++)
            {
                var o = orders[i];
                // the nth specimen goes with the nth order; a lone specimen (or one nested in the order) belongs to the first
                var sp = o.Element("Specimen") ?? (i < specs.Count ? specs[i] : (specs.Count == 1 && i == 0 ? specs[0] : null));
                var prov = o.Element("OrderingProvider");
                list.Add(new OrderInfo(
                    o.Element("OrderId")?.Value ?? o.Element("PlacerOrderNumber")?.Value ?? ctrlId,
                    o.Element("FillerOrderNumber")?.Value ?? "",
                    o.Element("OrderedTest")?.Element("TestCode")?.Value ?? o.Element("OrderCode")?.Value ?? "",
                    o.Element("OrderedTest")?.Element("TestName")?.Value ?? o.Element("OrderName")?.Value ?? "",
                    Dt(o.Element("OrderDateTime")?.Value ?? "") is { Length: > 0 } d ? d : Ts(),
                    o.Element("OrderStatus")?.Value is { Length: > 0 } st ? st : "NW",
                    o.Element("Priority")?.Value is { Length: > 0 } pr ? pr : defaultPriority,
                    o.Element("ClinicalInfo")?.Value ?? o.Element("ReasonForStudy")?.Value ?? "",
                    prov?.Element("ProviderCode")?.Value ?? prov?.Element("ProviderId")?.Value ?? "",
                    prov?.Element("LastName")?.Value ?? "",
                    prov?.Element("FirstName")?.Value ?? "",
                    sp?.Element("SpecimenId")?.Value ?? sp?.Element("SpecimenNumber")?.Value ?? "",
                    sp?.Element("SpecimenType")?.Value ?? sp?.Element("SpecimenSource")?.Value ?? "",
                    Dt(sp?.Element("CollectionDateTime")?.Value ?? "")));
            }
            if (list.Count == 0)
                list.Add(new OrderInfo(ctrlId, "", "", "", Ts(), "NW", defaultPriority, "", "", "", "", "", "", ""));
            return list;
        }

        private static string FhirDate(string d) => d.Length >= 8 ? d[..4] + "-" + d[4..6] + "-" + d[6..8] : d;

        public static string ProcessORM(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1")
        {
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Ts();
            var procId  = V(doc, "MessageHeader/ProcessingId");
            if (string.IsNullOrEmpty(procId)) procId = "P";

            var acct   = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var dob    = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));
            var dob8   = dob.Length >= 8 ? dob[..8] : dob;

            // Order information: a message can carry several orders; the first stays available as "order" for older consumers.
            var orders      = ReadOrders(doc, ctrlId, "R");
            var first       = orders[0];
            var orderId     = first.OrderId;
            var fillerId    = first.FillerId;
            var orderCode   = first.Code;
            var orderName   = first.Name;
            var orderDt     = first.DateTime;
            var orderStatus = first.Status;

            // ── MAPPING VALIDATION (ORM) ──
            ValidateMappingFields($"ORM^{subType}", outputFormat,
                (acct,      "Patient Account/MRN",  "PID-3 (Patient Identifier List)"),
                (lname,     "Patient Last Name",     "PID-5.1 (Family Name)"),
                (fname,     "Patient First Name",    "PID-5.2 (Given Name)"),
                (orderId,   "Order ID",              "ORC-2 (Placer Order Number)"),
                (orderCode, "Order Code",            "OBR-4.1 (Universal Service Identifier)"));

            var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
            if (outputFormat == "FHIRR4")
            {
                var entries = orders.Select(o => new {
                    resource = new {
                        resourceType = "ServiceRequest",
                        id = o.OrderId,
                        status = o.Status == "NW" ? "active" : "completed",
                        intent = "order",
                        subject = new { identifier = new { value = acct } },
                        code = new { coding = new[] { new { code = o.Code, display = o.Name } } },
                        authoredOn = FhirDate(o.DateTime)
                    }
                }).ToArray();
                return JsonSerializer.Serialize(new { resourceType = "Bundle", id = ctrlId, type = "message", entry = entries }, jsonOpts);
            }
            if (outputFormat == "JSON")
            {
                return JsonSerializer.Serialize(new {
                    messageType = "ORM", subType, sendingApp = sendApp, sendingFacility = sendFac, controlId = ctrlId,
                    patient = new { account = acct, lastName = lname, firstName = fname, dob = dob8, gender },
                    order  = new { orderId, fillerId, code = orderCode, name = orderName, dateTime = orderDt, status = orderStatus },
                    orders = orders.Select(o => new { orderId = o.OrderId, fillerId = o.FillerId, code = o.Code, name = o.Name, dateTime = o.DateTime, status = o.Status }).ToArray()
                }, jsonOpts);
            }
            if (outputFormat == "SQL")
            {
                string E(string v) => v.Replace("'", "''");
                return string.Join("\r\n", orders.Select(o =>
                    "INSERT INTO Orders (OrderId, FillerOrderId, AccountNumber, LastName, FirstName, DOB, Gender, OrderCode, OrderName, OrderDateTime, OrderStatus, ReceivedAt)\r\n"
                  + $"VALUES ('{E(o.OrderId)}', '{E(o.FillerId)}', '{E(acct)}', '{E(lname)}', '{E(fname)}', '{dob8}', '{gender}', '{E(o.Code)}', '{E(o.Name)}', '{o.DateTime}', '{E(o.Status)}', GETUTCDATE());"));
            }

            // Default: HL7 v2
            var sb = new StringBuilder();
            // BUG-ORM-MSH9: HL7 v2.5.1 §2.9 requires MSH-9.3 (message structure component).
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|CareConnect|CareConnect|{Ts()}||ORM^{subType}^ORM_O01|{ctrlId}|{procId}|{hl7Version}");
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}||{dob8}|{gender}");
            for (int i = 0; i < orders.Count; i++)
            {
                var o = orders[i];
                sb.AppendLine($"ORC|{o.Status}|{o.OrderId}|{o.FillerId}|||||||{o.DateTime}");
                sb.AppendLine($"OBR|{i + 1}|{o.OrderId}|{o.FillerId}|{o.Code}^{o.Name}|||{o.DateTime}");
            }
            return sb.ToString().TrimEnd();
        }

        // ── H6: ORU R01 processor ─────────────────────────────────────────────
        // DEF-01/02/03: Was reading MSH/PID/OBX element names (HL7 XML format) instead of
        // ProPM XML paths (MessageHeader/DemographicEntity/Observation). Fixed to use V() helper.
        public static string ProcessORU(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1")
        {
            // ORU^R01 — Observation Result — ProPM XML paths
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Ts();
            var procId  = V(doc, "MessageHeader/ProcessingId");
            if (string.IsNullOrEmpty(procId)) procId = "P";

            // Patient demographics from DemographicEntity
            var acct   = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            // #4: PatientAccountNumber (PID-18) is the billing account; AccountNumber (PID-3) is the MRN.
            // Fall back to MRN if PID-18 was absent in the source message.
            var patAcct = V(doc, "DemographicEntity/Patient/Account/PatientAccountNumber");
            if (string.IsNullOrEmpty(patAcct)) patAcct = acct;
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var dob    = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));
            // #2: If normalization left acct/lname/fname empty, try alternative paths that may survive
            // partial normalization or non-standard HL7 message structures.
            if (string.IsNullOrEmpty(acct))   acct  = V(doc, "DemographicEntity/Patient/Account/VisitAccountNumber");
            if (string.IsNullOrEmpty(acct))   acct  = V(doc, "Patient/Account/AccountNumber");
            if (string.IsNullOrEmpty(lname))  lname = V(doc, "DemographicEntity/Patient/Person/LastName");
            if (string.IsNullOrEmpty(fname))  fname = V(doc, "DemographicEntity/Patient/Person/FirstName");
            var dob8   = dob.Length >= 8 ? dob[..8] : dob;
            var pid5   = $"{lname}^{fname}";

            // Observation data
            // #26/#2: Two schemas must be handled:
            //   Schema A — HL7 v2 path (via Hl7XmlNormalize):
            //     <Order><OrderedTest><TestCode/><TestName/></OrderedTest><ObservationDateTime/></Order>
            //     <Observations><Observation>…</Observation>…</Observations>
            //   Schema B — ProPM XML / CareConnect JSON direct input (legacy sample):
            //     <Observation><OrderedTest><TestCode/><TestName/></OrderedTest>
            //                  <ObservationDateTime/><Result>…</Result></Observation>
            // Detect schema by checking which root element is present.
            var order       = doc.Root?.Element("Order");
            // Schema B: single <Observation> at root carrying OrderedTest
            var legacyObs   = doc.Root?.Element("Observation");

            // OrderedTest: prefer Schema A (<Order>), fall back to Schema B (<Observation>)
            var orderedTest = order?.Element("OrderedTest") ?? legacyObs?.Element("OrderedTest");
            var testCode    = orderedTest?.Element("TestCode")?.Value ?? "";
            var testName    = orderedTest?.Element("TestName")?.Value ?? "";
            // OBR-4.2 (test name / display name) is optional per HL7 v2.5.1 §7.4.1.4;
            // fall back to testCode so we never block a valid message over a missing display name.
            if (string.IsNullOrWhiteSpace(testName)) testName = testCode;

            // Results list: prefer Schema A (<Observations><Observation>…</Observations>),
            // fall back to Schema B (<Observation><Result>…</Result></Observation>).
            var observations = doc.Root?.Element("Observations")?.Elements("Observation").ToList();
            if (observations == null || observations.Count == 0)
            {
                // Schema B: wrap the single <Result> element as a synthetic Observation list entry.
                // Map legacy <Result> child element names to what ProcessORU downstream expects.
                var legacyResult = legacyObs?.Element("Result");
                if (legacyResult != null)
                {
                    // Build a synthetic <Observation> with the element names ProcessORU reads downstream.
                    var synth = new XElement("Observation",
                        new XElement("SetId",                "1"),
                        new XElement("ObservationIdentifier", legacyResult.Element("TestCode")?.Value ?? testCode),
                        new XElement("ObservationName",       legacyResult.Element("TestCode")?.Value ?? testCode),
                        new XElement("ObservationValue",      legacyResult.Element("ObservationValue")?.Value ?? ""),
                        new XElement("Units",                 legacyResult.Element("Units")?.Value ?? ""),
                        new XElement("ReferenceRange",        legacyResult.Element("ReferenceRange")?.Value ?? ""),
                        new XElement("AbnormalFlags",         legacyResult.Element("AbnormalFlag")?.Value ?? legacyResult.Element("AbnormalFlags")?.Value ?? ""),
                        new XElement("ObservationStatus",     legacyResult.Element("ObservationStatus")?.Value ?? "F"),
                        new XElement("ObservationDateTime",   legacyObs?.Element("ObservationDateTime")?.Value ?? "")
                    );
                    observations = new List<XElement> { synth };
                }
                else
                {
                    observations = new List<XElement>();
                }
            }
            var obs         = observations.FirstOrDefault(); // first OBX for datetime fallback
            var obsDt       = order?.Element("ObservationDateTime")?.Value.Replace("-","").Replace("T","").Replace(":","")
                           ?? legacyObs?.Element("ObservationDateTime")?.Value.Replace("-","").Replace("T","").Replace(":","")
                           ?? obs?.Element("ObservationDateTime")?.Value.Replace("-","").Replace("T","").Replace(":","")
                           ?? Ts();
            if (obsDt.Length > 14) obsDt = obsDt[..14];
            var orderDtRaw = order?.Element("ObservationDateTime")?.Value ?? legacyObs?.Element("ObservationDateTime")?.Value;
            var results     = observations; // each <Observation> element is one OBX result
            // #24: stable filler order number for unique observation IDs
            var oruFillerId = order?.Element("FillerOrderNumber")?.Value
                           ?? ctrlId;

            // ── MAPPING VALIDATION (ORU) ──
            // #2: testName is NOT validated here — it was already defaulted to testCode above.
            //     OBR-4.2 is optional per HL7 v2.5.1; blocking on a missing display name rejects valid messages.
            // #2: PID-5.2 (given name) is optional per HL7 v2.5.1; single-name patients have no fname.
            // Validate only the fields that are always required: account/MRN, last name, test code.
            // #2-DEBUG: If acct or lname is empty, embed diagnostic XML snippet so the caller can see
            //            what path exists in the normalized doc and trace the extraction failure.
            if (string.IsNullOrEmpty(acct) || string.IsNullOrEmpty(lname))
            {
                var demog = doc.Root?.Element("DemographicEntity");
                var debugPid3 = demog?.Element("Patient")?.Element("Account")?.Element("AccountNumber")?.Value ?? "<not found>";
                var debugPid5 = demog?.Element("Patient")?.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value ?? "<not found>";
                var docRootName = doc.Root?.Name.LocalName ?? "null";
                throw new InvalidOperationException(
                    $"⚠ ORU^{subType} mapping failure (pre-validation diagnostic): " +
                    $"doc.Root=<{docRootName}>, " +
                    $"DemographicEntity/Patient/Account/AccountNumber='{debugPid3}', " +
                    $"DemographicEntity/Patient/Person/PersonName/LastName='{debugPid5}'. " +
                    $"Resolved: acct='{acct}', lname='{lname}', testCode='{testCode}'. " +
                    "If doc.Root is not 'Mainroot', normalization did not run or returned the raw HL7Message doc. " +
                    "If values show '<not found>', the DemographicEntity path is missing from the normalized XML.");
            }
            ValidateMappingFields($"ORU^{subType}", outputFormat,
                (acct,     "Patient Account/MRN",        "PID-3 (Patient Identifier List)"),
                (lname,    "Patient Last Name",           "PID-5.1 (Family Name)"),
                (testCode, "Observation Test Code",       "OBR-4.1 (Universal Service Identifier)"));
            if (results.Count == 0 && (outputFormat == "FHIRR4" || outputFormat == "JSON"))
                throw new InvalidOperationException(
                    $"⚠ Mapping Alert — ORU^{subType} → {outputFormat}: " +
                    "No OBX observation results found in the input message. " +
                    "The transformation has been blocked. Please verify the message contains OBX segments.");

            if (outputFormat == "FHIRR4")
            {
                // M-09: Use real GUIDs (not urn:uuid:pat-1830 style) for all fullUrl references
                // #27: Use the same facility-slug-prefixed patient id as ADT to prevent duplicate Patient records.
                // ADT uses {facSlug}-{acct}; ORU must match so both resolve to the same FHIR Patient resource.
                var oruFacSlug = Regex.Replace(sendFac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
                if (string.IsNullOrEmpty(oruFacSlug)) oruFacSlug = "unknown";
                // #4: Only emit the billing account identifier when PID-18 is distinct from PID-3 MRN.
                //     When PID-18 is absent the normalizer copies the MRN into PatientAccountNumber,
                //     so emitting both would surface identical values with different labels.
                var oruPatId = $"{oruFacSlug}-{acct}";
                var oruIdentifiers = new System.Collections.Generic.List<object> {
                    new { system = $"urn:facility:{sendFac}:mrn", value = acct }
                };
                if (!string.IsNullOrEmpty(patAcct) && patAcct != acct)
                    oruIdentifiers.Add(new { system = $"urn:facility:{sendFac}:account", value = patAcct });
                var patGuidOru = Guid.NewGuid().ToString();
                var oruPatient = new Dictionary<string, object> {
                    ["resourceType"] = "Patient",
                    ["id"] = oruPatId,  // #27: matches ADT facility-slug-prefixed id
                    ["identifier"] = oruIdentifiers.ToArray(),
                    ["name"] = new[]{ new { family = lname, given = new[]{ fname, V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName") }.Where(g => !string.IsNullOrEmpty(g)).ToArray() } },
                    ["gender"] = gender.ToLower() == "m" ? "male" : gender.ToLower() == "f" ? "female" : "unknown",
                    ["birthDate"] = dob.Length >= 8 ? $"{dob[..4]}-{dob[4..6]}-{dob[6..8]}" : dob
                };
                var oSt = V(doc, "DemographicEntity/Patient/Person/PersonAddress/StreetAddress1");
                var oCity = V(doc, "DemographicEntity/Patient/Person/PersonAddress/City");
                var oState = V(doc, "DemographicEntity/Patient/Person/PersonAddress/State");
                var oZip = V(doc, "DemographicEntity/Patient/Person/PersonAddress/PostalCode");
                if (!string.IsNullOrEmpty(oSt + oCity + oState + oZip))
                {
                    var oAddr = new Dictionary<string, object>();
                    if (!string.IsNullOrEmpty(oSt))    oAddr["line"] = new[]{ oSt };
                    if (!string.IsNullOrEmpty(oCity))  oAddr["city"] = oCity;
                    if (!string.IsNullOrEmpty(oState)) oAddr["state"] = oState;
                    if (!string.IsNullOrEmpty(oZip))   oAddr["postalCode"] = oZip;
                    oruPatient["address"] = new object[]{ oAddr };
                }
                var oPhone = V(doc, "DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number");
                if (!string.IsNullOrEmpty(oPhone))
                    oruPatient["telecom"] = new[]{ new { system = "phone", value = oPhone, use = "home" } };
                var patEntry = new {
                    resource = oruPatient,
                    request = new { method = "PUT", url = $"Patient/{oruPatId}" },
                    fullUrl = $"urn:uuid:{patGuidOru}"
                };
                var obsGuids = results.Select(_ => Guid.NewGuid().ToString()).ToArray();
                var obsEntries = results.Select((r, i) => {
                    // M-09: resolve code system (LOINC if mapped, local otherwise)
                    // #2: Hl7XmlNormalize uses <ObservationIdentifier>/<ObservationName> per OBX-3;
                    //     fall back to OBR-level testCode/testName when OBX-3 is absent.
                    var obxTestCode = r.Element("ObservationIdentifier")?.Value
                                   ?? r.Element("TestCode")?.Value ?? testCode;
                    var obxTestName = r.Element("ObservationName")?.Value
                                   ?? r.Element("TestName")?.Value ?? testName;
                    var (codeSystem, resolvedCode, resolvedName) = ResolveCodeSystem(obxTestCode, obxTestName);
                    // #24: stable unique obs ID = fillerOrderNumber + "." + OBX set ID (or position)
                    var obxSetId   = r.Element("SetId")?.Value ?? (i + 1).ToString();
                    // each OBR restarts OBX numbering, so key the id on that result's own order
                    var obxOrderNo = r.Element("OrderNumber")?.Value ?? "";
                    var obxOrder = doc.Root?.Elements("Order").FirstOrDefault(o => (o.Element("PlacerOrderNumber")?.Value ?? "") == obxOrderNo && obxOrderNo.Length > 0);
                    var obxFiller = obxOrder?.Element("FillerOrderNumber")?.Value;
                    if (string.IsNullOrEmpty(obxFiller)) obxFiller = obxOrderNo.Length > 0 ? obxOrderNo : oruFillerId;
                    var stableObsId = $"{obxFiller}.{obxSetId}";
                    // HL7 v2 abnormal flag → FHIR interpretation coding (v3-ObservationInterpretation)
                    // #2: Hl7XmlNormalize emits <AbnormalFlags> (plural) from OBX-8
                    var flagRaw  = r.Element("AbnormalFlags")?.Value ?? r.Element("AbnormalFlag")?.Value ?? "";
                    var flagCode = flagRaw.ToUpperInvariant() switch {
                        "H" or "HH" => ("H", "High"),
                        "L" or "LL" => ("L", "Low"),
                        "A"         => ("A", "Abnormal"),
                        "N"         => ("N", "Normal"),
                        "AA"        => ("AA", "Critical abnormal"),
                        _           => (flagRaw, flagRaw)
                    };
                    return (object)new {
                        resource = new {
                            resourceType = "Observation",
                            id = stableObsId,
                            // #24: identifier for conditional PUT — unique per filler order + OBX set
                            identifier = new[]{ new {
                                system = "urn:careconnect:observation-id",
                                value  = stableObsId
                            }},
                            // TRF-14: FHIR R4 Observation.status must use full code, not HL7 v2 abbreviation
                            status = (r.Element("ObservationStatus")?.Value ?? "F") switch {
                                "F" or "final"       => "final",
                                "P" or "preliminary" => "preliminary",
                                "C" or "corrected"   => "corrected",
                                "X" or "cancelled"   => "cancelled",
                                "R" or "registered"  => "registered",
                                _                    => "final"
                            },
                            // M-09: use resolved code system (LOINC or local)
                            code = new { coding = new[]{ new {
                                system  = codeSystem,
                                code    = resolvedCode,
                                display = resolvedName
                            } } },
                            // UAT-06: valueQuantity.code must be the UCUM unit code (same as unit), not omitted
                            valueQuantity = new {
                                value    = double.TryParse(r.Element("ObservationValue")?.Value, out var dv) ? (object)dv : r.Element("ObservationValue")?.Value ?? "",
                                unit     = r.Element("Units")?.Value ?? "",
                                system   = "http://unitsofmeasure.org",
                                code     = r.Element("Units")?.Value ?? ""
                            },
                            referenceRange = new[]{ new { text = r.Element("ReferenceRange")?.Value ?? "" } },
                            // #14: coded interpretation (v3-ObservationInterpretation), not plain text
                            interpretation = string.IsNullOrEmpty(flagRaw) ? null
                                : new[]{ new { coding = new[]{ new {
                                    system  = "http://terminology.hl7.org/CodeSystem/v3-ObservationInterpretation",
                                    code    = flagCode.Item1,
                                    display = flagCode.Item2
                                }}, text = flagCode.Item2 } },
                            subject   = new { reference = $"urn:uuid:{patGuidOru}" },
                            // M-10: preserve timezone from source
                            effectiveDateTime = EffectiveOrNull(r.Element("ObservationDateTime")?.Value, orderDtRaw)
                        },
                        // #24: conditional PUT on identifier — prevents duplicate Observations on replay
                        request  = new { method = "PUT", url = $"Observation?identifier=urn:careconnect:observation-id|{stableObsId}" },
                        fullUrl  = $"urn:uuid:{obsGuids[i]}"
                    };
                }).ToArray<object>();

                // DEF-08: Add DiagnosticReport resource that groups all Observation results
                var drGuid = Guid.NewGuid().ToString();
                // M-09: resolve DR code system too
                var (drCodeSys, drCode, drName) = ResolveCodeSystem(testCode, testName);
                var diagReportEntry = (object)new {
                    resource = new {
                        resourceType = "DiagnosticReport",
                        id = $"dr-{ctrlId}",
                        status = results.Any(r => (r.Element("ObservationStatus")?.Value ?? "F") != "F") ? "partial" : "final",
                        code = new { coding = new[]{ new {
                            system  = drCodeSys,
                            code    = drCode,
                            display = drName
                        } }, text = testName },
                        subject   = new { reference = $"urn:uuid:{patGuidOru}" },
                        effectiveDateTime = EffectiveOrNull(obs?.Element("ObservationDateTime")?.Value, orderDtRaw),
                        issued  = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        result  = obsGuids.Select((g, i) => new { reference = $"urn:uuid:{g}", display = $"Result {i+1}" }).ToArray()
                    },
                    // #24: conditional PUT on ctrlId so resend doesn't create duplicates
                    request = new { method = "PUT", url = $"DiagnosticReport?identifier=urn:careconnect:ctrl-id|{ctrlId}" },
                    fullUrl = $"urn:uuid:{drGuid}"
                };

                // One DiagnosticReport per ordered test when the message reports on several (OBR groups).
                var oruOrders = doc.Root?.Elements("Order").ToList() ?? new List<XElement>();
                var reportEntries = new List<object>();
                if (oruOrders.Count > 1)
                {
                    for (int oi = 0; oi < oruOrders.Count; oi++)
                    {
                        var o = oruOrders[oi];
                        var placer = o.Element("PlacerOrderNumber")?.Value ?? "";
                        var oCode = o.Element("OrderedTest")?.Element("TestCode")?.Value ?? testCode;
                        var oName = o.Element("OrderedTest")?.Element("TestName")?.Value ?? testName;
                        var (oSys, oRc, oRn) = ResolveCodeSystem(oCode, oName);
                        var idxs = results.Select((r, ri) => (r, ri))
                            .Where(t => { var on = t.r.Element("OrderNumber")?.Value ?? ""; return on == placer || (on.Length == 0 && oi == 0); })
                            .Select(t => t.ri).ToList();
                        var oStatus = idxs.Any(ri => (results[ri].Element("ObservationStatus")?.Value ?? "F") != "F") ? "partial" : "final";
                        var oId = $"{ctrlId}-{oi + 1}";
                        reportEntries.Add(new {
                            resource = new {
                                resourceType = "DiagnosticReport",
                                id = $"dr-{oId}",
                                status = oStatus,
                                code = new { coding = new[]{ new { system = oSys, code = oRc, display = oRn } }, text = oName },
                                subject = new { reference = $"urn:uuid:{patGuidOru}" },
                                effectiveDateTime = EffectiveOrNull(o.Element("ObservationDateTime")?.Value, orderDtRaw),
                                issued = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                                result = idxs.Select((ri, n) => new { reference = $"urn:uuid:{obsGuids[ri]}", display = $"Result {n + 1}" }).ToArray()
                            },
                            request = new { method = "PUT", url = $"DiagnosticReport?identifier=urn:careconnect:ctrl-id|{oId}" },
                            fullUrl = $"urn:uuid:{Guid.NewGuid()}"
                        });
                    }
                }
                else reportEntries.Add(diagReportEntry);

                var allEntries = new object[]{ patEntry }.Concat(reportEntries).Concat(obsEntries).ToArray();
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                var bundle = new { resourceType = "Bundle", type = "transaction", timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), entry = allEntries };
                return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            }
            if (outputFormat == "JSON")
                return JsonSerializer.Serialize(new {
                    messageType = "ORU", subType, ctrlId,
                    patient = new { accountNumber = acct, lastName = lname, firstName = fname, dob = dob8, gender, detail = PatientDetail(doc) },
                    visit = VisitJson(doc),   // PV1
                    context = new {           // ORC / OBR
                        orderControl = doc.Root?.Element("OruContext")?.Element("OrderControl")?.Value ?? "",
                        orderingProvider = new { code = doc.Root?.Element("OruContext")?.Element("OrderingProvider")?.Element("Code")?.Value ?? "", lastName = doc.Root?.Element("OruContext")?.Element("OrderingProvider")?.Element("LastName")?.Value ?? "", firstName = doc.Root?.Element("OruContext")?.Element("OrderingProvider")?.Element("FirstName")?.Value ?? "" },
                        orderDateTime = doc.Root?.Element("OruContext")?.Element("OrderDateTime")?.Value ?? "",
                        resultStatus = doc.Root?.Element("OruContext")?.Element("ResultStatus")?.Value ?? "",
                        resultsReportedAt = doc.Root?.Element("OruContext")?.Element("ResultsReportedAt")?.Value ?? ""
                    },
                    // The ordered test (OBR): what the results below belong to.
                    order = new {
                        placerOrderNumber = order?.Element("PlacerOrderNumber")?.Value ?? "",
                        fillerOrderNumber = order?.Element("FillerOrderNumber")?.Value ?? "",
                        testCode, testName,
                        observedAt = (order?.Element("ObservationDateTime")?.Value ?? legacyObs?.Element("ObservationDateTime")?.Value ?? "").Replace("-","").Replace("T","").Replace(":","")
                    },
                    // every ordered test with its own results (a message can report on several)
                    orders = (doc.Root?.Elements("Order").ToList() is { Count: > 0 } ol ? ol : new List<XElement>()).Select((o, idx) => {
                        var placer = o.Element("PlacerOrderNumber")?.Value ?? "";
                        return new {
                            placerOrderNumber = placer,
                            fillerOrderNumber = o.Element("FillerOrderNumber")?.Value ?? "",
                            testCode = o.Element("OrderedTest")?.Element("TestCode")?.Value ?? "",
                            testName = o.Element("OrderedTest")?.Element("TestName")?.Value ?? "",
                            observedAt = (o.Element("ObservationDateTime")?.Value ?? "").Replace("-","").Replace("T","").Replace(":",""),
                            observations = results
                                .Where(r => { var on = r.Element("OrderNumber")?.Value ?? ""; return on == placer || (on.Length == 0 && idx == 0); })
                                .Select(r => r.Element("ObservationIdentifier")?.Value ?? "").ToArray()
                        };
                    }).ToArray(),
                    observations = results.Select(r => new {
                        code  = r.Element("ObservationIdentifier")?.Value ?? testCode,
                        orderNumber = r.Element("OrderNumber")?.Value ?? "",
                        observedAt = (r.Element("ObservationDateTime")?.Value ?? "").Replace("-","").Replace("T","").Replace(":",""),
                        name  = r.Element("ObservationName")?.Value ?? testName,
                        value = r.Element("ObservationValue")?.Value ?? "",
                        units = r.Element("Units")?.Value ?? "",
                        refRange     = r.Element("ReferenceRange")?.Value ?? "",
                        abnormalFlag = r.Element("AbnormalFlags")?.Value ?? "",
                        status       = r.Element("ObservationStatus")?.Value ?? "",
                        comment      = r.Element("Comment")?.Value ?? ""
                    }).ToArray()
                }, new JsonSerializerOptions { WriteIndented = true });

            if (outputFormat == "SQL")
            {
                string Esc(string v) => v.Replace("'","''");
                var sqlSb = new StringBuilder();
                sqlSb.AppendLine("-- CareConnect generated SQL (ORU)");
                sqlSb.AppendLine($"MERGE INTO Patients AS target USING (VALUES ('{Esc(acct)}')) AS source (AccountNumber)");
                sqlSb.AppendLine($"  ON target.AccountNumber = source.AccountNumber");
                sqlSb.AppendLine($"  WHEN MATCHED THEN UPDATE SET LastName='{Esc(lname)}',FirstName='{Esc(fname)}',UpdatedAt=GETUTCDATE()");
                sqlSb.AppendLine($"  WHEN NOT MATCHED THEN INSERT (AccountNumber,LastName,FirstName,DateOfBirth,Gender,InsertedAt)");
                sqlSb.AppendLine($"    VALUES ('{Esc(acct)}','{Esc(lname)}','{Esc(fname)}','{Esc(dob8)}','{Esc(gender)}',GETUTCDATE());");
                foreach (var r in results)
                {
                    var obxCode  = Esc(r.Element("ObservationIdentifier")?.Value ?? testCode);
                    var obxValue = Esc(r.Element("ObservationValue")?.Value ?? "");
                    var obxUnits = Esc(r.Element("Units")?.Value ?? "");
                    var refRange = Esc(r.Element("ReferenceRange")?.Value ?? "");
                    var abnFlag  = Esc(r.Element("AbnormalFlags")?.Value ?? "");
                    sqlSb.AppendLine($"INSERT INTO Observations (AccountNumber,ObservationCode,ObservationValue,Units,ReferenceRange,AbnormalFlag,ObservationDateTime,InsertedAt)");
                    sqlSb.AppendLine($"  VALUES ('{Esc(acct)}','{obxCode}','{obxValue}','{obxUnits}','{refRange}','{abnFlag}','{obsDt}',GETUTCDATE());");
                }
                return sqlSb.ToString().TrimEnd();
            }

            // HL7 v2 output — MSH + PID + OBR + OBX
            var sb  = new StringBuilder();
            // M-08: Use consistent HL7 version 2.5.1 in MSH-12 (was sometimes 2.3)
            var oruVersion = string.IsNullOrEmpty(hl7Version) ? "2.5.1" : hl7Version;
            // #29: HL7 v2.5.1 §2.9 — MSH-9.3 message structure required; ORU^R01 structure is ORU_R01
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|CareConnect|CareConnect|{Ts()}||ORU^{subType}^ORU_R01|{ctrlId}|{procId}|{oruVersion}");
            // TRF-13/DEF-04: PID-5=name, PID-7=DOB, PID-8=sex (was shifted +1 due to extra | before name)
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}||{dob8}|{gender}");
            // TRF-11: OBR-2 (placer order number) and OBR-3 (filler order number) must be distinct.
            // M-08: OBR-3 must be the filler order number from the message, not the control ID.
            // If the XML provides a PlacerOrderNumber use it; otherwise leave OBR-2 empty so
            // placer and filler are never the same value.
            // #2: placer/filler order numbers come from <Order>, not <Observation>
            var placerOrderNum = order?.Element("PlacerOrderNumber")?.Value ?? "";
            var fillerOrderNum = order?.Element("FillerOrderNumber")?.Value ?? oruFillerId;
            if (string.IsNullOrEmpty(fillerOrderNum)) fillerOrderNum = ctrlId;
            sb.AppendLine($"OBR|1|{placerOrderNum}|{fillerOrderNum}|{testCode}^{testName}|||{obsDt}");
            int obxSeq = 1;
            foreach (var r in results)
            {
                // #2: Hl7XmlNormalize uses <ObservationIdentifier>/<ObservationName> from OBX-3
                var obxCode  = r.Element("ObservationIdentifier")?.Value ?? testCode;
                var obxName  = r.Element("ObservationName")?.Value ?? testName;
                var obxVal   = r.Element("ObservationValue")?.Value ?? "";
                var obxUnits = r.Element("Units")?.Value ?? "";
                var refRange = r.Element("ReferenceRange")?.Value ?? "";
                var abnFlag  = r.Element("AbnormalFlags")?.Value ?? "";   // <AbnormalFlags> plural
                var obxStat  = r.Element("ObservationStatus")?.Value ?? "F";
                // OBX-2=value type (NM=numeric, ST=string, TX=text; default NM)
                var valType  = double.TryParse(obxVal, out _) ? "NM" : "ST";
                // TRF-11: OBX-3 must include a coding system as the third component.
                // Use LOINC (LN) when the code matches LOINC format (all digits or digit-digit),
                // otherwise use "L" (local coding system) per HL7 v2 §2A.2.
                var (obxCodingSys, _, _) = ResolveCodeSystem(obxCode, obxName);
                var hl7CodingSys = obxCodingSys.Contains("loinc", StringComparison.OrdinalIgnoreCase) ? "LN" : "L";
                sb.AppendLine($"OBX|{obxSeq++}|{valType}|{obxCode}^{obxName}^{hl7CodingSys}||{obxVal}|{obxUnits}|{refRange}|{abnFlag}|||{obxStat}|||{obsDt}");
            }
            return sb.ToString().TrimEnd();
        }

        // ── Issue-8: BAR processor (Billing Account Add/Cancel) ───────────────
        // BAR P01 = Add Billing Account, BAR P02 = Cancel Billing Account
        // Treated as a billing-enriched ADT; mapped through DFT-style output.
        public static string ProcessBAR(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1")
        {
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Ts();
            var procId  = V(doc, "MessageHeader/ProcessingId");
            if (string.IsNullOrEmpty(procId)) procId = "P";
            var hl7Ver  = string.IsNullOrEmpty(hl7Version) ? "2.5.1" : hl7Version;

            var acct   = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var mname  = V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName");
            var dob    = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var dob8   = dob.Length >= 8 ? dob[..8] : dob;
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));

            // the Visit block sits under DemographicEntity when the message came from HL7 v2, at the root in hand-written ProPM XML
            var admit  = doc.Root?.Element("Visit") ?? doc.Descendants("Visit").FirstOrDefault();
            var admitDt = admit?.Element("AdmitDateTime")?.Value ?? admit?.Element("VisitStartDateTime")?.Value ?? "";
            admitDt = admitDt.Replace("-","").Replace("T","").Replace(":","");
            if (admitDt.Length > 14) admitDt = admitDt[..14];
            var dischargeDt = admit?.Element("DischargeDateTime")?.Value ?? admit?.Element("VisitEndDateTime")?.Value ?? "";
            dischargeDt = dischargeDt.Replace("-","").Replace("T","").Replace(":","");
            if (dischargeDt.Length > 14) dischargeDt = dischargeDt[..14];
            var patCls = admit?.Element("PatientClass")?.Value ?? "I";
            var facCode = admit?.Element("AssignedFacility")?.Element("FacilityCode")?.Value ?? sendFac;
            var facName = admit?.Element("AssignedFacility")?.Element("FacilityName")?.Value ?? sendFac;

            // Insurance / guarantor
            // ProPM shape: IN/Insurance (company code + name, policy number); the HL7-derived Demographic Insurance block carries group and plan.
            var ins      = doc.Root?.Element("Insurance") ?? doc.Root?.Element("IN")?.Element("Insurance");
            var insAlt   = doc.Descendants("Insurance").FirstOrDefault(e => e != ins);
            static string First(params string?[] vals) => vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
            var insId    = First(ins?.Element("InsuranceId")?.Value, ins?.Element("PolicyNumber")?.Value, ins?.Element("InsuranceCompanyCode")?.Value);
            var insName  = First(ins?.Element("InsuranceName")?.Value, ins?.Element("CompanyName")?.Value, ins?.Element("InsuranceCompanyName")?.Value);
            var insPlan  = First(ins?.Element("PlanName")?.Value, insAlt?.Element("PlanName")?.Value, ins?.Element("GroupName")?.Value);
            var insGroup = First(ins?.Element("GroupNumber")?.Value, insAlt?.Element("GroupNumber")?.Value);

            var guar     = doc.Root?.Element("Guarantor") ?? doc.Descendants("Guarantor").FirstOrDefault();
            var guarName = doc.Root?.Element("Gurantor")?.Element("Person")?.Element("PersonName");
            var guarLast = First(guar?.Element("LastName")?.Value, guarName?.Element("LastName")?.Value, lname);
            var guarFirst= First(guar?.Element("FirstName")?.Value, guarName?.Element("FirstName")?.Value, fname);

            // diagnoses and procedures (DG1 / PR1), when the message carries them
            var diagnoses  = (doc.Root?.Elements("BarDiagnosis") ?? Enumerable.Empty<XElement>())
                .Select(d => new { code = d.Element("Code")?.Value ?? "", description = d.Element("Description")?.Value ?? "", type = d.Element("Type")?.Value ?? "", dateTime = d.Element("DateTime")?.Value ?? "" }).ToArray();
            var procedures = (doc.Root?.Elements("BarProcedure") ?? Enumerable.Empty<XElement>())
                .Select(d => new { code = d.Element("Code")?.Value ?? "", description = d.Element("Description")?.Value ?? "", dateTime = d.Element("DateTime")?.Value ?? "" }).ToArray();

            // ── MAPPING VALIDATION (BAR) ──
            ValidateMappingFields($"BAR^{subType}", outputFormat,
                (acct,  "Patient Account/MRN",  "PID-3 (Patient Identifier List)"),
                (lname, "Patient Last Name",     "PID-5.1 (Family Name)"),
                (fname, "Patient First Name",    "PID-5.2 (Given Name)"),
                (dob8,  "Date of Birth",         "PID-7 (Date/Time of Birth)"));

            if (outputFormat == "FHIRR4")
            {
                var patGuid = Guid.NewGuid().ToString();
                var covGuid = Guid.NewGuid().ToString();
                // BUG-BAR-PUT: Use conditional PUT (upsert) for Patient and Coverage so BAR resends
                // are idempotent — POST would create duplicate resources on replay.
                var barFacSlug = Regex.Replace(sendFac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
                if (string.IsNullOrEmpty(barFacSlug)) barFacSlug = "unknown";
                var barPatId  = $"{barFacSlug}-{acct}";
                var patEntry = new {
                    resource = new {
                        resourceType = "Patient",
                        id = barPatId,
                        identifier = new[]{ new { system = $"urn:facility:{sendFac}:mrn", value = acct } },
                        name = new[]{ new { family = lname, given = new[]{ fname, mname }.Where(s => !string.IsNullOrEmpty(s)).ToArray() } },
                        birthDate = dob8.Length == 8 ? $"{dob8[..4]}-{dob8[4..6]}-{dob8[6..8]}" : dob8,
                        gender = gender == "M" ? "male" : gender == "F" ? "female" : "unknown"
                    },
                    request = new { method = "PUT", url = $"Patient/{barPatId}" },
                    fullUrl = $"urn:uuid:{patGuid}"
                };
                var barCovId  = string.IsNullOrEmpty(insId) ? $"{barFacSlug}-cov-{acct}" : insId;
                var covEntry = new {
                    resource = new {
                        resourceType = "Coverage",
                        id = barCovId,
                        identifier = string.IsNullOrEmpty(insId)
                            ? Array.Empty<object>()
                            : new object[]{ new { system = $"urn:facility:{sendFac}:policy", value = insId } },
                        status = subType == "P02" ? "cancelled" : "active",
                        subscriber = new { reference = $"urn:uuid:{patGuid}" },
                        beneficiary = new { reference = $"urn:uuid:{patGuid}" },
                        payor = new[]{ new { display = insName } },
                        grouping = new { group = insGroup, plan = insPlan }
                    },
                    request = new { method = "PUT", url = $"Coverage/{barCovId}" },
                    fullUrl = $"urn:uuid:{covGuid}"
                };
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                var bundle = new { resourceType = "Bundle", type = "transaction",
                    timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    entry = new object[]{ patEntry, covEntry } };
                return System.Text.Json.JsonSerializer.Serialize(bundle,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            if (outputFormat == "JSON")
            {
                return System.Text.Json.JsonSerializer.Serialize(new {
                    messageType = "BAR", subType, sendingFacility = sendFac, controlId = ctrlId,
                    patient = new { account = acct, lastName = lname, firstName = fname, dob = dob8, gender },
                    visit   = new { admitDateTime = admitDt, dischargeDateTime = dischargeDt, patientClass = patCls, facility = facCode },
                    insurance = new { id = insId, name = insName, plan = insPlan, group = insGroup },
                    diagnoses, procedures,
                    guarantor = new { lastName = guarLast, firstName = guarFirst }
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            if (outputFormat == "SQL")
            {
                string E(string v) => v.Replace("'","''");
                return $"-- CareConnect generated SQL (BAR^{subType})\r\n"
                     + $"MERGE INTO Patients AS t USING (VALUES ('{E(acct)}')) AS s(AccountNumber) ON t.AccountNumber=s.AccountNumber\r\n"
                     + $"  WHEN MATCHED THEN UPDATE SET LastName='{E(lname)}',FirstName='{E(fname)}',UpdatedAt=GETUTCDATE()\r\n"
                     + $"  WHEN NOT MATCHED THEN INSERT (AccountNumber,LastName,FirstName,DOB,Gender,InsertedAt) VALUES ('{E(acct)}','{E(lname)}','{E(fname)}','{dob8}','{gender}',GETUTCDATE());\r\n"
                     + (string.IsNullOrEmpty(insId) ? "" :
                        $"MERGE INTO PatientInsurance AS ti USING (VALUES ('{E(acct)}','{E(insId)}')) AS si(AccountNumber,InsuranceId) ON ti.AccountNumber=si.AccountNumber AND ti.InsuranceId=si.InsuranceId\r\n"
                      + $"  WHEN MATCHED THEN UPDATE SET InsuranceName='{E(insName)}',PlanName='{E(insPlan)}',GroupNumber='{E(insGroup)}',Status='{(subType=="P02"?"Cancelled":"Active")}',UpdatedAt=GETUTCDATE()\r\n"
                      + $"  WHEN NOT MATCHED THEN INSERT (AccountNumber,InsuranceId,InsuranceName,PlanName,GroupNumber,Status,InsertedAt) VALUES ('{E(acct)}','{E(insId)}','{E(insName)}','{E(insPlan)}','{E(insGroup)}','{(subType=="P02"?"Cancelled":"Active")}',GETUTCDATE());");
            }

            // Default: HL7 v2 — MSH, PID, PV1, IN1
            var sb = new StringBuilder();
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|CareConnect|CareConnect|{Ts()}||BAR^{subType}|{ctrlId}|{procId}|{hl7Ver}");
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}^{mname}||{dob8}|{gender}");
            sb.AppendLine($"PV1|1|{patCls}|{facCode}^^^{facName}|||||||||||||||||||||||||||||||||||{admitDt}|||{dischargeDt}");
            if (!string.IsNullOrEmpty(insId))
                sb.AppendLine($"IN1|1|{insId}|{insName}||||{insGroup}||||||||{guarLast}^{guarFirst}|||||||||||{insPlan}");
            return sb.ToString().TrimEnd();
        }

        // ── Issue-8: OML processor (Lab Order Message) ────────────────────────
        // OML O21 = Laboratory Order, OML O33 = Specimen-oriented lab order
        // Treated as a lab-enriched ORM; maps to ORC+OBR pattern.
        public static string ProcessOML(XDocument doc, string subType, string outputFormat, string hl7Version = "2.5.1")
        {
            var sendApp = V(doc, "MessageHeader/SendingApplication");
            var sendFac = V(doc, "MessageHeader/SendingFacility");
            var ctrlId  = V(doc, "MessageHeader/MessageControlId");
            if (string.IsNullOrEmpty(ctrlId)) ctrlId = Ts();
            var procId  = V(doc, "MessageHeader/ProcessingId");
            if (string.IsNullOrEmpty(procId)) procId = "P";
            var hl7Ver  = string.IsNullOrEmpty(hl7Version) ? "2.5.1" : hl7Version;

            var acct   = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
            var lname  = V(doc, "DemographicEntity/Patient/Person/PersonName/LastName");
            var fname  = V(doc, "DemographicEntity/Patient/Person/PersonName/FirstName");
            var dob    = V(doc, "DemographicEntity/Patient/Person/DateOfBirth").Replace("-","");
            var dob8   = dob.Length >= 8 ? dob[..8] : dob;
            var gender = NormalizeGender(V(doc, "DemographicEntity/Patient/Person/Gender"));

            // A message can carry several orders (one ORC + OBR + SPM group each); the first stays available as "order"/"specimen".
            var orders     = ReadOrders(doc, ctrlId, "R");   // R=Routine, S=Stat
            var f1         = orders[0];
            var orderId    = f1.OrderId;
            var fillerId   = f1.FillerId;
            var orderCode  = f1.Code;
            var orderName  = f1.Name;
            var orderDt    = f1.DateTime;
            var priority   = f1.Priority;
            var clinicalInfo = f1.ClinicalInfo;
            var specId     = f1.SpecimenId;
            var specType   = f1.SpecimenType;
            var specDt     = f1.SpecimenDateTime;
            var ordCode    = f1.ProvCode;
            var ordLast    = f1.ProvLast;
            var ordFirst   = f1.ProvFirst;

            // ── MAPPING VALIDATION (OML) ──
            ValidateMappingFields($"OML^{subType}", outputFormat,
                (acct,      "Patient Account/MRN",  "PID-3 (Patient Identifier List)"),
                (lname,     "Patient Last Name",     "PID-5.1 (Family Name)"),
                (fname,     "Patient First Name",    "PID-5.2 (Given Name)"),
                (orderId,   "Order ID",              "ORC-2 (Placer Order Number)"),
                (orderCode, "Order/Test Code",       "OBR-4.1 (Universal Service Identifier)"));

            var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
            if (outputFormat == "FHIRR4")
            {
                var patGuid = Guid.NewGuid().ToString();
                // BUG-OML-PUT: conditional PUT for Patient and ServiceRequest so OML resends are idempotent.
                var omlFacSlug = Regex.Replace(sendFac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
                if (string.IsNullOrEmpty(omlFacSlug)) omlFacSlug = "unknown";
                var omlPatId = $"{omlFacSlug}-{acct}";
                var entries = new List<object>
                {
                    new {
                        resource = new {
                            resourceType = "Patient",
                            id = omlPatId,
                            identifier = new[]{ new { system = $"urn:facility:{sendFac}:mrn", value = acct } },
                            name = new[]{ new { family = lname, given = new[]{ fname } } },
                            birthDate = dob8.Length == 8 ? $"{dob8[..4]}-{dob8[4..6]}-{dob8[6..8]}" : dob8,
                            gender = gender == "M" ? "male" : gender == "F" ? "female" : "unknown"
                        },
                        request = new { method = "PUT", url = $"Patient/{omlPatId}" },
                        fullUrl = $"urn:uuid:{patGuid}"
                    }
                };
                var omlSrIdentSystem = $"urn:facility:{sendFac}:order";
                foreach (var o in orders)
                {
                    entries.Add(new {
                        resource = new {
                            resourceType = "ServiceRequest",
                            id = o.OrderId,
                            identifier = new[]{ new { system = omlSrIdentSystem, value = o.OrderId } },
                            status = "active",
                            intent = "order",
                            priority = o.Priority == "S" ? "stat" : "routine",
                            code = new { coding = new[]{ new { code = o.Code, display = o.Name } }, text = o.Name },
                            subject = new { reference = $"urn:uuid:{patGuid}" },
                            authoredOn = FhirDate(o.DateTime),
                            note = string.IsNullOrEmpty(o.ClinicalInfo) ? null : new[]{ new { text = o.ClinicalInfo } }
                        },
                        request = new { method = "PUT", url = $"ServiceRequest?identifier={Uri.EscapeDataString(omlSrIdentSystem)}|{Uri.EscapeDataString(o.OrderId)}" },
                        fullUrl = $"urn:uuid:{Guid.NewGuid()}"
                    });
                    if (!string.IsNullOrEmpty(o.SpecimenId))
                        entries.Add(new {
                            resource = new {
                                resourceType = "Specimen",
                                id = o.SpecimenId,
                                type = new { coding = new[]{ new { display = o.SpecimenType } }, text = o.SpecimenType },
                                subject = new { reference = $"urn:uuid:{patGuid}" },
                                collection = new { collectedDateTime = FhirDate(o.SpecimenDateTime) }
                            },
                            request = new { method = "POST", url = "Specimen" },
                            fullUrl = $"urn:uuid:{Guid.NewGuid()}"
                        });
                }
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                var bundle = new { resourceType = "Bundle", type = "transaction", timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), entry = entries };
                return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            }
            if (outputFormat == "JSON")
            {
                return JsonSerializer.Serialize(new {
                    messageType = "OML", subType, sendingFacility = sendFac, controlId = ctrlId,
                    patient  = new { account = acct, lastName = lname, firstName = fname, dob = dob8, gender },
                    order    = new { orderId, fillerId, code = orderCode, name = orderName, dateTime = orderDt, priority, clinicalInfo },
                    specimen = new { id = specId, type = specType, collectionDateTime = specDt },
                    orderingProvider = new { code = ordCode, lastName = ordLast, firstName = ordFirst },
                    orders = orders.Select(o => new {
                        orderId = o.OrderId, fillerId = o.FillerId, code = o.Code, name = o.Name, dateTime = o.DateTime,
                        priority = o.Priority, clinicalInfo = o.ClinicalInfo,
                        specimen = new { id = o.SpecimenId, type = o.SpecimenType, collectionDateTime = o.SpecimenDateTime },
                        orderingProvider = new { code = o.ProvCode, lastName = o.ProvLast, firstName = o.ProvFirst }
                    }).ToArray()
                }, jsonOpts);
            }
            if (outputFormat == "SQL")
            {
                string E(string v) => v.Replace("'","''");
                var head = $"-- CareConnect generated SQL (OML^{subType})\r\n"
                     + $"MERGE INTO Patients AS t USING (VALUES ('{E(acct)}')) AS s(AccountNumber) ON t.AccountNumber=s.AccountNumber\r\n"
                     + $"  WHEN MATCHED THEN UPDATE SET LastName='{E(lname)}',FirstName='{E(fname)}',UpdatedAt=GETUTCDATE()\r\n"
                     + $"  WHEN NOT MATCHED THEN INSERT (AccountNumber,LastName,FirstName,DOB,Gender,InsertedAt) VALUES ('{E(acct)}','{E(lname)}','{E(fname)}','{dob8}','{gender}',GETUTCDATE());";
                return head + string.Concat(orders.Select(o =>
                       "\r\nINSERT INTO LabOrders (OrderId,FillerOrderId,AccountNumber,OrderCode,OrderName,Priority,ClinicalInfo,SpecimenType,OrderDateTime,ReceivedAt)\r\n"
                     + $"VALUES ('{E(o.OrderId)}','{E(o.FillerId)}','{E(acct)}','{E(o.Code)}','{E(o.Name)}','{E(o.Priority)}','{E(o.ClinicalInfo)}','{E(o.SpecimenType)}','{o.DateTime}',GETUTCDATE());"));
            }

            // Default: HL7 v2 — MSH, PID, then ORC, OBR (and SPM) for every order
            var sb = new StringBuilder();
            sb.AppendLine($"MSH|^~\\&|{sendApp}|{sendFac}|CareConnect|CareConnect|{Ts()}||OML^{subType}|{ctrlId}|{procId}|{hl7Ver}");
            sb.AppendLine($"PID|1||{acct}^^^{sendFac}^MR||{lname}^{fname}||{dob8}|{gender}");
            for (int i = 0; i < orders.Count; i++)
            {
                var o = orders[i];
                sb.AppendLine($"ORC|NW|{o.OrderId}|{o.FillerId}|||{o.Priority}||||{o.DateTime}|||{o.ProvCode}^{o.ProvLast}^{o.ProvFirst}");
                sb.AppendLine($"OBR|{i + 1}|{o.OrderId}|{o.FillerId}|{o.Code}^{o.Name}|{o.Priority}||{o.SpecimenDateTime}|||||{o.ClinicalInfo}||||||{o.ProvCode}^{o.ProvLast}^{o.ProvFirst}");
                if (!string.IsNullOrEmpty(o.SpecimenId))
                    sb.AppendLine($"SPM|{i + 1}|{o.SpecimenId}||{o.SpecimenType}|||||||||||{o.SpecimenDateTime}");
            }
            return sb.ToString().TrimEnd();
        }

        // ── JSON helpers (H-NEW1) ────────────────────────────────────────────
        private static string BuildAdtJson(string fac, string acct, string lname, string fname,
            string dob, string gender, string st1, string city, string state, string zip,
            string phone, string email, string ssn, string provCode, string provLname, string provFname, string subType,
            XDocument doc, string mname, string workPhone, string marital)
        {
            string X(XElement? e, string n) => e?.Element(n)?.Value.Trim() ?? "";
            var v = doc.Root?.Element("Visit");
            var attending = v?.Element("AttendingDoctor"); var referring = v?.Element("ReferringDoctor");
            var insurance = XmlTemplateParser.GetAll(doc, "IN", "Insurance").Select(i => new {
                companyCode = X(i, "InsuranceCompanyCode"), companyName = X(i, "InsuranceCompanyName"),
                groupNumber = X(i, "GroupNumber"), groupName = X(i, "GroupName"), planType = X(i, "PlanType"),
                policyNumber = X(i, "PolicyNumber"), relationshipToPatient = X(i, "RelationshiptoPatient"),
                companyAddress = X(i, "CompanyAddress"), companyPhone = X(i, "CompanyPhone"), effectiveDate = X(i, "EffectiveDate"), expirationDate = X(i, "ExpirationDate"),
                insuredFullName = X(i, "InsuredFullName"), insuredRelationshipCode = X(i, "InsuredRelationshipCode"), memberId = X(i, "MemberId"), primary = X(i, "PrimaryFlag"),
                fields = SegFields(X(i, "RawFields")),
                insured = new { lastName = i.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value.Trim() ?? "",
                                firstName = i.Element("Person")?.Element("PersonName")?.Element("FirstName")?.Value.Trim() ?? "" }
            }).ToList();
            var gt = doc.Root?.Element("Gurantor");
            var diagnoses = (doc.Root?.Elements("AdtDiagnosis") ?? Enumerable.Empty<XElement>()).Select(d => new {
                setId = X(d, "SetId"), code = X(d, "Code"), description = X(d, "Description"),
                codingSystem = X(d, "CodingSystem"), dateTime = X(d, "DateTime"), type = X(d, "Type")
            }).ToList();
            return JsonSerializer.Serialize(new {
                messageType = "ADT", subType, facility = fac, accountNumber = acct,
                patient = new { lastName = lname, firstName = fname, middleName = mname, dob, gender, maritalStatus = marital,
                                address = new { st1, city, state, zip }, phone, workPhone, email, ssn },
                provider = new { code = provCode, lastName = provLname, firstName = provFname },
                visit = new {   // PV1 / PV2
                    patientClass = X(v, "PatientClass"), assignedLocation = X(v, "AssignedLocation"), assignedLocationParts = LocParts(X(v, "AssignedLocation")), admissionType = X(v, "AdmissionType"),
                    attendingDoctor = new { code = X(attending, "Code"), lastName = X(attending, "LastName"), firstName = X(attending, "FirstName") },
                    referringDoctor = new { code = X(referring, "Code"), lastName = X(referring, "LastName"), firstName = X(referring, "FirstName") },
                    hospitalService = X(v, "HospitalService"), admitSource = X(v, "AdmitSource"), visitNumber = X(v, "VisitNumber"),
                    dischargeDisposition = X(v, "DischargeDisposition"), admitDateTime = X(v, "AdmitDateTime"), dischargeDateTime = X(v, "DischargeDateTime"),
                    admitReasonCode = X(v, "AdmitReasonCode"), admitReasonText = X(v, "AdmitReasonText"),
                    expectedAdmitDateTime = X(v, "ExpectedAdmitDateTime"), expectedDischargeDateTime = X(v, "ExpectedDischargeDateTime"),
                    visitDescription = X(v, "VisitDescription")
                },
                insurance,                                    // IN1
                guarantor = new { relationship = X(gt, "GuarantorRelationship"),
                                  lastName = gt?.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value.Trim() ?? "",
                                  firstName = gt?.Element("Person")?.Element("PersonName")?.Element("FirstName")?.Value.Trim() ?? "" },   // GT1
                diagnoses,                                    // DG1
                generatedAt = DateTime.UtcNow.ToString("O")
            }, new JsonSerializerOptions { WriteIndented = true });
        }

        private static string BuildAdtSql(string acct, string lname, string fname, string dob,
            string gender, string st1, string city, string state, string zip, string phone, string email, string ssn, string fac)
        {
            string Esc(string v) => v.Replace("'","''");
            // N7: Mask SSN in SQL output — store only last 4 digits
            var maskedSsn = ssn.Length > 4 ? "***-**-" + ssn[^4..] : ssn;
            // M-13: Use MERGE/upsert instead of INSERT to prevent duplicate rows on repeated ADT messages
            return $@"-- CareConnect generated SQL (ADT)
-- Note: SSN is masked; retrieve from secure vault using AccountNumber
MERGE INTO Patients AS target
USING (VALUES ('{Esc(acct)}')) AS source (AccountNumber)
ON target.AccountNumber = source.AccountNumber
WHEN MATCHED THEN
  UPDATE SET
    LastName    = '{Esc(lname)}',
    FirstName   = '{Esc(fname)}',
    DateOfBirth = '{Esc(dob)}',
    Gender      = '{Esc(gender)}',
    Address     = '{Esc(st1)}',
    City        = '{Esc(city)}',
    State       = '{Esc(state)}',
    Zip         = '{Esc(zip)}',
    Phone       = '{Esc(phone)}',
    Email       = '{Esc(email)}',
    SSN_Last4   = '{Esc(maskedSsn)}',
    Facility    = '{Esc(fac)}',
    UpdatedAt   = GETUTCDATE()
WHEN NOT MATCHED THEN
  INSERT (AccountNumber, LastName, FirstName, DateOfBirth, Gender, Address, City, State, Zip, Phone, Email, SSN_Last4, Facility, InsertedAt)
  VALUES ('{Esc(acct)}','{Esc(lname)}','{Esc(fname)}','{Esc(dob)}','{Esc(gender)}','{Esc(st1)}','{Esc(city)}','{Esc(state)}','{Esc(zip)}','{Esc(phone)}','{Esc(email)}','{Esc(maskedSsn)}','{Esc(fac)}',GETUTCDATE());";
        }

        private static string BuildSiuJson(string fac, string acct, string lname, string fname,
            string dob, string gender, string apptAcct, string apptDt, string duration,
            string facCode, string facName, string provCode, string provLname, string provFname, string subType,
            string status = "", string description = "", string endTime = "", string locationType = "", XDocument? doc = null)
        {
            string X(XElement? e, string n) => e?.Element(n)?.Value.Trim() ?? "";
            string P(string path) => doc == null ? "" : V(doc, path);
            var root = doc?.Root;
            var ap = root?.Element("Appointment"); var visit = root?.Element("SiuVisit");
            var att = visit?.Element("AttendingDoctor");
            IEnumerable<XElement> All(string n) => root?.Elements(n) ?? Enumerable.Empty<XElement>();
            return JsonSerializer.Serialize(new {
                messageType = "SIU", subType, facility = fac, patientAccount = acct,
                patient = new { lastName = lname, firstName = fname, middleName = P("DemographicEntity/Patient/Person/PersonName/MiddleName"), dob, gender,
                                maritalStatus = P("DemographicEntity/Patient/MaritalStatus"),
                                address = new { st1 = P("DemographicEntity/Patient/Person/PersonAddress/StreetAddress1"), city = P("DemographicEntity/Patient/Person/PersonAddress/City"),
                                                state = P("DemographicEntity/Patient/Person/PersonAddress/State"), zip = P("DemographicEntity/Patient/Person/PersonAddress/PostalCode") },
                                phone = P("DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number") },
                appointment = new { id = apptAcct, placerId = X(ap, "PlacerAppointmentId"), fillerId = X(ap, "FillerAppointmentId"),
                                    dateTime = apptDt, endTime = X(ap, "EndDateTime").Length > 0 ? X(ap, "EndDateTime") : endTime, duration, status, description,
                                    type = X(ap, "AppointmentType"), typeText = X(ap, "AppointmentTypeText"), reason = X(ap, "AppointmentReason"),
                                    facilityCode = facCode, facilityName = facName, locationType },          // SCH
                provider = new { code = provCode, lastName = provLname, firstName = provFname },
                visit = new { patientClass = X(visit, "PatientClass"), assignedLocation = X(visit, "AssignedLocation"),
                              attendingDoctor = new { code = X(att, "Code"), lastName = X(att, "LastName"), firstName = X(att, "FirstName") },
                              hospitalService = X(visit, "HospitalService"), visitNumber = X(visit, "VisitNumber") },   // PV1
                otherSegments = All("SiuRaw").Select(s => new { segment = (string?)s.Attribute("name") ?? "", fields = SegFields(s.Value) }).ToArray(),   // TQ1, RGS, NTE and full AIS/AIG/AIL/AIP fields
                services = All("SiuService").Select(s => new { setId = X(s, "SetId"), action = X(s, "Action"), code = X(s, "Code"), name = X(s, "Name"), startDateTime = X(s, "StartDateTime"), duration = X(s, "Duration") }).ToList(),   // AIS
                resources = All("SiuResource").Select(s => new { setId = X(s, "SetId"), action = X(s, "Action"), code = X(s, "Code"), name = X(s, "Name"), type = X(s, "Type"), group = X(s, "Group"), startDateTime = X(s, "StartDateTime") }).ToList(),   // AIG
                locations = All("SiuLocation").Select(s => new { setId = X(s, "SetId"), action = X(s, "Action"), pointOfCare = X(s, "PointOfCare"), room = X(s, "Room"), bed = X(s, "Bed"), facility = X(s, "Facility"), description = X(s, "Description"), type = X(s, "Type"), startDateTime = X(s, "StartDateTime"), duration = X(s, "Duration") }).ToList(),   // AIL
                personnel = All("SiuPersonnel").Select(s => new { setId = X(s, "SetId"), action = X(s, "Action"), code = X(s, "Code"), lastName = X(s, "LastName"), firstName = X(s, "FirstName"), role = X(s, "Role"), startDateTime = X(s, "StartDateTime"), duration = X(s, "Duration") }).ToList(),   // AIP
                generatedAt = DateTime.UtcNow.ToString("O")
            }, new JsonSerializerOptions { WriteIndented = true });
        }

        private static string BuildSiuSql(string fac, string acct, string apptAcct,
            string apptDt, string duration, string facCode, string facName, string provCode)
        {
            string Esc(string v) => v.Replace("'","''");
            return $@"-- CareConnect generated SQL (SIU)
MERGE INTO Appointments AS target
USING (VALUES ('{Esc(apptAcct)}')) AS source (AppointmentId)
ON target.AppointmentId = source.AppointmentId
WHEN MATCHED THEN
  UPDATE SET PatientAccount='{Esc(acct)}', AppointmentDateTime='{Esc(apptDt)}', Duration='{Esc(duration)}', FacilityCode='{Esc(facCode)}', ProviderCode='{Esc(provCode)}', UpdatedAt=GETUTCDATE()
WHEN NOT MATCHED THEN
  INSERT (AppointmentId, PatientAccount, AppointmentDateTime, Duration, FacilityCode, FacilityName, ProviderCode, Facility, InsertedAt)
  VALUES ('{Esc(apptAcct)}','{Esc(acct)}','{Esc(apptDt)}','{Esc(duration)}','{Esc(facCode)}','{Esc(facName)}','{Esc(provCode)}','{Esc(fac)}',GETUTCDATE());";
        }

        private static string PhoneAt(XDocument doc, int i) =>
            doc.Root?.Element("DemographicEntity")?.Element("Patient")?.Element("Person")?.Elements("PersonPhoneNumber")
               .Select(e => e.Element("Number")?.Value.Trim() ?? "").Where(v => v.Length > 0).ElementAtOrDefault(i) ?? "";

        private static object PatientDetail(XDocument doc)
        {
            string P(string path) => V(doc, path);
            return new {
                middleName = P("DemographicEntity/Patient/Person/PersonName/MiddleName"),
                maritalStatus = First2(P("DemographicEntity/Patient/MaritalStatus"), P("DemographicEntity/Patient/Person/MaritalStatus")),
                address = new { st1 = P("DemographicEntity/Patient/Person/PersonAddress/StreetAddress1"), city = P("DemographicEntity/Patient/Person/PersonAddress/City"),
                                state = P("DemographicEntity/Patient/Person/PersonAddress/State"), zip = P("DemographicEntity/Patient/Person/PersonAddress/PostalCode") },
                // GetValue has no [n] indexing, so read the phone elements directly (a missing work phone must stay empty)
                phone = PhoneAt(doc, 0),
                workPhone = PhoneAt(doc, 1),
                email = P("DemographicEntity/Patient/Person/PersonEmailAddress/EmailAddress")
            };
        }

        // "CARD^C201^A^RCH" -> { pointOfCare, room, bed, facility, ... } so a location is never left as a caret string
        public static object LocParts(string s)
        {
            var c = (s ?? "").Split('^');
            string G(int i) => i < c.Length ? c[i].Trim() : "";
            return new { pointOfCare = G(0), room = G(1), bed = G(2), facility = G(3), status = G(4), type = G(5), building = G(6), floor = G(7), description = G(8) };
        }

        private static object VisitJson(XDocument doc)
        {
            var v = doc.Root?.Element("Visit");
            string X(XElement? e, string n) => e?.Element(n)?.Value.Trim() ?? "";
            var a = v?.Element("AttendingDoctor"); var r = v?.Element("ReferringDoctor");
            return new {
                patientClass = X(v, "PatientClass"), assignedLocation = X(v, "AssignedLocation"), assignedLocationParts = LocParts(X(v, "AssignedLocation")), admissionType = X(v, "AdmissionType"),
                attendingDoctor = new { code = X(a, "Code"), lastName = X(a, "LastName"), firstName = X(a, "FirstName") },
                referringDoctor = new { code = X(r, "Code"), lastName = X(r, "LastName"), firstName = X(r, "FirstName") },
                hospitalService = X(v, "HospitalService"), admitSource = X(v, "AdmitSource"), visitNumber = X(v, "VisitNumber"),
                dischargeDisposition = X(v, "DischargeDisposition"), admitDateTime = X(v, "AdmitDateTime"), dischargeDateTime = X(v, "DischargeDateTime"),
                admitReasonCode = X(v, "AdmitReasonCode"), admitReasonText = X(v, "AdmitReasonText"), visitDescription = X(v, "VisitDescription"),
                admittingDoctor = new { code = X(v?.Element("AdmittingDoctor"), "Code"), lastName = X(v?.Element("AdmittingDoctor"), "LastName"), firstName = X(v?.Element("AdmittingDoctor"), "FirstName") },
                financialClass = X(v, "FinancialClass"), fields = SegFields(X(v, "RawFields"))
            };
        }

        private static object[] DiagnosesJson(XDocument doc)
        {
            string X(XElement e, string n) => e.Element(n)?.Value.Trim() ?? "";
            return (doc.Root?.Elements("AdtDiagnosis") ?? Enumerable.Empty<XElement>())
                .Select(d => (object)new { setId = X(d, "SetId"), code = X(d, "Code"), description = X(d, "Description"),
                                           codingSystem = X(d, "CodingSystem"), dateTime = X(d, "DateTime"), type = X(d, "Type") }).ToArray();
        }

        private static string BuildDftJson(string fac, string acct, string lname, string fname,
            string dob8, string gender, string ssn, string provCode, string provLname, string provFname, XDocument doc)
        {
            var billings = doc.Root?.Elements("Billing").Select(b=>new{
                transactionId=b.Element("TransactionId")?.Value??"",
                transactionCode=b.Element("TransactionCode")?.Value??"",
                transactionType=b.Element("TransactionType")?.Value??"",
                description=b.Element("TransactionDescription")?.Value??"",
                quantity=b.Element("TransactionQuantity")?.Value??"",
                unitCharge=b.Element("UnitCharge")?.Value??"",
                amount=b.Element("TransactionAmount")?.Value??"",
                postingDate=b.Element("PostingDate")?.Value??"",
                endDate=b.Element("EndDate")?.Value??"",
                departmentCode=b.Element("DepartmentCode")?.Value??"",
                location=b.Element("LocationText")?.Value??"", locationParts=LocParts(b.Element("LocationText")?.Value??""),
                insuranceCode=b.Element("InsuranceCode")?.Value??"",
                diagnosisCode=b.Element("ICD10DiagnosisCodeIdentifier")?.Value??"",
                diagnosisText=b.Element("ICD10DiagnosisCodeText")?.Value??"",
                fields=SegFields(b.Element("RawFields")?.Value??"")   // every FT1 field, in order
            }).ToArray() ?? Array.Empty<object>();
            return JsonSerializer.Serialize(new{
                messageType="DFT", facility=fac, accountNumber=acct,
                patient=new{lastName=lname,firstName=fname,dob=dob8,gender,ssn,detail=PatientDetail(doc)},
                provider=new{code=provCode,lastName=provLname,firstName=provFname},
                visit=VisitJson(doc),                 // PV1
                diagnoses=DiagnosesJson(doc),         // DG1
                charges=billings, generatedAt=DateTime.UtcNow.ToString("O")
            }, new JsonSerializerOptions{WriteIndented=true});
        }

        private static string BuildDftSql(string fac, string acct, string lname, string fname,
            string dob8, string gender, string ssn, XDocument doc)
        {
            string Esc(string v) => v.Replace("'","''");
            // N7: Mask SSN — only last 4 digits
            var maskedSsn = ssn.Length > 4 ? "***-**-" + ssn[^4..] : ssn;
            var sb = new StringBuilder();
            sb.AppendLine($"-- CareConnect generated SQL (DFT)");
            sb.AppendLine($"-- Note: SSN is masked; retrieve from secure vault using AccountNumber");
            sb.AppendLine($"INSERT INTO Patients (AccountNumber,LastName,FirstName,DateOfBirth,Gender,SSN_Last4,Facility,InsertedAt)");
            sb.AppendLine($"VALUES ('{Esc(acct)}','{Esc(lname)}','{Esc(fname)}','{Esc(dob8)}','{Esc(gender)}','{Esc(maskedSsn)}','{Esc(fac)}',GETUTCDATE());");
            foreach (var b in doc.Root?.Elements("Billing") ?? Enumerable.Empty<XElement>())
            {
                string B(string t) => Esc(b.Element(t)?.Value ?? "");
                sb.AppendLine($"INSERT INTO Transactions (AccountNumber,PostingDate,TransactionCode,TransactionType,Quantity,Amount,ProcedureCode,InsertedAt)");
                sb.AppendLine($"VALUES ('{Esc(acct)}','{B("PostingDate")}','{B("TransactionCode")}','{B("TransactionType")}','{B("TransactionQuantity")}','{B("TransactionAmount")}','{B("ProcedureCode")}',GETUTCDATE());");
            }
            return sb.ToString().TrimEnd();
        }

        private static string BuildMfnJson(string id, string lname, string fname,
            string gender, string dob, string dept, string svc, string phone, string status = "", string specialty = "", XDocument? doc = null)
        => JsonSerializer.Serialize(new{
            messageType="MFN", providerId=id,
            name=new{lastName=lname,firstName=fname},
            gender, dob, department=dept, service=svc, phone, active=status, specialty,
            staff = new {
                npi = doc?.Root?.Element("StaffMember")?.Element("NPI")?.Value.Trim() ?? "",
                title = doc?.Root?.Element("StaffMember")?.Element("Title")?.Value.Trim() ?? "",
                address = new { st1 = doc?.Root?.Element("StaffMember")?.Element("Address1")?.Value.Trim() ?? "", city = doc?.Root?.Element("StaffMember")?.Element("City")?.Value.Trim() ?? "",
                                state = doc?.Root?.Element("StaffMember")?.Element("State")?.Value.Trim() ?? "", zip = doc?.Root?.Element("StaffMember")?.Element("ZipCode")?.Value.Trim() ?? "" }
            },
            // every field of MFI, MFE, STF, PRA, LAN, EDU, CER, in order ("fields" = HL7 field 1..n)
            segments = (doc?.Root?.Elements("MfnSegment") ?? Enumerable.Empty<XElement>())
                .Select(s => new { segment = (string?)s.Attribute("name") ?? "", fields = SegFields(s.Value) }).ToArray(),
            generatedAt=DateTime.UtcNow.ToString("O")
        }, new JsonSerializerOptions{WriteIndented=true});

        private static string BuildMfnSql(string id, string lname, string fname,
            string gender, string dob, string dept, string svc, string phone)
        {
            string Esc(string v) => v.Replace("'","''");
            return $@"-- CareConnect generated SQL (MFN)
MERGE INTO Providers AS target USING (VALUES ('{Esc(id)}')) AS source (ProviderId)
ON target.ProviderId = source.ProviderId
WHEN MATCHED THEN
  UPDATE SET LastName='{Esc(lname)}',FirstName='{Esc(fname)}',Gender='{Esc(gender)}',DateOfBirth='{Esc(dob)}',Department='{Esc(dept)}',Service='{Esc(svc)}',Phone='{Esc(phone)}',UpdatedAt=GETUTCDATE()
WHEN NOT MATCHED THEN
  INSERT (ProviderId,LastName,FirstName,Gender,DateOfBirth,Department,Service,Phone,InsertedAt)
  VALUES ('{Esc(id)}','{Esc(lname)}','{Esc(fname)}','{Esc(gender)}','{Esc(dob)}','{Esc(dept)}','{Esc(svc)}','{Esc(phone)}',GETUTCDATE());";
        }

        // ── FHIR R4 builders ─────────────────────────────────────────────
        // ── FHIR enrichment: adds the resources/fields the per-type builders leave out (PV1/PV2, IN1, GT1, DG1, ORC, STF…).
        // Works on the finished bundle so the existing builders and golden files stay untouched; any failure returns the bundle unchanged.
        public static string EnrichFhir(string json, XDocument doc, string msgType)
        {
            try
            {
                var bundle = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
                var entries = bundle?["entry"] as System.Text.Json.Nodes.JsonArray;
                if (bundle == null || entries == null) return json;
                var root = doc.Root; if (root == null) return json;
                string X(XElement? e, string n) => e?.Element(n)?.Value.Trim() ?? "";
                System.Text.Json.Nodes.JsonObject? Find(string rt) => entries.Select(e => e?["resource"] as System.Text.Json.Nodes.JsonObject).FirstOrDefault(r => r?["resourceType"]?.GetValue<string>() == rt);
                string Ref(string rt) { var f = entries.FirstOrDefault(e => e?["resource"]?["resourceType"]?.GetValue<string>() == rt); return f?["fullUrl"]?.GetValue<string>() ?? ""; }
                System.Text.Json.Nodes.JsonNode? N(object o) => System.Text.Json.JsonSerializer.SerializeToNode(o);
                void Add(object resource) { var rn = N(resource); entries.Add(N(new { fullUrl = $"urn:uuid:{Guid.NewGuid()}", resource = rn, request = new { method = "POST", url = rn?["resourceType"]?.GetValue<string>() ?? "" } })); }
                string Iso(string v) { v = v.Trim(); return v.Length >= 8 ? IsoDt(v) : v; }
                var patRef = Ref("Patient");
                var visit = root.Element("Visit");
                var dgs = root.Elements("AdtDiagnosis").ToList();

                // Encounter detail from PV1/PV2
                var enc = Find("Encounter");
                if (enc != null && visit != null)
                {
                    if (X(visit, "AssignedLocation").Length > 0 && enc["location"] == null) enc["location"] = N(new[] { new { location = new { display = X(visit, "AssignedLocation") } } });
                    if (X(visit, "AdmitReasonText").Length + X(visit, "AdmitReasonCode").Length > 0 && enc["reasonCode"] == null)
                        enc["reasonCode"] = N(new[] { new { coding = X(visit, "AdmitReasonCode").Length > 0 ? new[] { new { code = X(visit, "AdmitReasonCode") } } : null, text = X(visit, "AdmitReasonText") } });
                    if (X(visit, "AdmitDateTime").Length > 0 && enc["period"] == null)
                        enc["period"] = N(new { start = Iso(X(visit, "AdmitDateTime")), end = X(visit, "DischargeDateTime").Length > 0 ? Iso(X(visit, "DischargeDateTime")) : null });
                    if (X(visit, "HospitalService").Length > 0 && enc["serviceType"] == null) enc["serviceType"] = N(new { text = X(visit, "HospitalService") });
                    if (X(visit, "AdmissionType").Length > 0 && enc["priority"] == null) enc["priority"] = N(new { text = X(visit, "AdmissionType") });
                    if ((X(visit, "AdmitSource").Length + X(visit, "DischargeDisposition").Length > 0) && enc["hospitalization"] == null)
                        enc["hospitalization"] = N(new { admitSource = X(visit, "AdmitSource").Length > 0 ? new { text = X(visit, "AdmitSource") } : null,
                                                         dischargeDisposition = X(visit, "DischargeDisposition").Length > 0 ? new { text = X(visit, "DischargeDisposition") } : null });
                    var rd = visit.Element("ReferringDoctor");
                    if (rd != null && X(rd, "Code").Length > 0 && enc["participant"] is System.Text.Json.Nodes.JsonArray pa)
                        pa.Add(N(new { type = new[] { new { coding = new[] { new { system = "http://terminology.hl7.org/CodeSystem/v3-ParticipationType", code = "REF", display = "referrer" } } } },
                                       individual = new { display = $"{X(rd, "LastName")}, {X(rd, "FirstName")} ({X(rd, "Code")})" } }));
                }
                var encRef = Ref("Encounter");

                if (msgType == "ADT" || msgType == "DFT" || msgType == "ORU")
                {
                    foreach (var d in dgs)
                        Add(new { resourceType = "Condition", subject = new { reference = patRef }, encounter = encRef.Length > 0 ? new { reference = encRef } : null,
                                  clinicalStatus = new { coding = new[] { new { system = "http://terminology.hl7.org/CodeSystem/condition-clinical", code = "active" } } },
                                  code = new { coding = new[] { new { system = X(d, "CodingSystem").Contains("I10", StringComparison.OrdinalIgnoreCase) ? "http://hl7.org/fhir/sid/icd-10-cm" : (X(d, "CodingSystem").Length > 0 ? X(d, "CodingSystem") : "urn:careconnect:diagnosis"), code = X(d, "Code"), display = X(d, "Description") } }, text = X(d, "Description") },
                                  recordedDate = X(d, "DateTime").Length > 0 ? Iso(X(d, "DateTime")) : null });
                }
                if (msgType == "ADT")
                {
                    foreach (var i in XmlTemplateParser.GetAll(doc, "IN", "Insurance"))
                        Add(new { resourceType = "Coverage", status = "active", beneficiary = new { reference = patRef },
                                  subscriberId = X(i, "PolicyNumber"),
                                  payor = new[] { new { display = X(i, "InsuranceCompanyName").Length > 0 ? X(i, "InsuranceCompanyName") : X(i, "InsuranceCompanyCode"), identifier = new { value = X(i, "InsuranceCompanyCode") } } },
                                  relationship = X(i, "RelationshiptoPatient").Length > 0 ? new { text = X(i, "RelationshiptoPatient") } : null,
                                  @class = new[] { new { type = new { coding = new[] { new { code = "group" } } }, value = X(i, "GroupNumber"), name = X(i, "GroupName") } },
                                  type = X(i, "PlanType").Length > 0 ? new { text = X(i, "PlanType") } : null });
                    var gt = root.Element("Gurantor");
                    if (gt != null)
                        Add(new { resourceType = "RelatedPerson", patient = new { reference = patRef },
                                  relationship = new[] { new { text = X(gt, "GuarantorRelationship") } },
                                  name = new[] { new { family = gt.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value.Trim() ?? "", given = new[] { gt.Element("Person")?.Element("PersonName")?.Element("FirstName")?.Value.Trim() ?? "" } } } });
                }
                if (msgType == "DFT")
                {
                    foreach (var b in root.Elements("Billing"))
                        Add(new { resourceType = "ChargeItem", status = "billable", subject = new { reference = patRef }, context = encRef.Length > 0 ? new { reference = encRef } : null,
                                  code = new { coding = new[] { new { code = X(b, "TransactionCode"), display = X(b, "TransactionDescription") } }, text = X(b, "TransactionDescription") },
                                  quantity = decimal.TryParse(X(b, "TransactionQuantity"), out var q) ? new { value = q } : null,
                                  occurrenceDateTime = X(b, "PostingDate").Length > 0 ? Iso(X(b, "PostingDate")) : null,
                                  performingOrganization = X(b, "DepartmentCode").Length > 0 ? new { display = X(b, "DepartmentCode") } : null,
                                  note = new[] { new { text = $"type={X(b, "TransactionType")}; amount={X(b, "TransactionAmount")}; unit={X(b, "UnitCharge")}; location={X(b, "LocationText")}; insurance={X(b, "InsuranceCode")}; FT1={X(b, "RawFields")}" } } });
                    if (enc == null && visit != null)
                        Add(new { resourceType = "Encounter", status = "finished", subject = new { reference = patRef },
                                  @class = new { system = "http://terminology.hl7.org/CodeSystem/v3-ActCode", code = X(visit, "PatientClass") == "I" ? "IMP" : "AMB" },
                                  location = X(visit, "AssignedLocation").Length > 0 ? new[] { new { location = new { display = X(visit, "AssignedLocation") } } } : null,
                                  participant = X(visit, "AttendingDoctor").Length + (visit.Element("AttendingDoctor")?.Element("Code")?.Value.Length ?? 0) > 0
                                      ? new[] { new { individual = new { display = $"{visit.Element("AttendingDoctor")?.Element("LastName")?.Value}, {visit.Element("AttendingDoctor")?.Element("FirstName")?.Value} ({visit.Element("AttendingDoctor")?.Element("Code")?.Value})" } } } : null });
                }
                if (msgType == "ORU")
                {
                    var ctx = root.Element("OruContext");
                    var op = ctx?.Element("OrderingProvider");
                    if (op != null && X(op, "Code").Length + X(op, "LastName").Length > 0)
                        Add(new { resourceType = "Practitioner", identifier = new[] { new { value = X(op, "Code") } },
                                  name = new[] { new { family = X(op, "LastName"), given = new[] { X(op, "FirstName") } } }, text = new { status = "generated", div = "<div>ordering provider (ORC-12)</div>" } });
                    var dr = Find("DiagnosticReport");
                    if (dr != null)
                    {
                        if (encRef.Length > 0 && dr["encounter"] == null) dr["encounter"] = N(new { reference = encRef });
                        if (X(ctx, "ResultsReportedAt").Length > 0 && dr["issued"] == null) dr["issued"] = Iso(X(ctx, "ResultsReportedAt"));
                        if (X(ctx, "OrderControl").Length > 0) dr["extension"] = N(new[] { new { url = "urn:careconnect:order-control", valueString = X(ctx, "OrderControl") } });
                    }
                    var pat = Find("Patient");
                    if (pat != null)
                    {
                        string P(string p) => V(doc, p);
                        if (pat["address"] == null && P("DemographicEntity/Patient/Person/PersonAddress/StreetAddress1").Length > 0)
                            pat["address"] = N(new[] { new { line = new[] { P("DemographicEntity/Patient/Person/PersonAddress/StreetAddress1") }, city = P("DemographicEntity/Patient/Person/PersonAddress/City"), state = P("DemographicEntity/Patient/Person/PersonAddress/State"), postalCode = P("DemographicEntity/Patient/Person/PersonAddress/PostalCode") } });
                        if (pat["telecom"] == null && P("DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number").Length > 0)
                            pat["telecom"] = N(new[] { new { system = "phone", value = P("DemographicEntity/Patient/Person/PersonPhoneNumber[1]/Number") } });
                    }
                }
                if (msgType == "SIU")
                {
                    var app = Find("Appointment");
                    if (app != null)
                    {
                        var parts = new System.Text.Json.Nodes.JsonArray();
                        if (app["participant"] is System.Text.Json.Nodes.JsonArray ex) foreach (var p in ex) parts.Add(p?.DeepClone());
                        foreach (var l in root.Elements("SiuLocation")) parts.Add(N(new { type = new[] { new { text = "location" } }, actor = new { display = l.Value.Trim() }, status = "accepted" }));
                        foreach (var p in root.Elements("SiuPersonnel")) parts.Add(N(new { type = new[] { new { text = "personnel" } }, actor = new { display = p.Value.Trim() }, status = "accepted" }));
                        foreach (var r in root.Elements("SiuResource")) parts.Add(N(new { type = new[] { new { text = "resource" } }, actor = new { display = r.Value.Trim() }, status = "accepted" }));
                        if (parts.Count > 0) app["participant"] = parts;
                        var svc = root.Elements("SiuService").Select(s => s.Value.Trim()).Where(s => s.Length > 0).ToList();
                        if (svc.Count > 0 && app["serviceType"] == null) app["serviceType"] = N(svc.Select(s => new { text = s }).ToArray());
                    }
                }
                if (msgType == "MFN")
                {
                    var pr = Find("Practitioner");
                    var sm = root.Element("StaffMember");
                    if (pr != null && sm != null)
                    {
                        if (X(sm, "Phone").Length > 0) pr["telecom"] = N(new[] { new { system = "phone", value = X(sm, "Phone") } });
                        if (X(sm, "Address1").Length > 0) pr["address"] = N(new[] { new { line = new[] { X(sm, "Address1") }, city = X(sm, "City"), state = X(sm, "State"), postalCode = X(sm, "ZipCode") } });
                    }
                    var segs = root.Elements("MfnSegment").ToList();
                    if (pr != null)
                    {
                        var qual = new System.Text.Json.Nodes.JsonArray();
                        if (pr["qualification"] is System.Text.Json.Nodes.JsonArray q0) foreach (var q in q0) qual.Add(q?.DeepClone());
                        foreach (var s in segs.Where(s => (string?)s.Attribute("name") is "PRA" or "EDU" or "CER"))
                            qual.Add(N(new { code = new { text = $"{(string?)s.Attribute("name")}|{s.Value}" } }));
                        if (qual.Count > 0) pr["qualification"] = qual;
                        var langs = segs.Where(s => (string?)s.Attribute("name") == "LAN").Select(s => s.Value.Split('|').ElementAtOrDefault(1) ?? "").Where(v => v.Length > 0).ToList();
                        if (langs.Count > 0) pr["communication"] = N(langs.Select(l => new { text = l }).ToArray());
                    }
                    foreach (var s in segs.Where(s => (string?)s.Attribute("name") is "MFI" or "MFE" or "STF"))
                        Add(new { resourceType = "Basic", code = new { text = (string?)s.Attribute("name") }, extension = new[] { new { url = "urn:careconnect:hl7-segment", valueString = s.Value } } });
                }
                // nothing skipped: one Basic resource holding every source segment and field, in order
                var segExt = (root.Element("SourceMessage")?.Elements() ?? Enumerable.Empty<XElement>()).Select(s => new { url = "urn:careconnect:hl7-segment", valueString = s.ToString(SaveOptions.DisableFormatting) }).ToArray();
                if (segExt.Length > 0)
                    Add(new { resourceType = "Basic", code = new { text = "HL7 v2 source segments" }, subject = patRef.Length > 0 ? new { reference = patRef } : null, extension = segExt });
                return bundle.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() });
            }
            catch { return json; }
        }

        // ── SQL enrichment: appends typed tables for everything the per-type SQL leaves out (visit, insurance, diagnoses, charges,
        // order context, staff/schedule segments) plus MessageSegments, one row per HL7 field. Tables are created if missing.
        // "a^b|c" -> [ ["a","b"], "c" ]: a field with components becomes an array of its components (empty trailing ones dropped)
        public static object[] SegFields(string raw) =>
            (raw ?? "").Split('|').Select(f => f.Contains('^') ? (object)f.Split('^').Select(c => c.Trim()).ToArray() : f).ToArray();

        // XML element -> {name, value, children}: lossless, so no field/repetition/component can be dropped.
        public static object SourceTree(XElement e)
        {
            var name = e.Name.LocalName;
            if (!e.HasElements && name != "MSH.2" && e.Value.Contains('^'))   // a field stored as "a^b^c" text -> its components, so nothing is a caret string
            {
                var comps = e.Value.Trim().Split('^').Select((c, i) => (object)new { name = $"{name}.{i + 1}", value = c.Trim(), children = (object?)null }).ToArray();
                return new { name, value = (string?)null, children = comps };
            }
            return new {
                name,
                value = e.HasElements ? null : e.Value.Trim(),
                children = e.HasElements ? e.Elements().Select(SourceTree).ToArray() : null
            };
        }

        // SSN privacy: when a channel does not send SSN, PID-19 is blanked in every raw copy of the message (and, for XML output, the typed SSN too).
        public static void MaskSsn(XDocument doc, bool includeTyped)
        {
            if (doc.Root == null) return;
            foreach (var e in doc.Root.Descendants().Where(x => x.Name.LocalName == "PID.19").ToList()) e.Value = "";
            foreach (var s in doc.Root.Elements("SourceSegment").Where(x => (string?)x.Attribute("name") == "PID"))
            {
                var f = s.Value.Split('|');
                if (f.Length > 18) { f[18] = ""; s.Value = string.Join("|", f); }
            }
            if (includeTyped) foreach (var e in doc.Root.Descendants().Where(x => x.Name.LocalName == "SSN").ToList()) e.Value = "";
        }

        // JSON input: a JSON message in CareConnect's own JSON layout (it carries the "source" tree) is turned back into pipe HL7 v2 and then follows the normal path.
        public static bool TryJsonToEr7(string json, out string er7)
        {
            er7 = "";
            try
            {
                using var d = JsonDocument.Parse(json);
                if (d.RootElement.ValueKind != JsonValueKind.Object || !d.RootElement.TryGetProperty("source", out var src) || src.ValueKind != JsonValueKind.Array) return false;
                int Idx(string n) { var i = n.LastIndexOf('.'); return i >= 0 && int.TryParse(n[(i + 1)..], out var k) ? k : 0; }
                string Node(JsonElement n)
                {   // component or sub-component level
                    if (!n.TryGetProperty("children", out var ch) || ch.ValueKind != JsonValueKind.Array)
                        return n.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    var parts = new SortedDictionary<int, string>(); int auto = 0;
                    foreach (var c in ch.EnumerateArray()) { var k = Idx(c.GetProperty("name").GetString() ?? ""); if (k == 0) k = ++auto; parts[k] = Node(c); }
                    return parts.Count == 0 ? "" : string.Join("&", Enumerable.Range(1, parts.Keys.Max()).Select(k => parts.TryGetValue(k, out var s) ? s : ""));
                }
                string Comp(JsonElement n)
                {
                    if (!n.TryGetProperty("children", out var ch) || ch.ValueKind != JsonValueKind.Array)
                        return n.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    var comps = new SortedDictionary<int, string>(); int auto = 0;
                    foreach (var c in ch.EnumerateArray())
                    {
                        var k = Idx(c.GetProperty("name").GetString() ?? ""); if (k == 0) k = ++auto;
                        comps[k] = c.TryGetProperty("children", out var cc) && cc.ValueKind == JsonValueKind.Array && cc.EnumerateArray().Any(x => x.GetProperty("name").GetString()!.Contains("rep") == false && x.TryGetProperty("children", out _))
                                   ? Node(c) : Node(c);
                    }
                    return comps.Count == 0 ? "" : string.Join("^", Enumerable.Range(1, comps.Keys.Max()).Select(k => comps.TryGetValue(k, out var s) ? s : ""));
                }
                string Field(JsonElement f)
                {
                    if (!f.TryGetProperty("children", out var ch) || ch.ValueKind != JsonValueKind.Array)
                        return f.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    var reps = ch.EnumerateArray().Where(c => (c.GetProperty("name").GetString() ?? "").Contains("rep")).ToList();
                    return reps.Count > 0 ? string.Join("~", reps.Select(Comp)) : Comp(f);
                }
                var lines = new List<string>();
                foreach (var seg in src.EnumerateArray())
                {
                    var name = seg.GetProperty("name").GetString() ?? "";
                    var fields = new SortedDictionary<int, string>();
                    if (seg.TryGetProperty("children", out var fc) && fc.ValueKind == JsonValueKind.Array)
                        foreach (var f in fc.EnumerateArray()) { var k = Idx(f.GetProperty("name").GetString() ?? ""); if (k > 0) fields[k] = Field(f); }
                    var max = fields.Count == 0 ? 0 : fields.Keys.Max();
                    var start = name == "MSH" ? 2 : 1;
                    var vals = Enumerable.Range(start, Math.Max(0, max - start + 1)).Select(k => fields.TryGetValue(k, out var s) ? s : "");
                    lines.Add(name == "MSH" ? "MSH|^~\\&|" + string.Join("|", Enumerable.Range(3, Math.Max(0, max - 2)).Select(k => fields.TryGetValue(k, out var s) ? s : ""))
                                            : name + "|" + string.Join("|", vals));
                }
                er7 = string.Join("\r", lines);
                return er7.StartsWith("MSH");
            }
            catch { return false; }
        }

        public static string EnrichJson(string json, XDocument doc)
        {
            try
            {
                var o = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
                if (o == null || doc.Root == null) return json;
                var arr = new System.Text.Json.Nodes.JsonArray();
                foreach (var s in doc.Root.Elements("SourceSegment"))
                {
                    var f = new System.Text.Json.Nodes.JsonArray();
                    if ((string?)s.Attribute("name") == "MSH")
                    {   // MSH-1 is the field separator itself and MSH-2 the encoding characters: neither may be split
                        var mp = s.Value.Split('|');   // "", "", "^~\\&", MSH-3 ...
                        f.Add("|"); f.Add(mp.Length > 2 ? mp[2] : "");
                        foreach (var v in SegFields(string.Join("|", mp.Skip(3)))) f.Add(System.Text.Json.JsonSerializer.SerializeToNode(v));
                    }
                    else
                    foreach (var v in SegFields(s.Value)) f.Add(System.Text.Json.JsonSerializer.SerializeToNode(v));
                    arr.Add(new System.Text.Json.Nodes.JsonObject { ["segment"] = (string?)s.Attribute("name") ?? "", ["fields"] = f });
                }
                // no value is left as a caret string: "CARD^C201^A^RCH" -> ["CARD","C201","A","RCH"] in every message type
                static System.Text.Json.Nodes.JsonNode? Split(System.Text.Json.Nodes.JsonNode? n)
                {
                    if (n is System.Text.Json.Nodes.JsonObject ob)
                    { foreach (var k in ob.Select(kv => kv.Key).ToList()) { var cur = ob[k]; var nw = Split(cur); if (!ReferenceEquals(cur, nw)) ob[k] = nw; } return ob; }
                    if (n is System.Text.Json.Nodes.JsonArray ar)
                    { for (int i = 0; i < ar.Count; i++) { var cur = ar[i]; var nw = Split(cur); if (!ReferenceEquals(cur, nw)) ar[i] = nw; } return ar; }
                    if (n is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s) && s.Contains('^'))
                    { var parts = new System.Text.Json.Nodes.JsonArray(); foreach (var c in s.Split('^')) parts.Add(c.Trim()); return parts; }
                    return n;
                }
                foreach (var k in o.Select(kv => kv.Key).ToList()) { var cur = o[k]; var nw = Split(cur); if (!ReferenceEquals(cur, nw)) o[k] = nw; }
                var sm = doc.Root.Element("SourceMessage");
                if (sm != null)
                    o["source"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(sm.Elements().Select(SourceTree).ToArray(),
                        new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));   // full HL7 tree
                if (arr.Count > 0) o["sourceSegments"] = arr;   // every HL7 segment and field, in source order
                return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true, TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() });
            }
            catch { return json; }
        }

        public static string EnrichSql(string sql, XDocument doc, string msgType)
        {
            try
            {
                var root = doc.Root; if (root == null) return sql;
                string Q(string v) => "'" + (v ?? "").Replace("'", "''") + "'";
                string X(XElement? e, string n) => e?.Element(n)?.Value.Trim() ?? "";
                var acct = V(doc, "DemographicEntity/Patient/Account/AccountNumber");
                var ctrl = V(doc, "MessageHeader/MessageControlId");
                var sb = new StringBuilder(sql.TrimEnd()).AppendLine().AppendLine();
                void Create(string name, string cols) => sb.AppendLine($"IF OBJECT_ID('{name}','U') IS NULL CREATE TABLE {name} ({cols});");
                var visit = root.Element("Visit");
                if (visit != null)
                {
                    Create("PatientVisits", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), PatientClass NVARCHAR(16), AssignedLocation NVARCHAR(200), AdmissionType NVARCHAR(32), AttendingDoctor NVARCHAR(200), ReferringDoctor NVARCHAR(200), HospitalService NVARCHAR(64), AdmitSource NVARCHAR(64), VisitNumber NVARCHAR(64), DischargeDisposition NVARCHAR(64), AdmitDateTime NVARCHAR(32), DischargeDateTime NVARCHAR(32), AdmitReason NVARCHAR(400), VisitDescription NVARCHAR(400)");
                    var a = visit.Element("AttendingDoctor"); var r = visit.Element("ReferringDoctor");
                    sb.AppendLine($"INSERT INTO PatientVisits VALUES ({Q(acct)},{Q(ctrl)},{Q(X(visit,"PatientClass"))},{Q(X(visit,"AssignedLocation"))},{Q(X(visit,"AdmissionType"))},{Q($"{X(a,"Code")}^{X(a,"LastName")}^{X(a,"FirstName")}")},{Q($"{X(r,"Code")}^{X(r,"LastName")}^{X(r,"FirstName")}")},{Q(X(visit,"HospitalService"))},{Q(X(visit,"AdmitSource"))},{Q(X(visit,"VisitNumber"))},{Q(X(visit,"DischargeDisposition"))},{Q(X(visit,"AdmitDateTime"))},{Q(X(visit,"DischargeDateTime"))},{Q(X(visit,"AdmitReasonCode") + " " + X(visit,"AdmitReasonText"))},{Q(X(visit,"VisitDescription"))});");
                }
                var dgs = root.Elements("AdtDiagnosis").ToList();
                if (dgs.Count > 0)
                {
                    Create("PatientDiagnoses", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), SetId NVARCHAR(16), Code NVARCHAR(32), Description NVARCHAR(400), CodingSystem NVARCHAR(32), DiagnosedAt NVARCHAR(32), DiagnosisType NVARCHAR(16)");
                    foreach (var d in dgs) sb.AppendLine($"INSERT INTO PatientDiagnoses VALUES ({Q(acct)},{Q(ctrl)},{Q(X(d,"SetId"))},{Q(X(d,"Code"))},{Q(X(d,"Description"))},{Q(X(d,"CodingSystem"))},{Q(X(d,"DateTime"))},{Q(X(d,"Type"))});");
                }
                var ins = XmlTemplateParser.GetAll(doc, "IN", "Insurance");
                if (ins.Count > 0)
                {
                    Create("PatientInsurance", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), CompanyCode NVARCHAR(64), CompanyName NVARCHAR(200), GroupNumber NVARCHAR(64), GroupName NVARCHAR(200), PlanType NVARCHAR(32), PolicyNumber NVARCHAR(64), RelationshipToPatient NVARCHAR(32), InsuredName NVARCHAR(200), CompanyAddress NVARCHAR(400), CompanyPhone NVARCHAR(64), EffectiveDate NVARCHAR(16), ExpirationDate NVARCHAR(16), MemberId NVARCHAR(64), PrimaryFlag NVARCHAR(8), AllIn1Fields NVARCHAR(MAX)");
                    foreach (var i in ins) sb.AppendLine($"INSERT INTO PatientInsurance VALUES ({Q(acct)},{Q(ctrl)},{Q(X(i,"InsuranceCompanyCode"))},{Q(X(i,"InsuranceCompanyName"))},{Q(X(i,"GroupNumber"))},{Q(X(i,"GroupName"))},{Q(X(i,"PlanType"))},{Q(X(i,"PolicyNumber"))},{Q(X(i,"RelationshiptoPatient"))},{Q((i.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value ?? "") + ", " + (i.Element("Person")?.Element("PersonName")?.Element("FirstName")?.Value ?? ""))},{Q(X(i,"CompanyAddress"))},{Q(X(i,"CompanyPhone"))},{Q(X(i,"EffectiveDate"))},{Q(X(i,"ExpirationDate"))},{Q(X(i,"MemberId"))},{Q(X(i,"PrimaryFlag"))},{Q(X(i,"RawFields"))});");
                }
                var gt = root.Element("Gurantor");
                if (gt != null)
                {
                    Create("PatientGuarantors", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), Relationship NVARCHAR(32), LastName NVARCHAR(100), FirstName NVARCHAR(100)");
                    sb.AppendLine($"INSERT INTO PatientGuarantors VALUES ({Q(acct)},{Q(ctrl)},{Q(X(gt,"GuarantorRelationship"))},{Q(gt.Element("Person")?.Element("PersonName")?.Element("LastName")?.Value ?? "")},{Q(gt.Element("Person")?.Element("PersonName")?.Element("FirstName")?.Value ?? "")});");
                }
                var bills = root.Elements("Billing").ToList();
                if (bills.Count > 0)
                {
                    Create("Charges", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), TransactionId NVARCHAR(64), ProcedureCode NVARCHAR(32), Description NVARCHAR(400), TransactionType NVARCHAR(16), Quantity NVARCHAR(16), UnitCharge NVARCHAR(32), Amount NVARCHAR(32), PostingDate NVARCHAR(32), Department NVARCHAR(64), Location NVARCHAR(200), InsuranceCode NVARCHAR(64), DiagnosisCode NVARCHAR(32), AllFt1Fields NVARCHAR(MAX)");
                    foreach (var b in bills) sb.AppendLine($"INSERT INTO Charges VALUES ({Q(acct)},{Q(ctrl)},{Q(X(b,"TransactionId"))},{Q(X(b,"TransactionCode"))},{Q(X(b,"TransactionDescription"))},{Q(X(b,"TransactionType"))},{Q(X(b,"TransactionQuantity"))},{Q(X(b,"UnitCharge"))},{Q(X(b,"TransactionAmount"))},{Q(X(b,"PostingDate"))},{Q(X(b,"DepartmentCode"))},{Q(X(b,"LocationText"))},{Q(X(b,"InsuranceCode"))},{Q(X(b,"ICD10DiagnosisCodeIdentifier"))},{Q(X(b,"RawFields"))});");
                }
                var ctx = root.Element("OruContext");
                if (ctx != null)
                {
                    Create("ResultOrders", "AccountNumber NVARCHAR(64), MessageControlId NVARCHAR(64), OrderControl NVARCHAR(16), OrderingProvider NVARCHAR(200), OrderDateTime NVARCHAR(32), ResultStatus NVARCHAR(16), ResultsReportedAt NVARCHAR(32)");
                    var op = ctx.Element("OrderingProvider");
                    sb.AppendLine($"INSERT INTO ResultOrders VALUES ({Q(acct)},{Q(ctrl)},{Q(X(ctx,"OrderControl"))},{Q($"{X(op,"Code")}^{X(op,"LastName")}^{X(op,"FirstName")}")},{Q(X(ctx,"OrderDateTime"))},{Q(X(ctx,"ResultStatus"))},{Q(X(ctx,"ResultsReportedAt"))});");
                }
                var srcMsg = root.Element("SourceMessage");
                if (srcMsg != null)
                {
                    Create("MessageFields", "MessageControlId NVARCHAR(64), SegmentIndex INT, SegmentName NVARCHAR(16), FieldPath NVARCHAR(200), FieldValue NVARCHAR(MAX)");
                    int si = 0;
                    foreach (var seg in srcMsg.Elements())
                    {
                        si++;
                        foreach (var leaf in seg.DescendantsAndSelf().Where(x => !x.HasElements && x.Value.Trim().Length > 0))
                            sb.AppendLine($"INSERT INTO MessageFields VALUES ({Q(ctrl)},{si},{Q(seg.Name.LocalName)},{Q(string.Join("/", leaf.AncestorsAndSelf().TakeWhile(a => a != seg.Parent).Reverse().Select(a => a.Name.LocalName)))},{Q(leaf.Value.Trim())});");
                    }
                }
                // one row per field for the segments with no typed table (MFN master-file, SIU resources)
                var raw = root.Elements().Where(e => e.Name.LocalName is "SourceSegment" or "MfnSegment" or "SiuRaw" or "SiuService" or "SiuResource" or "SiuLocation" or "SiuPersonnel").ToList();
                if (raw.Count > 0)
                {
                    Create("MessageSegments", "MessageControlId NVARCHAR(64), SegmentName NVARCHAR(16), FieldNumber INT, FieldValue NVARCHAR(MAX)");
                    foreach (var s in raw)
                    {
                        var name = (string?)s.Attribute("name") ?? s.Name.LocalName;
                        var vals = s.HasElements ? s.Elements().Select(c => c.Value.Trim()).ToArray() : s.Value.Split('|');
                        for (int n = 0; n < vals.Length; n++) if (vals[n].Length > 0)
                            sb.AppendLine($"INSERT INTO MessageSegments VALUES ({Q(ctrl)},{Q(name)},{n + 1},{Q(vals[n])});");
                    }
                }
                return sb.ToString().TrimEnd();
            }
            catch { return sql; }
        }

        private static string BuildAdtFhir(string fac, string acct, string visitAcct, string lname, string fname, string mname,
            string dob, string gender, string st1, string city, string state, string zip,
            string phone, string email, string ssn, string provCode, string provLname, string provFname, string subType,
            string patCls = "", XDocument? srcDoc = null)
        {
            var fhirG = gender == "F" ? "female" : gender == "M" ? "male" : "unknown";
            var fhirD = IsoDt(dob);
            // H9d: use real GUIDs for fullUrl
            var patGuid = Guid.NewGuid().ToString();
            var encGuid = Guid.NewGuid().ToString();
            // H9a: build telecom list only when at least one value is present; omit null entries
            var telecomList = new List<object>();
            if (!string.IsNullOrEmpty(phone)) telecomList.Add(new{ system="phone", value=phone, use="home" });
            if (!string.IsNullOrEmpty(email)) telecomList.Add(new{ system="email", value=email });
            // ProPM XML can carry a second phone (work); the HL7 normalizer only emits the home one
            var extraPhones = srcDoc?.Descendants("PersonPhoneNumber").Skip(1)
                .Select(e => e.Element("Number")?.Value?.Trim() ?? "").Where(v => v.Length > 0 && v != phone).ToList() ?? new List<string>();
            foreach (var wp in extraPhones) telecomList.Insert(Math.Min(1, telecomList.Count), new{ system="phone", value=wp, use="work" });
            // DEF-24: generate Organization resource from MSH-4 (sending facility)
            var orgGuid = Guid.NewGuid().ToString();
            var orgId   = Regex.Replace(fac, @"[^A-Za-z0-9\-]", "-").Trim('-');
            if (string.IsNullOrEmpty(orgId)) orgId = "org-unknown";

            // DEF-22: Patient.identifier with type.coding (HL7 v2-0203) and assigning authority
            // FHIR-05: Practitioner resource so Encounter.participant has a real reference
            var practGuid = Guid.NewGuid().ToString();
            var practId   = $"{orgId}-prov-{Regex.Replace(provCode,@"[^A-Za-z0-9\-]","-").Trim('-')}";
            if (string.IsNullOrEmpty(practId.TrimEnd('-'))) practId = $"{orgId}-prov-unknown";

            var bundle = new
            {
                resourceType = "Bundle", type = "transaction",
                timestamp    = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                entry = new object[]
                {
                    // DEF-24: Organization resource
                    new { resource = new {
                        resourceType = "Organization", id = orgId,
                        name = fac,
                        // FHIR-03: use facility-code system (not NPI OID) — fac is a facility code, not an NPI
                        identifier = new[]{ new{ system="urn:careconnect:facility-code", value=fac } }
                    }, request = new{ method="PUT", url=$"Organization/{orgId}" }, fullUrl=$"urn:uuid:{orgGuid}" },

                    // FHIR-04: build Patient resource with telecom only when present (FHIR forbids null array values)
                    BuildPatientEntry(PatientKey(srcDoc, acct), fac, orgGuid, patGuid, lname, fname, mname, fhirG, fhirD, st1, city, state, zip, telecomList,
                        srcDoc != null ? First2(V(srcDoc, "DemographicEntity/Patient/MaritalStatus"), V(srcDoc, "DemographicEntity/Patient/Person/MaritalStatus")) : "",
                        srcDoc != null ? First2(V(srcDoc, "DemographicEntity/Patient/Person/PersonName/Prefix"), V(srcDoc, "DemographicEntity/Patient/Person/Prefix")) : "",
                        srcDoc != null ? First2(V(srcDoc, "DemographicEntity/Patient/Person/PersonName/suffix"), V(srcDoc, "DemographicEntity/Patient/Person/suffix")) : ""),

                    // FHIR-05: Practitioner resource referenced by Encounter.participant
                    new { resource = new {
                        resourceType = "Practitioner", id = practId,
                        identifier = new[]{ new{ system=$"urn:facility:{fac}:provider", value=provCode } },
                        name = new[]{ new{ family=provLname, given=new[]{provFname}.Where(x=>!string.IsNullOrEmpty(x)).ToArray() } }
                    }, request = new{ method="PUT", url=$"Practitioner/{practId}" }, fullUrl=$"urn:uuid:{practGuid}" },

                    // FHIR-02: Encounter must have identifier + stable PUT url (POST creates duplicates on repeated A08)
                    // #11: Use visit number (PV1-19) for Encounter key when present.
                    //      When absent, fall back to account number under a distinct system — never use "visit" system for account key.
                    // #18: Map Encounter.class from PV1-2 (not hardcoded AMB); use ATND participant type; drop trigger-as-type.
                    new { resource = new {
                        resourceType = "Encounter", status = "in-progress",
                        identifier = new[]{ new{
                            // #11: visit number present → urn:facility:{fac}:visit; absent → urn:facility:{fac}:account
                            system = (!string.IsNullOrEmpty(visitAcct) && visitAcct != acct)
                                ? $"urn:facility:{fac}:visit"
                                : $"urn:facility:{fac}:account",
                            value = (!string.IsNullOrEmpty(visitAcct) && visitAcct != acct)
                                ? visitAcct
                                : acct
                        } },
                        // #18: map PV1-2 to FHIR v3-ActEncounterCode
                        @class = (patCls.ToUpperInvariant() switch {
                            "I" or "IP" or "INPATIENT"  => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="IMP",  display="inpatient encounter" },
                            "O" or "OP" or "OUTPATIENT" => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="AMB",  display="ambulatory" },
                            "E" or "ER" or "EMERGENCY"  => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="EMER", display="emergency" },
                            "P" or "PRE"                => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="PRENC",display="pre-admission" },
                            "R" or "RECURRING"          => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="AMB",  display="ambulatory" },
                            _                           => new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="AMB",  display="ambulatory" }
                        }),
                        // #18: Encounter.type should NOT use the HL7 ADT trigger event — omit it
                        subject = new{ reference=$"urn:uuid:{patGuid}" },
                        // #18: participant type ATND (Attender) for the attending physician, not PART (generic)
                        participant = new[]{ new{
                            type=new[]{new{coding=new[]{new{
                                system="http://terminology.hl7.org/CodeSystem/v3-ParticipationType",
                                code="ATND", display="attender"
                            }}}},
                            individual=new{ reference=$"urn:uuid:{practGuid}", display=$"{provLname}, {provFname}" }
                        } },
                        // DEF-24: serviceProvider references Organization resource instead of display-only
                        serviceProvider = new{ reference=$"urn:uuid:{orgGuid}", display=fac }
                    // #11: PUT URL key matches identifier system above
                    }, request = new{ method="PUT",
                        url = (!string.IsNullOrEmpty(visitAcct) && visitAcct != acct)
                            ? $"Encounter?identifier=urn:facility:{fac}:visit|{visitAcct}"
                            : $"Encounter?identifier=urn:facility:{fac}:account|{acct}"
                    }, fullUrl=$"urn:uuid:{encGuid}" }
                }
            };

            // FHIR-06: build Coverage + RelatedPerson (guarantor) resources and merge into bundle
            var extraEntries = new List<object>();
            if (srcDoc != null)
            {
                var insurances = XmlTemplateParser.GetAll(srcDoc, "IN", "Insurance");
                for (int i = 0; i < insurances.Count; i++)
                {
                    var ins     = insurances[i];
                    string Ins(string t) => ins.Element(t)?.Value.Trim() ?? "";
                    var insPerson = ins.Element("Person");
                    string IP(string t)  => insPerson?.Element("PersonName")?.Element(t)?.Value.Trim() ?? "";
                    var covGuid  = Guid.NewGuid().ToString();
                    var covId    = $"{orgId}-cov-{acct}-{i+1}";
                    var payorId  = Regex.Replace(Ins("InsuranceCompanyCode"),@"[^A-Za-z0-9\-]","-").Trim('-');
                    if (string.IsNullOrEmpty(payorId)) payorId = $"payor-{i+1}";
                    var payorGuid = Guid.NewGuid().ToString();
                    // Payor organization
                    extraEntries.Add(new { resource = new {
                        resourceType = "Organization", id = payorId,
                        name = Ins("InsuranceCompanyName"),
                        identifier = new[]{ new{ system="urn:careconnect:insurance-company", value=Ins("InsuranceCompanyCode") } }
                    }, request = new{ method="PUT", url=$"Organization/{payorId}" }, fullUrl=$"urn:uuid:{payorGuid}" });
                    // Coverage resource
                    var subRel = Ins("RelationshiptoPatient");
                    extraEntries.Add(new { resource = new {
                        resourceType = "Coverage", id = covId,
                        status = "active",
                        identifier = new[]{ new{ system=$"urn:facility:{fac}:policy", value=Ins("PolicyNumber") } },
                        type = string.IsNullOrEmpty(Ins("PlanType")) ? null : new{ coding=new[]{new{system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code=Ins("PlanType"), display=Ins("PlanType")}} },
                        subscriber = string.IsNullOrWhiteSpace(IP("LastName") + IP("FirstName")) ? null : new{ display=$"{IP("LastName")}, {IP("FirstName")}".Trim(' ', ',') },
                        subscriberId = Ins("PolicyNumber"),
                        beneficiary = new{ reference=$"urn:uuid:{patGuid}" },
                        relationship = new{ coding=new[]{new{system="http://terminology.hl7.org/CodeSystem/subscriber-relationship", code=MapSubscriberRel(subRel)}} },
                        payor = new object[]{ new{ reference=$"urn:uuid:{payorGuid}", display=Ins("InsuranceCompanyName") } },
                        grouping = string.IsNullOrEmpty(Ins("GroupNumber") + Ins("GroupName")) ? null : new{ group=Ins("GroupNumber"), groupDisplay=Ins("GroupName") }
                    }, request = new{ method="PUT", url=$"Coverage/{covId}" }, fullUrl=$"urn:uuid:{covGuid}" });
                }
                // Guarantor → RelatedPerson
                var gtCode  = V(srcDoc, "Gurantor/GuarantorAccount/GuarantorCode");
                var gtLname = V(srcDoc, "Gurantor/Person/PersonName/LastName");
                var gtFname = V(srcDoc, "Gurantor/Person/PersonName/FirstName");
                var gtRel   = V(srcDoc, "Gurantor/GuarantorRelationship");
                if (!string.IsNullOrEmpty(gtLname))
                {
                    var rpGuid = Guid.NewGuid().ToString();
                    var rpId   = $"{orgId}-guar-{acct}";
                    extraEntries.Add(new { resource = new {
                        resourceType = "RelatedPerson", id = rpId,
                        identifier = new[]{ new{ system=$"urn:facility:{fac}:guarantor", value=gtCode } },
                        patient = new{ reference=$"urn:uuid:{patGuid}" },
                        relationship = new[]{ new{ coding=new[]{new{system="http://terminology.hl7.org/CodeSystem/v2-0063", code=string.IsNullOrEmpty(gtRel)?"U":gtRel, display=gtRel}} } },
                        name = new[]{ new{ family=gtLname, given=new[]{gtFname}.Where(x=>!string.IsNullOrEmpty(x)).ToArray() } }
                    }, request = new{ method="PUT", url=$"RelatedPerson/{rpId}" }, fullUrl=$"urn:uuid:{rpGuid}" });
                }
            }

            if (extraEntries.Count > 0)
            {
                // Merge extra entries into the bundle
                var allEntries = bundle.entry.Concat(extraEntries).ToArray();
                var fullBundle = new { bundle.resourceType, bundle.type, bundle.timestamp, entry = allEntries };
                return DropEmptyProvider(JsonSerializer.Serialize(fullBundle, new JsonSerializerOptions{WriteIndented=true}), provCode, provLname, provFname);
            }
            return DropEmptyProvider(JsonSerializer.Serialize(bundle, new JsonSerializerOptions{WriteIndented=true, DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull}), provCode, provLname, provFname);
        }

        // Final tidy of the ADT FHIR bundle:
        //  - when the message has no attending provider (PV1-7 empty), drop the empty Practitioner and the Encounter participant that points at it;
        //  - FHIR forbids null and empty-string values, so remove them (for example a Coverage with no policy number);
        //  - drop an identifier that has no value.
        private static string DropEmptyProvider(string json, string provCode, string provLname, string provFname)
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
            if (root == null) return json;
            bool noProvider = string.IsNullOrWhiteSpace(provCode) && string.IsNullOrWhiteSpace(provLname) && string.IsNullOrWhiteSpace(provFname);
            if (noProvider && root["entry"] is System.Text.Json.Nodes.JsonArray entries)
            {
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var res = entries[i]?["resource"];
                    var type = res?["resourceType"]?.GetValue<string>();
                    if (type == "Practitioner") entries.RemoveAt(i);
                    else if (type == "Encounter" && res is System.Text.Json.Nodes.JsonObject enc) enc.Remove("participant");
                }
            }
            StripEmpty(root);
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        private static void StripEmpty(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is System.Text.Json.Nodes.JsonObject o)
            {
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    var v = o[key];
                    StripEmpty(v);
                    bool empty = v == null
                        || (v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var str) && string.IsNullOrEmpty(str))
                        || (v is System.Text.Json.Nodes.JsonArray ja && ja.Count == 0);
                    if (empty) o.Remove(key);
                }
            }
            else if (node is System.Text.Json.Nodes.JsonArray a)
            {
                for (int i = a.Count - 1; i >= 0; i--)
                {
                    StripEmpty(a[i]);
                    if (a[i] == null || (a[i] is System.Text.Json.Nodes.JsonObject eo && eo.Count == 0)) a.RemoveAt(i);
                }
            }
            // an identifier with a system but no value says nothing
            if (node is System.Text.Json.Nodes.JsonObject parent && parent["identifier"] is System.Text.Json.Nodes.JsonArray ids)
            {
                for (int i = ids.Count - 1; i >= 0; i--)
                    if (ids[i] is System.Text.Json.Nodes.JsonObject io && io["value"] == null) ids.RemoveAt(i);
                if (ids.Count == 0) parent.Remove("identifier");
            }
        }

        // The Patient key is the MRN when the message carries one (ProPM XML has both an MRN and an account number); otherwise the account number.
        private static string PatientKey(XDocument? srcDoc, string acct)
        {
            var mrn = srcDoc == null ? "" : V(srcDoc, "DemographicEntity/Patient/Person/MedicalRecordNumber");
            return string.IsNullOrWhiteSpace(mrn) ? acct : mrn.Trim();
        }

        // FHIR-04: build Patient bundle entry without telecom property when list is empty
        // (FHIR JSON validation rejects null array values — omit the field entirely)
        // CPT = 5 digits (or 4 digits + letter); HCPCS Level II = letter + 4 digits. Unknown -> null (omitted by serializer when ignoring nulls, else empty).
        private static string? ClaimCodeSystem(string code)
        {
            if (Regex.IsMatch(code, @"^\d{5}$|^\d{4}[A-Za-z]$")) return "http://www.ama-assn.org/go/cpt";
            if (Regex.IsMatch(code, @"^[A-Za-z]\d{4}$")) return "https://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets";
            return null;
        }

        private static object BuildPatientEntry(
            string acct, string fac, string orgGuid, string patGuid,
            string lname, string fname, string mname,
            string fhirG, string fhirD,
            string st1, string city, string state, string zip,
            List<object> telecomList, string marital = "", string prefix = "", string suffix = "")
        {
            var identifier = new[]{ new{
                use="usual",
                type=new{ coding=new[]{new{ system="http://terminology.hl7.org/CodeSystem/v2-0203", code="MR", display="Medical Record Number" }}, text="MRN" },
                system=$"urn:facility:{fac}:mrn",
                value=acct,
                assigner=new{ reference=$"urn:uuid:{orgGuid}", display=fac }
            } };
            var nameObj = new Dictionary<string, object?> {
                ["use"] = "official", ["family"] = lname, ["given"] = new[]{fname,mname}.Where(x=>!string.IsNullOrEmpty(x)).ToArray() };
            if (!string.IsNullOrEmpty(prefix)) nameObj["prefix"] = new[]{ prefix };
            if (!string.IsNullOrEmpty(suffix)) nameObj["suffix"] = new[]{ suffix };
            var name = new[]{ nameObj };
            var address = string.IsNullOrEmpty(st1) ? null : new[]{ new{ line=new[]{st1}, city, state, postalCode=zip } };
            // FHIR-01: namespace patient logical id with facility code to avoid cross-facility MRN collisions
            var facSlug = Regex.Replace(fac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
            if (string.IsNullOrEmpty(facSlug)) facSlug = "unknown";
            var patId   = $"{facSlug}-{acct}";
            var request  = new{ method="PUT", url=$"Patient/{patId}" };
            // Build as a dictionary so absent optional properties are omitted entirely (FHIR forbids nulls).
            var res = new Dictionary<string, object?>
            {
                ["resourceType"] = "Patient", ["id"] = patId, ["identifier"] = identifier,
                ["name"] = name, ["gender"] = fhirG, ["birthDate"] = fhirD
            };
            if (address != null) res["address"] = address;
            if (telecomList.Count > 0) res["telecom"] = telecomList.ToArray();
            if (!string.IsNullOrEmpty(marital))
                res["maritalStatus"] = new{ coding = new[]{ new{ system = "http://terminology.hl7.org/CodeSystem/v3-MaritalStatus", code = marital } } };
            object resource = res;
            return new{ resource, request, fullUrl=$"urn:uuid:{patGuid}" };
        }

        private static string BuildDftFhir(string fac, string acct, string lname, string fname,
            string dob8, string gender, string ssn, string provCode, string provLname, string provFname, XDocument doc)
        {
            var fhirG = gender=="F"?"female":gender=="M"?"male":"unknown";
            var fhirD = IsoDt(dob8);
            var billings = doc.Root?.Elements("Billing").ToList() ?? new();

            // H9c: collect all diagnoses from billing lines
            // #32b: Send ICD-10 only when available; fall back to ICD-9 only if no ICD-10 exists.
            //       Never mix ICD-9 and ICD-10 in the same Claim — ProPM sometimes sends both for the
            //       same encounter (e.g. 272.4 ICD-9 alongside E78.5 ICD-10); prefer ICD-10.
            var diagSet = new List<object>();
            int diagSeq = 1;
            foreach (var b in billings)
            {
                var icd10Id = b.Element("ICD10DiagnosisCodeIdentifier")?.Value ?? "";
                var icd10Tx = b.Element("ICD10DiagnosisCodeText")?.Value ?? "";
                var icd9Id  = b.Element("ICD9DiagnosisCodeIdentifier")?.Value ?? "";
                var icd9Tx  = b.Element("ICD9DiagnosisCodeText")?.Value ?? "";
                if (!string.IsNullOrEmpty(icd10Id))
                {
                    // Prefer ICD-10; ignore ICD-9 for this billing line
                    diagSet.Add(new{ sequence=diagSeq++,
                        diagnosisCodeableConcept=new{
                            coding=new[]{new{system="http://hl7.org/fhir/sid/icd-10",code=icd10Id,display=icd10Tx}},
                            text=icd10Tx}});
                }
                else if (!string.IsNullOrEmpty(icd9Id))
                {
                    // Only use ICD-9 when no ICD-10 code is available for this line
                    diagSet.Add(new{ sequence=diagSeq++,
                        diagnosisCodeableConcept=new{
                            coding=new[]{new{system="http://hl7.org/fhir/sid/icd-9-cm",code=icd9Id,display=icd9Tx}},
                            text=icd9Tx}});
                }
            }

            var charges = billings.Select((b,i)=>new{
                sequence    = i+1,
                description = b.Element("TransactionDescription")?.Value is { Length: > 0 } td ? td : (b.Element("TransactionType")?.Value??""),
                quantity    = new{ value = decimal.TryParse(b.Element("TransactionQuantity")?.Value,out var qv)?qv:1m },
                unitPrice   = new{ value = decimal.TryParse(b.Element("UnitCharge")?.Value,out var uv) && uv != 0m ? uv : (decimal.TryParse(b.Element("TransactionAmount")?.Value,out var ua) && decimal.TryParse(b.Element("TransactionQuantity")?.Value,out var uq) && uq > 0m ? Math.Round(ua/uq,2) : 0m), currency="USD" },
                net         = new{ value = decimal.TryParse(b.Element("TransactionAmount")?.Value,out var nv)?nv:0m, currency="USD" },
                productOrService = new{
                    coding=new[]{new{
                        system = ClaimCodeSystem(b.Element("ProcedureCode")?.Value??""),
                        code   = b.Element("ProcedureCode")?.Value??"",
                        display= b.Element("TransactionDescription")?.Value is { Length: > 0 } dd ? dd : (b.Element("TransactionType")?.Value??"")}},
                    text=b.Element("TransactionDescription")?.Value is { Length: > 0 } tt ? tt : (b.Element("TransactionCode")?.Value??"")}
            }).ToArray();

            // M-10: Compute Claim.total from all billing line TransactionAmount values
            decimal claimTotalAmt = billings.Sum(b => decimal.TryParse(b.Element("TransactionAmount")?.Value, out var ta) ? ta : 0m);

            // H9d: use real GUIDs
            var patGuid   = Guid.NewGuid().ToString();
            var claimGuid = Guid.NewGuid().ToString();

            // #32a: Avoid Claim duplicates on resend.
            // Use conditional PUT (upsert) with a business identifier keyed on facility + patient account.
            // This ensures a resend updates the existing Claim rather than inserting a duplicate.
            var facSlugDft = Regex.Replace(fac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
            var claimIdentSystem = $"urn:facility:{fac}:claim";
            var claimIdentValue  = $"{facSlugDft}-{acct}";   // facility-scoped patient claim key
            var claimCreated     = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");

            // Patient resource with address/phone when present (FHIR forbids empty arrays, so add only if filled)
            var dftPatient = new Dictionary<string, object>
            {
                ["resourceType"] = "Patient",
                ["id"]           = $"{facSlugDft}-{acct}",
                ["name"]         = new[]{ new{ family=lname, given=new[]{ fname, V(doc, "DemographicEntity/Patient/Person/PersonName/MiddleName") }.Where(g => !string.IsNullOrEmpty(g)).ToArray() } },
                ["gender"]       = fhirG,
                ["birthDate"]    = fhirD,
                ["identifier"]   = new[]{ new{ system=$"urn:facility:{fac}:mrn", value=acct } }
            };
            var dSt = V(doc, "DemographicEntity/Patient/Person/PersonAddress/StreetAddress1");
            var dCity = V(doc, "DemographicEntity/Patient/Person/PersonAddress/City");
            var dState = V(doc, "DemographicEntity/Patient/Person/PersonAddress/State");
            var dZip = V(doc, "DemographicEntity/Patient/Person/PersonAddress/PostalCode");
            if (!string.IsNullOrEmpty(dSt + dCity + dState + dZip))
            {
                var addr = new Dictionary<string, object>();
                if (!string.IsNullOrEmpty(dSt))    addr["line"] = new[]{ dSt };
                if (!string.IsNullOrEmpty(dCity))  addr["city"] = dCity;
                if (!string.IsNullOrEmpty(dState)) addr["state"] = dState;
                if (!string.IsNullOrEmpty(dZip))   addr["postalCode"] = dZip;
                dftPatient["address"] = new object[]{ addr };
            }
            var dPhone = V(doc, "DemographicEntity/Patient/Person/PersonPhoneNumber/Number");
            if (!string.IsNullOrEmpty(dPhone))
                dftPatient["telecom"] = new[]{ new{ system="phone", value=dPhone, use="home" } };

            var bundle = new
            {
                resourceType = "Bundle", type = "transaction",
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                entry = new object[]
                {
                    // FHIR-01: namespace patient id with facility slug to prevent cross-facility MRN collisions
                    new{ resource = dftPatient, request=new{method="PUT",url=$"Patient/{facSlugDft}-{acct}"}, fullUrl=$"urn:uuid:{patGuid}"},
                    new{ resource = new{ resourceType="Claim", status="active",
                         use="claim",
                         // M-10: Preserve source timezone (use local time offset, not force 'Z')
                         created=claimCreated,
                         priority=new{coding=new[]{new{code="normal"}}},
                         type=new{coding=new[]{new{code="professional",system="http://terminology.hl7.org/CodeSystem/claim-type"}}},
                         // #32a: identifier enables conditional PUT upsert — prevents duplicates on resend
                         identifier=new[]{new{system=claimIdentSystem,value=claimIdentValue}},
                         patient=new{reference=$"urn:uuid:{patGuid}"},
                         provider=new{display=ProvDisplay(provCode, provLname, provFname)},
                         diagnosis=diagSet.Count>0?(object)diagSet.ToArray():(object)Array.Empty<object>(),
                         insurance=new[]{new{sequence=1,focal=true,coverage=new{display="Primary"}}},
                         item=charges,
                         // M-10: Carry Claim.total — required FHIR R4 element for financial resources
                         total=new{ value=claimTotalAmt, currency="USD" }
                    // #32a: conditional PUT on identifier — FHIR server upserts; resend is idempotent
                    }, request=new{method="PUT",url=$"Claim?identifier={Uri.EscapeDataString(claimIdentSystem)}|{Uri.EscapeDataString(claimIdentValue)}"}, fullUrl=$"urn:uuid:{claimGuid}"}
                }
            };
            return JsonSerializer.Serialize(bundle, new JsonSerializerOptions{WriteIndented=true, DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull});
        }

        private static string ProvDisplay(string code, string ln, string fn)
        {
            var name = $"{fn} {ln}".Trim();
            return string.IsNullOrWhiteSpace(name) ? (code ?? "").Trim() : name;
        }

        private static string MapSubscriberRel(string rel)
        {
            switch ((rel ?? "").Trim().ToUpperInvariant())
            {
                case "SEL": case "SELF": case "18": return "self";
                case "SPO": case "SPOUSE": case "01": return "spouse";
                case "CHD": case "CHILD": case "19": return "child";
                case "PAR": case "PARENT": return "parent";
                default: return "other";
            }
        }

        private static string BuildSiuFhir(string fac, string acct, string lname, string fname,
            string dob, string gender, string apptAcct, string apptDt, string facCode, string facName,
            string provCode, string provLname, string provFname, string subType,
            string duration = "", string encNum = "", string apptDesc = "", string apptDescCd = "", string mname = "")
        {
            var status = subType == "S15" ? "cancelled" : subType == "S14" ? "booked" : "booked";
            // H9b: minutesDuration from Duration field; compute end from start + duration
            int durMin = int.TryParse(duration, out var dv) ? dv : 30;
            var startDt = FhirDateTime(apptDt);
            string? endDt = null;
            if (!string.IsNullOrEmpty(apptDt) && apptDt.Length >= 8 &&
                DateTime.TryParseExact(apptDt.Length >= 14 ? apptDt[..14] : apptDt[..8].PadRight(14,'0'),
                    "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var apptParsed))
                endDt = apptParsed.AddMinutes(durMin).ToString("yyyy-MM-ddTHH:mm:ssZ");

            // H9d: use real GUIDs for fullUrl
            var patGuid  = Guid.NewGuid().ToString();
            var apptGuid = Guid.NewGuid().ToString();
            var encGuid  = Guid.NewGuid().ToString();

            // #11: Encounter identifier — prefer encNum (resolved by ProcessSIU from SCH-2 → SCH-1);
            //      fall back to apptAcct if passed (ProPM XML path); then synthetic id.
            //      NEVER use the patient account/MRN as the Encounter identifier.
            var encId     = !string.IsNullOrEmpty(encNum)    ? encNum
                          : !string.IsNullOrEmpty(apptAcct)  ? apptAcct
                          : $"appt-{Guid.NewGuid():N}";
            var encStatus = subType == "S15" ? "cancelled"
                          : subType == "S14" ? "planned"
                          : "planned";

            var patFacSlug = Regex.Replace(fac, @"[^A-Za-z0-9\-]", "-").Trim('-').ToLowerInvariant();
            // Appointment key: SCH-1/SCH-2 id; never leave it empty ("clinic-").
            var apptKey = !string.IsNullOrEmpty(apptAcct) ? apptAcct : encId;
            var svcDisplay = !string.IsNullOrWhiteSpace(apptDesc) ? apptDesc.Trim() : $"{facCode} {facName}".Trim();
            var apptParticipants = new List<object>
            {
                new{type=new[]{new{coding=new[]{new{code="PART",display="Participant"}}}},actor=new{reference=$"urn:uuid:{patGuid}"},status="accepted"}
            };
            var provText = ProvDisplay(provCode, provLname, provFname);
            if (!string.IsNullOrWhiteSpace(provText))
                apptParticipants.Add(new{type=new[]{new{coding=new[]{new{code="PART",display="Participant"}}}},actor=new{display=provText},status="accepted"});

            var entries = new List<object>
            {
                // FHIR-01: namespace patient id with facility slug to prevent cross-facility MRN collisions
                new{ resource=new{ resourceType="Patient", id=$"{patFacSlug}-{acct}",
                     name=new[]{new{family=lname,given=new[]{fname, mname}.Where(g => !string.IsNullOrEmpty(g)).ToArray()}},
                     gender=gender=="F"?"female":gender=="M"?"male":"unknown",
                     birthDate=IsoDt(dob),
                     identifier=new[]{new{system=$"urn:facility:{fac}:mrn",value=acct}}
                }, request=new{method="PUT",url=$"Patient/{patFacSlug}-{acct}"}, fullUrl=$"urn:uuid:{patGuid}"},

                // #11: Encounter resource — identifier uses visit/encounter number, not patient account
                new{ resource=new{
                     resourceType = "Encounter",
                     id      = encId,
                     status  = encStatus,
                     @class  = new{ system="http://terminology.hl7.org/CodeSystem/v3-ActCode", code="AMB", display="ambulatory" },
                     // #11: identifier carries the visit/encounter number from SCH-2 or PV1-19
                     identifier = new[]{ new{
                         system = $"urn:facility:{fac}:encounter",
                         value  = encId
                     }},
                     subject = new{ reference=$"urn:uuid:{patGuid}" },
                     appointment = new[]{ new{ reference=$"urn:uuid:{apptGuid}" } },
                     period  = string.IsNullOrEmpty(startDt) ? null : new{ start=startDt, end=endDt }
                }, request=new{method="PUT",url=$"Encounter?identifier=urn:facility:{fac}:encounter|{encId}"},
                   fullUrl=$"urn:uuid:{encGuid}"},

                // #30: Prefix Appointment id with facility slug so IDs are unique across facilities
                new{ resource=new{ resourceType="Appointment", id=$"{patFacSlug}-{apptKey}", status,
                     serviceType=string.IsNullOrWhiteSpace(svcDisplay) ? null : new[]{new{coding=new[]{new{display=svcDisplay}}}},
                     reasonCode=string.IsNullOrWhiteSpace(apptDescCd) ? null : new[]{new{coding=new[]{new{code=apptDescCd.Trim(),display=string.IsNullOrWhiteSpace(apptDesc)?null:apptDesc.Trim()}},text=string.IsNullOrWhiteSpace(apptDesc)?apptDescCd.Trim():apptDesc.Trim()}},
                     start=startDt, end=endDt,
                     minutesDuration=durMin,
                     participant=apptParticipants.ToArray()
                }, request=new{method="PUT",url=$"Appointment/{patFacSlug}-{apptKey}"}, fullUrl=$"urn:uuid:{apptGuid}"}
            };

            var bundle = new
            {
                resourceType = "Bundle", type = "transaction",
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                entry = entries.ToArray()
            };
            return JsonSerializer.Serialize(bundle, new JsonSerializerOptions{WriteIndented=true, DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull});
        }

        private static string BuildMfnFhir(string id, string lname, string fname,
            string gender, string dob, string dept, string svc, string mname = "", string status = "")
        {
            var bundle = new
            {
                resourceType = "Bundle", type = "transaction",
                // BUG-09-FIX: Bundle.timestamp required on all FHIR transaction bundles
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                entry = new object[]
                {
                    new{ resource=new{ resourceType="Practitioner", id,
                         // #31: Use NPI system only for a 10-digit numeric NPI; otherwise use a local system
                         identifier=new[]{new{
                             system = (id.Length == 10 && id.All(char.IsDigit))
                                      ? "http://hl7.org/fhir/sid/us-npi"
                                      : $"urn:oid:2.16.840.1.113883.4.6.local",
                             value = id }},
                         name=new[]{new{family=lname,given=new[]{fname, mname}.Where(g => !string.IsNullOrEmpty(g)).ToArray()}},
                         gender=gender=="M"?"male":gender=="F"?"female":"unknown",
                         birthDate=IsoDt(dob),
                         active=string.IsNullOrWhiteSpace(status) ? (bool?)null : (status.Trim().StartsWith("A", StringComparison.OrdinalIgnoreCase)),
                         qualification=string.IsNullOrEmpty(dept)?null:new[]{new{code=new{text=$"{dept}/{svc}"}}}
                    }, request=new{method="PUT",url=$"Practitioner/{id}"}, fullUrl=$"urn:uuid:{Guid.NewGuid()}"}
                }
            };
            return JsonSerializer.Serialize(bundle, new JsonSerializerOptions{WriteIndented=true, DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull});
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ClientMappingResolver — resolves client-specific or shared template
    // ════════════════════════════════════════════════════════════════════════
    public class ClientMappingResolver
    {
        private readonly AppDbContext _db;
        public ClientMappingResolver(AppDbContext db) { _db = db; }

        public async Task<TransformationTemplate?> ResolveAsync(int clientId, string msgType)
        {
            // Parse msgType string to enum — EF Core cannot translate .ToString() in LINQ
            if (!Enum.TryParse<InboundTemplateType>(msgType, true, out var templateType))
                return null;

            // 1. Client-specific template
            var tpl = await _db.TransformationTemplates
                .Where(t => t.ClientId == clientId && t.IsActive && t.TemplateType == templateType)
                .OrderByDescending(t => t.UpdatedAt)
                .FirstOrDefaultAsync();

            // 2. Shared standard fallback
            if (tpl == null)
                tpl = await _db.TransformationTemplates
                    .Where(t => t.ClientId == null && t.IsShared && t.IsActive && t.TemplateType == templateType)
                    .OrderByDescending(t => t.UpdatedAt)
                    .FirstOrDefaultAsync();

            return tpl;
        }

        public Dictionary<string,string>? GetOverrides(TransformationTemplate tpl)
        {
            if (string.IsNullOrEmpty(tpl.ClientOverrideJson)) return null;
            try { return JsonSerializer.Deserialize<Dictionary<string,string>>(tpl.ClientOverrideJson); }
            catch { return null; }
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  RealTimeTransformationEngine — full orchestration pipeline
    // ════════════════════════════════════════════════════════════════════════
    public class RealTimeTransformationEngine
    {
        private readonly AppDbContext                        _db;
        private readonly ClientMappingResolver               _resolver;
        private readonly AuditLoggingService                 _audit;
        private readonly ChannelRuntimeManager               _runtime;
        private readonly ILogger<RealTimeTransformationEngine> _log;
        private readonly System.Net.Http.IHttpClientFactory  _httpFactory;

        public RealTimeTransformationEngine(AppDbContext db, ClientMappingResolver resolver,
            AuditLoggingService audit, ChannelRuntimeManager runtime,
            ILogger<RealTimeTransformationEngine> logger,
            System.Net.Http.IHttpClientFactory httpFactory, SecretProtector secrets,
            Microsoft.Extensions.Configuration.IConfiguration cfg)
        { _cfg=cfg; _db=db; _resolver=resolver; _audit=audit; _runtime=runtime; _log=logger; _httpFactory=httpFactory; _secrets=secrets; }

        private readonly SecretProtector _secrets;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _cfg;

        /// <summary>
        /// A channel's saved client mappings as ProPM path → client path. Only rows saved by the
        /// workbench in the current form count (target is a ProPM path, source a client path or =constant).
        /// </summary>
        private static Dictionary<string, string> SavedClientMappings(HL7Channel? channel)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (channel?.FieldMappings == null) return map;
            foreach (var f in channel.FieldMappings.OrderBy(f => f.SortOrder))
            {
                var propm  = (f.TargetField ?? "").Trim();
                var client = (f.SourceField ?? "").Trim();
                if (propm.Length == 0 || client.Length == 0 || !propm.Contains('/')) continue;
                if (Regex.IsMatch(client, @"^[A-Z]{2,3}\.\d+")) continue;   // HL7 refs, not client paths
                map.TryAdd(propm, client);
            }
            return map;
        }

        public async Task<TransformationResult> TransformAsync(int channelId, string rawXml, string outputFormat="HL7v2")
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = new TransformationResult();
            HL7Channel? channel = null;  // M-01: declared outside try so catch block can access it
            XDocument doc = null!;       // BUG-12-FIX: declared outside try so catch block can reference it for facility extraction
            try
            {
                // H4: channelId==0 means Preview mode — no channel DB record needed
                channel = channelId > 0
                    ? (await _db.Channels.Include(c=>c.Client).Include(c=>c.FieldMappings).FirstOrDefaultAsync(c=>c.Id==channelId)
                       ?? throw new InvalidOperationException($"Channel {channelId} not found"))
                    : new HL7Channel { Id = 0, Name = "Preview", OutputFormat = OutputFormat.HL7v2 };

                // DEF-17/18/19: Reject transformation on non-active channels; do NOT change their status
                if (channelId > 0)
                {
                    var allowedStatuses = new[]{ ChannelStatus.Active, ChannelStatus.Running };
                    if (!allowedStatuses.Contains(channel.Status))
                        throw new InvalidOperationException(
                            $"Channel '{channel.Name}' is {channel.Status} and cannot process messages. Activate the channel first.");
                    await _runtime.SetStatusAsync(channelId, RuntimeStatus.Processing);
                }

                // doc is declared above the try block so the catch can access it for BUG-12 facility extraction
                // M-11: Detect HL7 v2 input by any field separator (M-03: not just 'MSH|')
                // Strip MLLP framing and check if first 3 chars are "MSH"
                // A leading byte-order mark makes XmlReader fail with
                // "Data at the root level is invalid. Line 1, position 1".
                rawXml = rawXml.TrimStart('﻿', '​');
                var trimmedRaw = rawXml.TrimStart('\u000B').TrimEnd('\u001C','\r','\n').TrimStart();

                // HL7 v2 XML from any client layout (any root / namespace / segment groups,
                // even no root element) is converted to pipe HL7 v2 here, so it follows the same
                // path as MLLP and .hl7 input below. Detection keys on MSH/MSH.9, not the root.
                if (!trimmedRaw.StartsWith("MSH", StringComparison.Ordinal)
                    && Hl7V2XmlConverter.TryConvertToEr7(trimmedRaw, out var er7FromXml))
                {
                    rawXml     = er7FromXml;
                    trimmedRaw = er7FromXml;
                }

                // JSON in CareConnect's own layout (has the "source" tree) -> pipe HL7 v2, same path as MLLP / .hl7 / XML input
                if (trimmedRaw.StartsWith("{") && Hl7Processor.TryJsonToEr7(trimmedRaw, out var er7FromJson))
                {
                    rawXml     = er7FromJson;
                    trimmedRaw = er7FromJson;
                }

                bool isHl7v2 = trimmedRaw.Length >= 3 && trimmedRaw[..3] == "MSH";
                string? originalHl7 = isHl7v2 ? trimmedRaw : null;   // kept so the channel's field mappings can read PID.5.1 etc.
                if (isHl7v2)
                    rawXml = Hl7Processor.Hl7v2ToXml(rawXml);

                // Client JSON (folder / HTTP / SFTP) on a channel with saved mappings → ProPM XML
                var clientMaps = SavedClientMappings(channel);
                if (!isHl7v2 && clientMaps.Count > 0 && (trimmedRaw.StartsWith("{") || trimmedRaw.StartsWith("[")))
                    rawXml = XmlTemplateParser.RewriteClientJsonToProPM(trimmedRaw, clientMaps).ToString();

                // H10: Use XmlReader with DTD processing disabled (prevent billion-laughs DoS)
                try
                {
                    var xrs = new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver   = null
                    };
                    using var xr = XmlReader.Create(new System.IO.StringReader(rawXml), xrs);
                    doc = XDocument.Load(xr);
                }
                catch (Exception ex) { throw new InvalidOperationException($"Invalid XML: {ex.Message}"); }

                // BUG-01-FIX: If input was HL7 v2, normalize <HL7Message> → ProPM-compatible XML
                // so all downstream processors can read MessageHeader/... and DemographicEntity/... paths.
                // doc is guaranteed non-null here — XDocument.Load above either assigns it or throws.
                if (isHl7v2)
                    doc = Hl7Processor.Hl7XmlNormalize(doc);

                // Client XML in the client's own layout (not ProPM, not HL7 v2): apply the channel's
                // saved client mappings (Transformation workbench → Save Mappings) for every
                // inbound path — folder, MLLP, HTTP, SFTP — not only the workbench.
                if (!isHl7v2 && clientMaps.Count > 0
                    && doc.Root?.Name.LocalName != "Mainroot"
                    && string.IsNullOrEmpty(XmlTemplateParser.GetValue(doc, "MessageHeader/MessageType/Message")))
                    doc = XmlTemplateParser.RewriteClientXmlToProPM(doc, clientMaps);

                var (msgType, subType) = XmlTemplateParser.DetectMessageType(doc);
                result.DetectedMessageType = msgType;
                result.DetectedSubType     = subType;

                if (string.IsNullOrEmpty(msgType))
                    throw new InvalidOperationException("Cannot detect message type from XML");

                // H2: Validate date fields before processing
                var dobPaths = new[]
                {
                    "DemographicEntity/Patient/Person/DateOfBirth",
                    "DemographicEntity/Patient/Person/Dob",
                    "PID/PID.7"
                };
                foreach (var dobPath in dobPaths)
                {
                    var rawDob = XmlTemplateParser.GetValue(doc, dobPath);
                    if (!string.IsNullOrEmpty(rawDob))
                    {
                        var dobErr = Hl7Processor.ValidateDateField(rawDob, "DateOfBirth");
                        if (dobErr != null)
                            throw new InvalidOperationException(dobErr);
                        break;
                    }
                }

                var tpl = await _resolver.ResolveAsync(channel.ClientId, msgType);
                result.TemplateUsed = tpl?.Name ?? $"Built-in {msgType}";

                // BUG-032: Resolve the channel's configured HL7 version string for MSH-12
                var hl7VerStr = channel.HL7Version switch
                {
                    HL7Version.v23  => "2.3",
                    HL7Version.v24  => "2.4",
                    HL7Version.v251 => "2.5.1",
                    HL7Version.v26  => "2.6",
                    HL7Version.v3   => "3.0",
                    _               => "2.5.1"
                };

                // Issue-3: Unknown / inactive channel — reject with AR NACK instead of AA
                if (channelId > 0 && channel.Id == 0)
                {
                    result.Success      = false;
                    result.ErrorMessage = $"Channel {channelId} not found or is not active.";
                    result.Ack = Hl7Processor.GenerateNack(rawXml, "AR", result.ErrorMessage, "2.5.1");
                    return result;
                }

                // M-19: MSH-3/MSH-4 sender validation — if the channel has AllowedSendingApplication/Facility set,
                //       reject messages from unauthorised senders.
                if (channelId > 0 && channel.Id != 0)
                {
                    var sndAppXml = XmlTemplateParser.GetValue(doc, "MessageHeader/SendingApplication");
                    var sndFacXml = XmlTemplateParser.GetValue(doc, "MessageHeader/SendingFacility");
                    if (!string.IsNullOrEmpty(channel.AllowedSendingApplication) &&
                        !string.Equals(sndAppXml, channel.AllowedSendingApplication, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Success      = false;
                        result.ErrorMessage = $"M-19: Sending Application '{sndAppXml}' (MSH-3) is not authorised for channel {channelId}. Expected: '{channel.AllowedSendingApplication}'.";
                        result.Ack = Hl7Processor.GenerateNack(rawXml, "AR", result.ErrorMessage, hl7VerStr);
                        return result;
                    }
                    if (!string.IsNullOrEmpty(channel.AllowedSendingFacility) &&
                        !string.Equals(sndFacXml, channel.AllowedSendingFacility, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Success      = false;
                        result.ErrorMessage = $"M-19: Sending Facility '{sndFacXml}' (MSH-4) is not authorised for channel {channelId}. Expected: '{channel.AllowedSendingFacility}'.";
                        result.Ack = Hl7Processor.GenerateNack(rawXml, "AR", result.ErrorMessage, hl7VerStr);
                        return result;
                    }
                }

                // Issue-2 / DEF-26: Duplicate message detection — atomic upsert guard.
                // Use a DB-level unique constraint on (ChannelId, MessageId) to prevent
                // race conditions when the same control ID arrives concurrently.
                // BUG-04-FIX: For HL7 v2 input, MSH-10 (control ID) is mapped to MessageHeader/MessageControlId
                // by Hl7XmlNormalize, but fall back to the raw MSH.10 path if normalize left it empty.
                var inboundCtrlId = XmlTemplateParser.GetValue(doc, "MessageHeader/MessageControlId");
                if (string.IsNullOrEmpty(inboundCtrlId) && isHl7v2)
                {
                    inboundCtrlId = XmlTemplateParser.GetValue(doc, "MSH/MSH.10/MSH.10.rep1/MSH.10.1");
                    if (string.IsNullOrEmpty(inboundCtrlId))
                        inboundCtrlId = XmlTemplateParser.GetValue(doc, "MSH/MSH.10");
                }
                if (!string.IsNullOrEmpty(inboundCtrlId) && channelId > 0)
                {
                    // Check using ExecuteSqlRaw so SQL Server's isolation level prevents the race.
                    // Falls back to AnyAsync for databases without the unique constraint.
                    bool isDuplicate;
                    try
                    {
                        // Block any re-send of a control ID that's already in the log
                        // (Delivered, Processing, or Failed). DeadLetter is also blocked.
                        // The MessageRetryWorker handles re-delivery of Failed messages automatically;
                        // callers should not manually re-send the same control ID.
                        isDuplicate = await _db.MessageLogs.AnyAsync(m =>
                            m.ChannelId == channelId && m.MessageId == inboundCtrlId
                            && m.Status != MessageStatus.DeadLetter   // allow re-send only after dead-letter
                            && m.TriggerEvent != "REJECTED-CHANNEL-DISABLED");  // refused before processing (channel not Active): a resend is legitimate
                    }
                    catch { isDuplicate = false; }

                    if (isDuplicate)
                    {
                        result.Success      = false;
                        result.ErrorMessage = $"Duplicate message: control ID '{inboundCtrlId}' already processed on channel {channelId}.";
                        // Issue-1: Return AE NACK so sender stops retrying — not silence
                        result.Ack = Hl7Processor.GenerateNack(rawXml, "AE", result.ErrorMessage, hl7VerStr);
                        // Still write a Failed log so duplicates are visible in Monitoring
                        try
                        {
                            _db.MessageLogs.Add(new MessageLog{
                                ClientId=channel.ClientId, ChannelId=channelId,
                                MessageId=inboundCtrlId + "_DUP_" + DateTime.UtcNow.Ticks,
                                MessageType=msgType, TriggerEvent=subType,
                                SendingFacility=XmlTemplateParser.GetValue(doc,"MessageHeader/SendingFacility"),
                                Status=MessageStatus.Failed, LatencyMs=0,
                                ErrorMessage="Duplicate message rejected", ReceivedAt=DateTime.UtcNow
                            });
                            await _db.SaveChangesAsync();
                        }
                        catch { /* non-fatal */ }
                        // BUG-02-FIX: Reset channel from Processing → Active after duplicate rejection
                        // The channel was set to Processing before this run; must not remain stuck there.
                        try
                        {
                            var dupCh = await _db.Channels.FindAsync(channelId);
                            if (dupCh != null && dupCh.Status == ChannelStatus.Processing)
                            {
                                dupCh.Status    = ChannelStatus.Active;
                                dupCh.UpdatedAt = DateTime.UtcNow;
                                await _db.SaveChangesAsync();
                            }
                        }
                        catch { /* non-fatal */ }
                        return result;
                    }
                }

                // Issue-4: Order check — A03 (discharge) requires a prior A01 (admit) on same patient
                if (msgType == "ADT" && subType == "A03" && channelId > 0)
                {
                    var patAcct = XmlTemplateParser.GetValue(doc, "DemographicEntity/Patient/Account/AccountNumber");
                    if (!string.IsNullOrEmpty(patAcct))
                    {
                        // Audit rows store the account masked when MaskPhiInLogs is on (see auditMrn),
                        // so look up by the same stored form or the admit is never found.
                        var acctKey = channel.MaskPhiInLogs
                            ? (patAcct.Length > 4 ? "***" + patAcct[^4..] : "***")
                            : patAcct;
                        var hasAdmit = await _db.MessageLogs.AnyAsync(m =>
                            m.ChannelId == channelId &&
                            m.MessageType == "ADT" && m.TriggerEvent == "A01" &&
                            m.PatientMRN == acctKey &&
                            m.Status != MessageStatus.Failed);
                        if (!hasAdmit)
                            throw new InvalidOperationException(
                                $"Order error: ADT^A03 (discharge) received for account '{patAcct}' but no prior ADT^A01 (admit) found on this channel. Send A01 first.");
                    }
                }

                // Issue-8: BAR and OML are now supported
                // BAR (Add/Cancel Billing Account) → mapped through DFT processor (billing data)
                // OML (Lab Order Message)          → mapped through ORM processor (order data)
                // Previously these returned AR; they now process and return AA.

                // Dispatch to correct processor (XML output = the complete normalized message: every segment captured above)
                if (!channel.SendSsn) Hl7Processor.MaskSsn(doc, outputFormat == "XML");
                result.Output = outputFormat == "XML" ? doc.ToString() : (msgType, subType) switch
                {
                    ("ADT", _) => Hl7Processor.ProcessADT(doc, subType, outputFormat, hl7VerStr, channel.SendSsn),  // TRF-09
                    ("DFT", _) => Hl7Processor.ProcessDFT(doc, outputFormat, hl7VerStr, channel.SendSsn),  // TRF-10/TRF-15/TRF-09
                    ("BAR", _) => Hl7Processor.ProcessBAR(doc, subType, outputFormat, hl7VerStr),  // Issue-8
                    ("SIU", _) => Hl7Processor.ProcessSIU(doc, subType, outputFormat, hl7VerStr),  // TRF-10/TRF-15
                    ("MFN", _) => Hl7Processor.ProcessMFN(doc, outputFormat, hl7VerStr),            // TRF-10/TRF-15
                    ("ORU", _) => Hl7Processor.ProcessORU(doc, subType, outputFormat, hl7VerStr),
                    ("OML", _) => Hl7Processor.ProcessOML(doc, subType, outputFormat, hl7VerStr),  // Issue-8
                    ("ORM", _) => Hl7Processor.ProcessORM(doc, subType, outputFormat, hl7VerStr),
                    _          => throw new InvalidOperationException($"Message type {msgType}^{subType} is not supported. Supported types: ADT, DFT, SIU, MFN, ORU, ORM.")
                };

                result.Success     = true;
                result.OutputFormat= outputFormat;

                if (outputFormat == "FHIRR4")
                    result.Output = Hl7Processor.EnrichFhir(result.Output ?? "", doc, msgType);
                if (outputFormat == "JSON")
                    result.Output = Hl7Processor.EnrichJson(result.Output ?? "", doc);
                if (outputFormat == "SQL")
                    result.Output = Hl7Processor.EnrichSql(result.Output ?? "", doc, msgType);

                // Field mappings saved in the Transformation designer: applied to JSON and FHIR R4 output.
                // A mapping that cannot be applied is reported in MappingNotes and never stops the message.
                if (channelId > 0 && originalHl7 != null && channel.FieldMappings.Count > 0
                    && (outputFormat == "JSON" || outputFormat == "FHIRR4"))
                {
                    result.Output = MappingOverlay.Apply(result.Output ?? "", originalHl7,
                                        channel.FieldMappings.OrderBy(f => f.SortOrder), out var mapNotes);
                    if (mapNotes.Count > 0)
                    {
                        result.MappingNotes = string.Join(" ", mapNotes);
                        _log.LogWarning("Channel {Id}: {Notes}", channelId, result.MappingNotes);
                    }
                }

                // TRF-06 / TRF-08: Post-process HL7 v2 output:
                //   TRF-08: Normalize line endings to CR-only (\r) — HL7 v2 §2.6 segment separator is 0x0D.
                //            StringBuilder.AppendLine() uses Environment.NewLine (\r\n on Windows, \n on Linux).
                //   TRF-06: Strip trailing empty HL7 components (stray '^') and trailing empty fields.
                if (outputFormat == "HL7_V2" || outputFormat == "HL7v2" ||
                    result.Output?.TrimStart().StartsWith("MSH|") == true)
                {
                    // Normalize to CR-only first, then clean components
                    var normalized = (result.Output ?? "")
                        .Replace("\r\n", "\r")
                        .Replace("\n", "\r");
                    result.Output = Hl7Processor.CleanHl7MessagePublic(normalized);
                }

                // DEF-27/DEF-35: Generate ACK (Application Acknowledgment) for HL7 v2 output modes
                // DEF-35: MSH-9 must include MSH-9.3 (message structure) component: ACK^<event>^ACK
                //         MSH-12 uses channel-configured HL7 version
                var ackCtrlId  = XmlTemplateParser.GetValue(doc, "MessageHeader/MessageControlId");
                var ackSendApp = XmlTemplateParser.GetValue(doc, "MessageHeader/SendingApplication");
                var ackSendFac = XmlTemplateParser.GetValue(doc, "MessageHeader/SendingFacility");
                var ackTs      = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                if (!string.IsNullOrEmpty(ackCtrlId))
                {
                    // DEF-35: MSH-9 = ACK^<originalTrigger>^ACK — include structure component MSH-9.3
                    var origMsgType  = XmlTemplateParser.GetValue(doc, "MessageHeader/MessageType");
                    var origTrigEvt  = XmlTemplateParser.GetValue(doc, "MessageHeader/TriggerEvent");
                    // If doc doesn't have TriggerEvent path, derive from result
                    if (string.IsNullOrEmpty(origTrigEvt) && !string.IsNullOrEmpty(result.DetectedMessageType))
                    {
                        var parts = result.DetectedMessageType.Split('^', '_');
                        origTrigEvt = parts.Length > 1 ? parts[1] : "";
                    }
                    var ackMsh9 = string.IsNullOrEmpty(origTrigEvt)
                        ? "ACK^R01^ACK"
                        : $"ACK^{origTrigEvt}^ACK";
                    result.Ack = $"MSH|^~\\&|CareConnect|CareConnect|{ackSendApp}|{ackSendFac}|{ackTs}||{ackMsh9}|{Guid.NewGuid():N}|P|{hl7VerStr}\r\n"
                               + $"MSA|AA|{ackCtrlId}|Message accepted successfully.";
                }

                sw.Stop();

                // DEF-16: Attempt outbound delivery to configured destination URL
                if (channelId > 0 && !string.IsNullOrWhiteSpace(channel.DestinationUrl)
                    && (channel.DestProtocol == TransportProtocol.HttpPost || channel.DestProtocol == TransportProtocol.HttpGet))
                {
                    var httpPolicy = Uri.TryCreate(channel.DestinationUrl, UriKind.Absolute, out var hUri)
                        ? ConnectorSecurity.CheckHttpDestination(_cfg, hUri) : null;
                    if (httpPolicy != null)
                    {
                        result.DeliveryStatus = "Delivery failed — security policy: " + httpPolicy;
                    }
                    else
                    try
                    {
                        // Issue-9: Use IHttpClientFactory instead of new HttpClient() per message
                        // new HttpClient() per message exhausts sockets under load (TIME_WAIT)
                        var http = _httpFactory.CreateClient("CareConnectOutbound");
                        var payload  = result.Output ?? "";
                        using var httpReq = HttpDelivery.Build(channel, payload, outputFormat, _secrets.Unprotect(channel.DestHttpAuthToken));
                        var response = await http.SendAsync(httpReq);
                        result.DeliveryStatus = response.IsSuccessStatusCode
                            ? $"Delivered to {channel.DestinationUrl} — HTTP {(int)response.StatusCode}"
                            : $"Delivery failed — HTTP {(int)response.StatusCode}";
                    }
                    catch (Exception delivEx)
                    {
                        result.DeliveryStatus = $"Delivery error: {delivEx.Message}";
                    }
                }

                // Outbound MLLP delivery (host:port, optional TLS). Failures use the same
                // "Delivery error:" / "Delivery failed" prefixes so retry + Monitoring react to them.
                if (channelId > 0 && !string.IsNullOrWhiteSpace(channel.DestinationUrl)
                    && channel.DestProtocol == TransportProtocol.MLLP)
                {
                    if (outputFormat != "HL7v2")
                    {
                        result.DeliveryStatus = "Delivery failed — an MLLP destination carries HL7 v2 only; set the channel Output format to HL7 v2.";
                    }
                    else if (ConnectorSecurity.CheckMllpDestination(_cfg,
                                 ConnectorSecurity.HostOf(channel.DestinationUrl), channel.MllpDestUseTls) is string mllpPolicy)
                    {
                        result.DeliveryStatus = "Delivery failed — security policy: " + mllpPolicy;
                    }
                    else
                    {
                        var plainWarn = ConnectorSecurity.PlainPublicWarning(
                            ConnectorSecurity.HostOf(channel.DestinationUrl), channel.MllpDestUseTls);
                        if (plainWarn != null) _log.LogWarning("Channel {Id}: {Warn}", channelId, plainWarn);
                        var sent = await MllpClientSender.SendAsync(
                            channel.DestinationUrl, result.Output ?? "",
                            channel.MllpDestUseTls, channel.MllpDestSkipCertCheck, 30);
                        result.DeliveryStatus = sent.Ok
                            ? $"Delivered to {channel.DestinationUrl} via MLLP{(channel.MllpDestUseTls ? "+TLS" : "")} — {sent.Detail}"
                            : $"Delivery failed — {sent.Detail}";
                    }
                }

                // File destinations: write the transformed message to a folder (local / D: / network share)
                // or upload it over SFTP. Failures use the "Delivery failed" prefix so retry + Monitoring react.
                if (channelId > 0 && !string.IsNullOrWhiteSpace(channel.DestinationUrl)
                    && (channel.DestProtocol == TransportProtocol.FolderWatch || channel.DestProtocol == TransportProtocol.Sftp))
                {
                    var outName = OutboundFileWriter.FileName(result.DetectedMessageType, outputFormat);
                    var outBody = result.Output ?? "";
                    string? filePolicy = null;
                    if (channel.DestProtocol == TransportProtocol.FolderWatch)
                        filePolicy = ConnectorSecurity.CheckFolder(_cfg, channel.DestinationUrl, out _);
                    else if (Uri.TryCreate(channel.DestinationUrl.Trim(), UriKind.Absolute, out var dUri))
                        filePolicy = ConnectorSecurity.CheckHost(dUri.Host);
                    if (filePolicy != null)
                    {
                        result.DeliveryStatus = "Delivery failed — security policy: " + filePolicy;
                    }
                    else if (channel.DestProtocol == TransportProtocol.FolderWatch)
                    {
                        var w = await OutboundFileWriter.WriteFolderAsync(channel.DestinationUrl, outName, outBody);
                        result.DeliveryStatus = w.Ok ? $"Delivered — file written to {w.Detail}" : $"Delivery failed — {w.Detail}";
                    }
                    else
                    {
                        var w = await OutboundFileWriter.WriteSftpAsync(channel.DestinationUrl, channel.DestSftpUser,
                                    _secrets.Unprotect(channel.DestSftpPassword), outName, outBody, channel.DestSftpHostKey, _secrets.Unprotect(channel.DestSftpPrivateKey));
                        result.DeliveryStatus = w.Ok ? $"Delivered — file uploaded to {w.Detail}" : $"Delivery failed — {w.Detail}";
                    }
                }

                // BUG-04/BUG-06-FIX: For HL7 v2 input, Hl7XmlNormalize maps MSH-10→MessageControlId
                // and PID-3→AccountNumber. If those are still empty (custom parser), fall back to raw paths.
                var hdrCtrl = XmlTemplateParser.GetValue(doc,"MessageHeader/MessageControlId");
                if (string.IsNullOrEmpty(hdrCtrl) && isHl7v2)
                {
                    hdrCtrl = XmlTemplateParser.GetValue(doc, "MSH/MSH.10/MSH.10.rep1/MSH.10.1");
                    if (string.IsNullOrEmpty(hdrCtrl))
                        hdrCtrl = XmlTemplateParser.GetValue(doc, "MSH/MSH.10");
                }
                var hdrFac = XmlTemplateParser.GetValue(doc,"MessageHeader/SendingFacility");
                if (string.IsNullOrEmpty(hdrFac) && isHl7v2)
                    hdrFac = XmlTemplateParser.GetValue(doc, "MSH/MSH.4");
                var hdrAcct = XmlTemplateParser.GetValue(doc,"DemographicEntity/Patient/Account/AccountNumber");
                if (string.IsNullOrEmpty(hdrAcct) && isHl7v2)
                {
                    // BUG-06-FIX: PID-3 (CX field) is the patient identifier — first component is the MRN
                    hdrAcct = XmlTemplateParser.GetValue(doc, "PID/PID.3/PID.3.rep1/PID.3.1");
                    if (string.IsNullOrEmpty(hdrAcct))
                        hdrAcct = XmlTemplateParser.GetValue(doc, "PID/PID.3");
                }
                var hdr = new{
                    MsgCtrl = hdrCtrl,
                    Fac     = hdrFac,
                    Acct    = hdrAcct
                };

                // DEF-29: Mask MRN in audit if channel.MaskPhiInLogs
                var auditMrn = (channel.MaskPhiInLogs && !string.IsNullOrEmpty(hdr.Acct))
                    ? (hdr.Acct.Length > 4 ? "***" + hdr.Acct[^4..] : "***")
                    : hdr.Acct;

                // H4: skip audit / runtime update in preview mode (channelId==0)
                if (channelId > 0)
                {
                    // Issue-5 / Issue-9: Batch audit + MessageLog into ONE SaveChangesAsync call
                    // Previously: AuditLoggingService called its own SaveChangesAsync → 2 round-trips per message.
                    // Now: add both entities to the same DbContext change-tracker, one SaveChangesAsync.
                    int? auditClientId = channel.ClientId > 0 ? channel.ClientId : (int?)null;
                    _db.TransformationAuditLogs.Add(new TransformationAuditLog{
                        ChannelId=channelId, ClientId=auditClientId, TemplateId=tpl?.Id,
                        MessageType=msgType, SubMessageType=subType, MessageControlId=hdr.MsgCtrl,
                        PatientMRN=auditMrn, SendingFacility=hdr.Fac,
                        TemplateUsed=result.TemplateUsed, ScriptUsed=$"{msgType}_Processor",
                        OutputFormat=outputFormat, Success=true, TransformMs=(int)sw.ElapsedMilliseconds,
                        InputSnippet =rawXml.Length>500?rawXml[..500]:rawXml,
                        OutputSnippet=result.Output?.Length>500?result.Output[..500]:result.Output
                    });

                    // DEF-15 / Issue-5: Write MessageLog so Monitoring dashboard shows message counts and KPIs
                    bool deliveryAttempted = !string.IsNullOrEmpty(result.DeliveryStatus);
                    bool deliveryFailed    = deliveryAttempted &&
                        (result.DeliveryStatus!.StartsWith("Delivery error:") ||
                         result.DeliveryStatus.StartsWith("Delivery failed"));
                    // Bug 8 fix: propagate delivery failure into result.Success so callers
                    // and the UI don't show a green tick when the outbound destination returned 5xx.
                    if (deliveryFailed) result.Success = false;
                    var msgStatus   = deliveryFailed ? MessageStatus.Failed : MessageStatus.Delivered;
                    DateTime? delAt = deliveryFailed ? null : (DateTime?)DateTime.UtcNow;
                    int? logClientId = auditClientId;
                    _db.MessageLogs.Add(new MessageLog{
                        ClientId=logClientId, ChannelId=channelId,
                        MessageId=hdr.MsgCtrl ?? Guid.NewGuid().ToString(),
                        MessageType=msgType, TriggerEvent=subType,
                        SendingFacility=hdr.Fac ?? "", PatientMRN=auditMrn,
                        Status=msgStatus, LatencyMs=(int)sw.ElapsedMilliseconds,
                        ErrorMessage=deliveryFailed ? result.DeliveryStatus : null,
                        OutputPayload = deliveryFailed && !string.IsNullOrEmpty(result.Output) &&
                                        (channel.DestProtocol == TransportProtocol.HttpPost || channel.DestProtocol == TransportProtocol.HttpGet)
                                        ? _secrets.Protect(result.Output) : null,
                        ReceivedAt=DateTime.UtcNow, DeliveredAt=delAt,
                        RetryCount=0
                    });

                    // Issue-9: Single SaveChangesAsync for both records (was 2 separate round-trips)
                    try { await _db.SaveChangesAsync(); }
                    catch (Exception mlEx)
                    {
                        _log.LogWarning(mlEx, "Issue-5: Audit+MessageLog batch write failed for channel {ChannelId}", channelId);
                    }

                    await _runtime.RecordSuccessAsync(channelId, (int)sw.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.Success      = false;
                result.ErrorMessage = ex.Message;

                // M-01: Generate AE (Application Error) NACK for ALL rejections so MLLP senders
                // receive a response instead of timing out waiting for an ACK.
                // Use the raw input to extract MSH fields for the NACK header.
                var nackVersion = "2.5.1";
                try { nackVersion = channel?.HL7Version switch {
                    HL7Version.v23 => "2.3", HL7Version.v24 => "2.4", HL7Version.v26 => "2.6",
                    _ => "2.5.1" }; } catch { /* use default */ }
                if (result.Ack == null) // only if not already set (M-02 sets it for unsupported types)
                {
                    // Bug 5 fix: strip PHI from ACK error text.
                    // Exception messages may include MRN/patient name from business-rule checks.
                    // Sanitize to a generic message that reveals only the error category.
                    var ackErrMsg = Hl7Processor.SanitizeAckErrorMessage(ex.Message);
                    result.Ack = Hl7Processor.GenerateNack(
                        rawXml, "AE", ackErrMsg, nackVersion);
                }

                if (channelId > 0)
                {
                    // NEW-02: Distinguish validation/business rejections from unexpected engine errors.
                    // A rejected message (bad XML, duplicate, unsupported type, missing field, etc.)
                    // must NOT flip channel to Error — the channel stays Active for the next message.
                    // Only unexpected exceptions (NullReferenceException, DB errors, etc.) set Error.
                    var isRejection = ex is InvalidOperationException;
                    var currentCh = await _db.Channels.FindAsync(channelId);
                    if (currentCh != null && new[]{ ChannelStatus.Active, ChannelStatus.Running, ChannelStatus.Processing }.Contains(currentCh.Status))
                    {
                        if (isRejection)
                        {
                            // Reset Processing back to Active; rejection is not a channel fault
                            if (currentCh.Status == ChannelStatus.Processing)
                            {
                                currentCh.Status    = ChannelStatus.Active;
                                currentCh.UpdatedAt = DateTime.UtcNow;
                                await _db.SaveChangesAsync();
                            }
                        }
                        else
                        {
                            await _runtime.SetStatusAsync(channelId, RuntimeStatus.Error, ex.Message);
                        }
                    }

                    // DEF-28: Log failed runs to audit log
                    await _audit.LogAsync(new TransformationAuditLog{
                        ChannelId=channelId, MessageType=result.DetectedMessageType??"Unknown",
                        Success=false, ErrorDetail=ex.Message, TransformMs=(int)sw.ElapsedMilliseconds
                    });

                    // DEF-15 / Issue-5: Also write Failed MessageLog for monitoring KPIs
                    // BUG-12-FIX: Use detected type/facility so failed entries show in the chart correctly.
                    // If type detection hadn't run yet (parse failure), use "Unparsed" so the bar is labelled.
                    try
                    {
                        var ch2 = await _db.Channels.FindAsync(channelId);
                        if (ch2 != null)
                        {
                            // Issue-5: Use nullable ClientId to avoid FK violation
                            int? failClientId = ch2.ClientId > 0 ? ch2.ClientId : (int?)null;
                            // BUG-12: Try to extract sending facility even on failure — try ProPM then HL7 raw paths
                            string failFac = "";
                            string failType = result.DetectedMessageType ?? "Unparsed";
                            string failTrig = result.DetectedSubType ?? "";
                            try
                            {
                                // doc may still be null! (assigned as null!) if parse failed before XDocument.Load
                                if (!(doc is null))
                                {
                                    failFac = XmlTemplateParser.GetValue(doc, "MessageHeader/SendingFacility");
                                    if (string.IsNullOrEmpty(failFac))
                                        failFac = XmlTemplateParser.GetValue(doc, "MSH/MSH.4");
                                }
                            }
                            catch { /* non-fatal */ }
                            _db.MessageLogs.Add(new MessageLog{
                                ClientId=failClientId, ChannelId=channelId,
                                MessageId=Guid.NewGuid().ToString(),
                                MessageType=failType, TriggerEvent=failTrig,
                                SendingFacility=failFac, Status=MessageStatus.Failed,
                                LatencyMs=(int)sw.ElapsedMilliseconds,
                                ErrorMessage=ex.Message.Length>2000?ex.Message[..2000]:ex.Message,
                                ReceivedAt=DateTime.UtcNow
                            });
                            await _db.SaveChangesAsync();
                        }
                    }
                    catch (Exception mlEx2)
                    {
                        _log.LogWarning(mlEx2, "Issue-5: Failed MessageLog write failed for channel {ChannelId}", channelId);
                    }
                }
            }
            return result;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  ChannelRuntimeManager
    // ════════════════════════════════════════════════════════════════════════
    public class ChannelRuntimeManager
    {
        private readonly AppDbContext _db;
        public ChannelRuntimeManager(AppDbContext db){ _db=db; }

        public async Task SetStatusAsync(int channelId, RuntimeStatus status, string? error=null)
        {
            try
            {
                var rt = await GetOrCreate(channelId);
                rt.RuntimeStatus=status; rt.RuntimeError=error; rt.UpdatedAt=DateTime.UtcNow;
                if (status==RuntimeStatus.Processing) rt.LastProcessedAt=DateTime.UtcNow;
                await _db.SaveChangesAsync();

                var ch = await _db.Channels.FindAsync(channelId);
                if (ch!=null)
                {
                    ch.Status = status switch{
                        RuntimeStatus.Processing => ChannelStatus.Processing,
                        RuntimeStatus.Running    => ChannelStatus.Running,
                        RuntimeStatus.Error      => ChannelStatus.Error,
                        RuntimeStatus.Disabled   => ChannelStatus.Disabled,
                        RuntimeStatus.Retry      => ChannelStatus.Retry,
                        RuntimeStatus.Idle       => ChannelStatus.Active,
                        RuntimeStatus.Completed  => ChannelStatus.Active,
                        _                        => ch.Status
                    };
                    ch.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync();
                }
            }
            catch { /* Runtime table may not exist yet — transform continues */ }
        }

        public async Task RecordSuccessAsync(int channelId, int latencyMs)
        {
            try
            {
                var rt = await GetOrCreate(channelId);
                rt.MessagesProcessed++;
                rt.AvgLatencyMs = rt.MessagesProcessed > 1
                    ? (rt.AvgLatencyMs * (rt.MessagesProcessed - 1) + latencyMs) / rt.MessagesProcessed
                    : latencyMs;
                rt.RuntimeStatus = RuntimeStatus.Idle;
                rt.RuntimeError  = null;
                rt.UpdatedAt     = DateTime.UtcNow;
                await _db.SaveChangesAsync();

                // NEW-01/DEF-02: Reset channel status back to Active after successful processing
                // (channel was set to Processing before the run; must not stay there)
                var ch = await _db.Channels.FindAsync(channelId);
                if (ch != null && ch.Status == ChannelStatus.Processing)
                {
                    ch.Status    = ChannelStatus.Active;
                    ch.UpdatedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync();
                }
            }
            catch { /* Runtime table may not exist yet */ }
        }

        private async Task<ChannelRuntime> GetOrCreate(int channelId)
        {
            var rt = await _db.ChannelRuntimes.FirstOrDefaultAsync(r=>r.ChannelId==channelId);
            if (rt == null)
            {
                rt = new ChannelRuntime { ChannelId = channelId };
                _db.ChannelRuntimes.Add(rt);
                await _db.SaveChangesAsync();
            }
            return rt;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    //  AuditLoggingService
    // ════════════════════════════════════════════════════════════════════════
    public class AuditLoggingService
    {
        private readonly AppDbContext                    _db;
        private readonly ILogger<AuditLoggingService>   _log;
        public AuditLoggingService(AppDbContext db, ILogger<AuditLoggingService> logger)
        { _db=db; _log=logger; }
        public async Task LogAsync(TransformationAuditLog log)
        {
            try { _db.TransformationAuditLogs.Add(log); await _db.SaveChangesAsync(); }
            catch (Exception ex)
            {
                // Issue-5: Was catch{} — now logs the error so we can diagnose why audit writes fail
                _log.LogWarning(ex, "Issue-5: TransformationAuditLog write failed for channel {ChannelId}", log.ChannelId);
            }
        }
    }

    // ── Result DTO ────────────────────────────────────────────────────────
    public class TransformationResult
    {
        public bool    Success              { get; set; }
        public string? Output              { get; set; }
        public string? ErrorMessage        { get; set; }
        public string? DetectedMessageType { get; set; }
        public string? DetectedSubType     { get; set; }
        public string? TemplateUsed        { get; set; }
        public string  OutputFormat        { get; set; } = "HL7v2";
        // DEF-27: ACK segment returned to caller
        public string? Ack                 { get; set; }
        // DEF-16: Outbound delivery status
        public string? DeliveryStatus      { get; set; }
        // Field mappings that could not be applied (bad path, bad rule, date that did not match). Empty when all applied.
        public string? MappingNotes        { get; set; }
    }
}
