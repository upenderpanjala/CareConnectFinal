using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CareConnect.Services
{
    public record DraftField(string Name, string Type, string Sample, string DbCol, bool Required);
    public record DraftResult(string Format, List<DraftField> Fields, List<string> Notes);

    /// <summary>
    /// Drafts the Message Builder fields from a client's sample (HL7 v2 message, JSON record or CSV/delimited file).
    /// It is rule based: it reads the sample, names each field, guesses its type and database column, and
    /// leaves the result for a person to review. Nothing is sent to an outside service and nothing is stored.
    /// </summary>
    public static class SchemaDrafter
    {
        // HL7 v2 field names: "SEG-n" -> (name, type). Only the common ones; anything else is named SEG_n.
        private static readonly Dictionary<string, (string Name, string Type)> Hl7Names = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MSH-3"] = ("SendingApplication", "string"), ["MSH-4"] = ("SendingFacility", "string"),
            ["MSH-5"] = ("ReceivingApplication", "string"), ["MSH-6"] = ("ReceivingFacility", "string"),
            ["MSH-7"] = ("MessageDateTime", "datetime"), ["MSH-9"] = ("MessageType", "string"),
            ["MSH-10"] = ("MessageControlId", "string"), ["MSH-12"] = ("HL7Version", "string"),
            ["EVN-1"] = ("EventTypeCode", "string"), ["EVN-2"] = ("EventDateTime", "datetime"),
            ["PID-2"] = ("PatientId", "string"), ["PID-3"] = ("PatientMRN", "string"), ["PID-5"] = ("PatientName", "string"),
            ["PID-7"] = ("DateOfBirth", "date"), ["PID-8"] = ("Gender", "string"), ["PID-11"] = ("PatientAddress", "string"),
            ["PID-13"] = ("HomePhone", "string"), ["PID-14"] = ("WorkPhone", "string"), ["PID-18"] = ("AccountNumber", "string"),
            ["PID-19"] = ("PatientSSN", "string"),
            ["PV1-2"] = ("PatientClass", "string"), ["PV1-3"] = ("AssignedLocation", "string"), ["PV1-7"] = ("AttendingDoctor", "string"),
            ["PV1-10"] = ("HospitalService", "string"), ["PV1-19"] = ("VisitNumber", "string"),
            ["PV1-44"] = ("AdmitDateTime", "datetime"), ["PV1-45"] = ("DischargeDateTime", "datetime"),
            ["OBR-2"] = ("PlacerOrderNumber", "string"), ["OBR-3"] = ("FillerOrderNumber", "string"), ["OBR-4"] = ("ServiceId", "string"),
            ["OBR-7"] = ("ObservationDateTime", "datetime"), ["OBR-16"] = ("OrderingProvider", "string"),
            ["OBX-1"] = ("ObservationSetId", "integer"), ["OBX-2"] = ("ValueType", "string"), ["OBX-3"] = ("ObservationId", "string"),
            ["OBX-5"] = ("ObservationValue", "string"), ["OBX-6"] = ("Units", "string"), ["OBX-7"] = ("ReferenceRange", "string"),
            ["OBX-8"] = ("AbnormalFlag", "string"), ["OBX-11"] = ("ResultStatus", "string"), ["OBX-14"] = ("ObservationDateTime", "datetime"),
            ["SCH-1"] = ("PlacerAppointmentId", "string"), ["SCH-2"] = ("FillerAppointmentId", "string"), ["SCH-7"] = ("AppointmentReason", "string"),
            ["SCH-8"] = ("AppointmentType", "string"), ["SCH-11"] = ("AppointmentTiming", "string"),
            ["FT1-1"] = ("TransactionSetId", "integer"), ["FT1-4"] = ("TransactionDate", "datetime"), ["FT1-6"] = ("TransactionType", "string"),
            ["FT1-7"] = ("TransactionCode", "string"), ["FT1-10"] = ("TransactionQuantity", "decimal"), ["FT1-25"] = ("ProcedureCode", "string"),
            ["MFE-1"] = ("RecordLevelEvent", "string"), ["MFE-4"] = ("PrimaryKey", "string"),
        };

        // PID fields that identify a person. Their sample values are blanked so no PHI lands in a saved schema.
        private static readonly HashSet<string> PhiFields = new(StringComparer.OrdinalIgnoreCase)
            { "PID-2", "PID-3", "PID-5", "PID-7", "PID-11", "PID-13", "PID-14", "PID-18", "PID-19" };

        private static readonly HashSet<string> Hl7Required = new(StringComparer.OrdinalIgnoreCase)
            { "MSH-9", "MSH-10", "PID-3" };

        public static DraftResult Draft(string? sample, string? delimiter = null, bool hasHeader = true)
        {
            var notes = new List<string>();
            var text = (sample ?? "").Trim().TrimStart('\uFEFF');
            if (text.Length == 0) return new DraftResult("none", new List<DraftField>(), new List<string> { "The sample is empty." });

            // A separator the person chose means a delimited file, whatever it starts with.
            bool chosen = !string.IsNullOrEmpty(delimiter);
            if (!chosen && text.StartsWith("MSH|", StringComparison.Ordinal)) return DraftHl7(text, notes);
            if (!chosen && (text[0] == '{' || text[0] == '[')) return DraftJson(text, notes);
            return DraftDelimited(text, notes, chosen ? delimiter!.Replace("\\t", "\t") : null, hasHeader);
        }

        // ── Names, types ─────────────────────────────────────────────────────
        /// <summary>"name.first" or "items[0].code" -> a safe SQL column name ("name_first", "items_code").</summary>
        public static string ToDbColumn(string name)
        {
            var s = Regex.Replace(name ?? "", @"\[\d+\]", "_");
            s = Regex.Replace(s, @"[^A-Za-z0-9_]", "_");
            s = Regex.Replace(s, @"_+", "_").Trim('_');
            if (s.Length == 0) s = "Column";
            if (char.IsDigit(s[0])) s = "C_" + s;
            return s.Length > 100 ? s[..100] : s;
        }

        private static readonly Regex IsoDate = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled);
        private static readonly Regex IsoDateTime = new(@"^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?$", RegexOptions.Compiled);

        /// <summary>Guesses a type from one text value. Codes with leading zeros and long digit strings stay text.</summary>
        public static string InferType(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return "string";
            v = v.Trim();
            if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase)) return "boolean";
            if (IsoDate.IsMatch(v) && DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "date";
            if (IsoDateTime.IsMatch(v) && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)) return "datetime";
            bool leadingZero = v.Length > 1 && v[0] == '0' && v[1] != '.';
            if (!leadingZero && v.Length <= 15)
            {
                if (long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return "integer";
                if (v.Contains('.') && decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)) return "decimal";
            }
            return "string";
        }

        /// <summary>Combines the types seen in many rows of one column into one type.</summary>
        public static string Unify(IEnumerable<string> types)
        {
            var set = types.Distinct().ToList();
            if (set.Count == 0) return "string";
            if (set.Count == 1) return set[0];
            if (set.All(t => t == "integer" || t == "decimal")) return "decimal";
            if (set.All(t => t == "date" || t == "datetime")) return "datetime";
            return "string";
        }

        private static string Short(string? s) { s ??= ""; return s.Length > 40 ? s[..40] : s; }

        private static List<DraftField> Uniquify(List<DraftField> list)
        {
            var seenName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenCol = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var res = new List<DraftField>();
            foreach (var f in list)
            {
                string n = f.Name, c = f.DbCol; int i = 2;
                while (!seenName.Add(n)) n = f.Name + i++;
                i = 2;
                while (!seenCol.Add(c)) c = f.DbCol + i++;
                res.Add(f with { Name = n, DbCol = c });
            }
            return res;
        }

        // ── JSON ─────────────────────────────────────────────────────────────
        private static DraftResult DraftJson(string text, List<string> notes)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                JsonElement rec;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    var first = root.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
                    if (first.ValueKind != JsonValueKind.Object) return new DraftResult("json", new(), new() { "The JSON list has no record to read fields from." });
                    rec = first;
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    var props = root.EnumerateObject().ToList();
                    if (props.Count == 1 && props[0].Value.ValueKind == JsonValueKind.Array &&
                        props[0].Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object))
                    {
                        rec = props[0].Value.EnumerateArray().First(e => e.ValueKind == JsonValueKind.Object);
                        notes.Add("The record was found inside the '" + props[0].Name + "' list.");
                    }
                    else rec = root;
                }
                else return new DraftResult("json", new(), new() { "The JSON must be a record or a list of records." });

                var list = new List<DraftField>();
                FlattenJson(rec, "", list);
                list = Uniquify(list);
                if (list.Count > 0) notes.Add("Types were guessed from one record. Check each field before saving.");
                return new DraftResult("json", list, notes);
            }
            catch (JsonException ex) { return new DraftResult("json", new(), new() { "That is not valid JSON: " + ex.Message }); }
        }

        private static void FlattenJson(JsonElement e, string prefix, List<DraftField> into)
        {
            foreach (var p in e.EnumerateObject())
            {
                var name = prefix.Length == 0 ? p.Name : prefix + "." + p.Name;
                var v = p.Value;
                switch (v.ValueKind)
                {
                    case JsonValueKind.Object: FlattenJson(v, name, into); break;
                    case JsonValueKind.Array:
                        var arr = v.EnumerateArray().ToList();
                        if (arr.Count > 0 && arr[0].ValueKind == JsonValueKind.Object) FlattenJson(arr[0], name + "[0]", into);
                        else into.Add(new DraftField(name, "string", Short(string.Join(",", arr.Select(x => x.ToString()))), ToDbColumn(name), false));
                        break;
                    case JsonValueKind.True: case JsonValueKind.False:
                        into.Add(new DraftField(name, "boolean", v.ToString().ToLowerInvariant(), ToDbColumn(name), false)); break;
                    case JsonValueKind.Number:
                        into.Add(new DraftField(name, v.TryGetInt64(out _) ? "integer" : "decimal", v.ToString(), ToDbColumn(name), false)); break;
                    case JsonValueKind.Null:
                        into.Add(new DraftField(name, "string", "", ToDbColumn(name), false)); break;
                    default:
                        var s = v.GetString() ?? "";
                        into.Add(new DraftField(name, InferType(s), Short(s), ToDbColumn(name), false)); break;
                }
            }
        }

        // ── CSV / delimited ──────────────────────────────────────────────────
        private static char DetectDelimiter(string firstLine)
        {
            char best = ','; int max = 0;
            // '-' is left out because dates and names contain it; type it into the Separator box when a file uses it.
            foreach (var d in new[] { ',', '|', '\t', ';', '~', '^', ']' })
            {
                int n = firstLine.Count(c => c == d);
                if (n > max) { max = n; best = d; }
            }
            return best;
        }

        public static string[] SplitCsvLine(string line, char delim)
        {
            var res = new List<string>(); var sb = new StringBuilder(); bool inq = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (inq) { if (ch == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else inq = false; } else sb.Append(ch); }
                else if (ch == '"') inq = true;
                else if (ch == delim) { res.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            res.Add(sb.ToString());
            return res.ToArray();
        }

        private static string[] SplitBy(string line, string delim)
            => delim.Length == 1 ? SplitCsvLine(line, delim[0]) : line.Split(delim, StringSplitOptions.None);

        private static DraftResult DraftDelimited(string text, List<string> notes, string? chosen, bool hasHeader)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return new DraftResult("delimited", new(), new() { "The sample is empty." });
            string delim = chosen ?? DetectDelimiter(lines[0]).ToString();
            if (!lines[0].Contains(delim))
                return new DraftResult("delimited", new(), new() { chosen != null
                    ? "The separator '" + chosen + "' was not found in the first line. Check the Separator box."
                    : "Could not find a separator (, | ; ~ ^ ] or tab) in the first line. Type the separator into the Separator box." });
            var first = SplitBy(lines[0], delim).Select(h => h.Trim()).ToArray();
            string[] header = hasHeader ? first : Enumerable.Range(1, first.Length).Select(n => "Field" + n).ToArray();
            var rows = lines.Skip(hasHeader ? 1 : 0).Take(20).Select(l => SplitBy(l, delim)).ToList();
            var list = new List<DraftField>();
            for (int c = 0; c < header.Length; c++)
            {
                var name = header[c].Length == 0 ? "Column" + (c + 1) : header[c];
                var vals = rows.Select(r => c < r.Length ? r[c].Trim() : "").ToList();
                var nonEmpty = vals.Where(v => v.Length > 0).ToList();
                var type = Unify(nonEmpty.Select(InferType));
                bool required = rows.Count >= 3 && nonEmpty.Count == vals.Count;
                list.Add(new DraftField(name, type, Short(nonEmpty.FirstOrDefault() ?? ""), ToDbColumn(name), required));
            }
            list = Uniquify(list);
            var shown = delim == "\t" ? "tab" : delim;
            notes.Add(hasHeader ? "The first line was used as the header, with '" + shown + "' as the separator."
                                : "No header line: fields are named Field1, Field2 and so on. Rename them. The separator is '" + shown + "'.");
            notes.Add(rows.Count >= 3 ? "Types and 'required' were guessed from " + rows.Count + " rows." : "Only " + rows.Count + " data row(s) were given, so nothing was marked required.");
            return new DraftResult("delimited", list, notes);
        }

        // ── HL7 v2 ───────────────────────────────────────────────────────────
        private static string Hl7DateToIso(string v, out string type)
        {
            type = "string";
            var digits = new string(v.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length == 8 && DateTime.TryParseExact(digits, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            { type = "date"; return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            if (digits.Length >= 12 && DateTime.TryParseExact(digits[..12], "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                if (digits.Length >= 14 && int.TryParse(digits.Substring(12, 2), out var sec) && sec < 60) dt = dt.AddSeconds(sec);
                type = "datetime"; return dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            }
            return v;
        }

        private static DraftResult DraftHl7(string text, List<string> notes)
        {
            var segs = text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries);
            var list = new List<DraftField>();
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool phi = false, repeats = false;
            foreach (var seg in segs)
            {
                var parts = seg.Split('|');
                var id = parts[0].Trim();
                if (id.Length != 3) continue;
                if (!done.Add(id)) { repeats = true; continue; }          // only the first segment of each kind
                for (int i = 1; i < parts.Length; i++)
                {
                    int n = id == "MSH" ? i + 1 : i;                       // MSH-1 is the separator itself
                    if (id == "MSH" && n <= 2) continue;
                    var raw = parts[i];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var key = id + "-" + n;
                    var first = raw.Split('~')[0].Split('^')[0].Trim();
                    if (key == "MSH-9") first = string.Join("^", raw.Split('^').Take(2));   // keep ADT^A01
                    if (first.Length == 0) continue;
                    string name, type;
                    bool isKnown = Hl7Names.TryGetValue(key, out var known);
                    if (isKnown) { name = known.Name; type = known.Type; }
                    else { name = id + "_" + n; type = "string"; }
                    var sample = first;
                    if (type == "date" || type == "datetime") { sample = Hl7DateToIso(first, out var t2); if (t2 != "string") type = t2; }
                    else if (!isKnown) type = InferType(first);   // known text fields (IDs, codes) stay text
                    if (PhiFields.Contains(key)) { phi = true; sample = ""; }
                    list.Add(new DraftField(name, type, Short(sample), ToDbColumn(name), Hl7Required.Contains(key)));
                }
            }
            list = Uniquify(list);
            if (phi) notes.Add("Patient details (ID, name, birth date, address, phone) were found. Their sample values were left blank so no patient data is stored in the schema.");
            if (repeats) notes.Add("Repeated segments (for example several OBX lines) were read once. Add extra fields by hand if you need each one.");
            notes.Add("Field names follow common HL7 v2 meanings. Fields not in the common list are named like PV1_52.");
            return new DraftResult("hl7", list, notes);
        }
    }
}
