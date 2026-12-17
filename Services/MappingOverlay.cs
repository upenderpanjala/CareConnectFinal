using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CareConnect.Models;

namespace CareConnect.Services
{
    /// <summary>
    /// The small rule language of the mapping designer's "Transform rule" column. Rules are separated by commas:
    ///   YYYYMMDD→YYYY-MM-DD    change a date's layout (also HHmmss, YYYYMMDDHHmmss, ...)
    ///   M→male, F→female       replace an exact value (the first matching pair wins; case is ignored)
    ///   trim | upper | lower   tidy the text
    ///   default=unknown        use this text when the value is empty
    /// "->" can be typed instead of "→".
    /// </summary>
    public static class MappingRules
    {
        public static string Apply(string? value, string? rule, out List<string> problems)
        {
            problems = new List<string>();
            var v = value ?? "";
            if (string.IsNullOrWhiteSpace(rule)) return v;

            bool lookupDone = false;
            foreach (var raw in rule.Replace("->", "→").Split(','))
            {
                var step = raw.Trim();
                if (step.Length == 0) continue;

                if (step.Equals("trim", StringComparison.OrdinalIgnoreCase)) { v = v.Trim(); continue; }
                if (step.Equals("upper", StringComparison.OrdinalIgnoreCase)) { v = v.ToUpperInvariant(); continue; }
                if (step.Equals("lower", StringComparison.OrdinalIgnoreCase)) { v = v.ToLowerInvariant(); continue; }

                if (step.StartsWith("default", StringComparison.OrdinalIgnoreCase) && step.Length > 7 && (step[7] == '=' || step[7] == ':'))
                {
                    if (string.IsNullOrEmpty(v)) v = step[8..].Trim();
                    continue;
                }

                int arrow = step.IndexOf('→');
                if (arrow > 0)
                {
                    var from = step[..arrow].Trim();
                    var to = step[(arrow + 1)..].Trim();
                    if (from.Contains("YYYY", StringComparison.Ordinal) && to.Contains("YYYY", StringComparison.Ordinal))
                    {
                        v = ConvertDate(v, from, to, problems);
                    }
                    else if (!lookupDone && v.Equals(from, StringComparison.OrdinalIgnoreCase))
                    {
                        v = to; lookupDone = true;
                    }
                    continue;
                }
                problems.Add("Unknown rule '" + step + "'. Use: A→B, YYYYMMDD→YYYY-MM-DD, trim, upper, lower, default=text.");
            }
            return v;
        }

        private static string ConvertDate(string v, string from, string to, List<string> problems)
        {
            if (string.IsNullOrEmpty(v)) return v;
            var inFmt = from.Replace("YYYY", "yyyy").Replace("DD", "dd");
            var outFmt = to.Replace("YYYY", "yyyy").Replace("DD", "dd");
            var text = v.Length > inFmt.Length ? v[..inFmt.Length] : v;   // HL7 dates may carry more digits than the layout
            if (DateTime.TryParseExact(text, inFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt.ToString(outFmt, CultureInfo.InvariantCulture);
            problems.Add("'" + v + "' does not match the date layout " + from + ".");
            return v;
        }
    }

    /// <summary>Reads a value out of a raw HL7 v2 message using a path such as PID.5.1, PID-8 or PV1.3.2.1.</summary>
    public static class Hl7SourcePath
    {
        /// <summary>The first segment of each kind, split into fields.</summary>
        public static Dictionary<string, string[]> Index(string hl7)
        {
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var text = (hl7 ?? "").TrimStart('\u000B').TrimEnd('\u001C', '\r', '\n');
            foreach (var seg in text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = seg.Split('|');
                var id = parts[0].Trim();
                if (id.Length == 3 && !map.ContainsKey(id)) map[id] = parts;
            }
            return map;
        }

        public static string Unescape(string s) =>
            s.Replace("\\F\\", "|").Replace("\\S\\", "^").Replace("\\T\\", "&").Replace("\\R\\", "~").Replace("\\E\\", "\\");

        /// <summary>Returns the value, or "" when the segment, field or component is absent. Null when the path is malformed.</summary>
        public static string? Get(Dictionary<string, string[]> segments, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var p = path.Trim().Replace('-', '.').Split('.');
            if (p.Length < 2 || p[0].Length != 3) return null;
            if (!int.TryParse(p[1], out var field) || field < 1) return null;
            int comp = 0, sub = 0;
            if (p.Length > 2 && (!int.TryParse(p[2], out comp) || comp < 1)) return null;
            if (p.Length > 3 && (!int.TryParse(p[3], out sub) || sub < 1)) return null;
            if (p.Length > 4) return null;

            if (!segments.TryGetValue(p[0], out var parts)) return "";
            int idx = p[0].Equals("MSH", StringComparison.OrdinalIgnoreCase) ? field - 1 : field;   // MSH-1 is the separator itself
            if (idx < 0 || idx >= parts.Length) return "";
            var value = parts[idx].Split('~')[0];
            if (comp > 0)
            {
                var comps = value.Split('^');
                value = comp <= comps.Length ? comps[comp - 1] : "";
                if (sub > 0)
                {
                    var subs = value.Split('&');
                    value = sub <= subs.Length ? subs[sub - 1] : "";
                }
            }
            return Unescape(value);
        }
    }

    /// <summary>Writes a value into a JSON document at a path such as patient.dob or entry[0].resource.birthDate.</summary>
    public static class JsonTargetPath
    {
        public static List<object>? Steps(string? path, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(path)) { error = "the target field is empty"; return null; }
            var steps = new List<object>();
            foreach (var part in path.Trim().Split('.'))
            {
                if (part.Length == 0) { error = "the target field '" + path + "' has an empty part"; return null; }
                var name = part;
                var indexes = new List<int>();
                int br = part.IndexOf('[');
                if (br >= 0)
                {
                    name = part[..br];
                    var rest = part[br..];
                    while (rest.Length > 0)
                    {
                        if (rest[0] != '[') { error = "the target field '" + path + "' has a bad index"; return null; }
                        int close = rest.IndexOf(']');
                        if (close < 0 || !int.TryParse(rest[1..close], out var n) || n < 0 || n > 999)
                        { error = "the target field '" + path + "' has a bad index"; return null; }
                        indexes.Add(n);
                        rest = rest[(close + 1)..];
                    }
                }
                if (name.Length > 0) steps.Add(name);
                else if (indexes.Count == 0) { error = "the target field '" + path + "' has an empty part"; return null; }
                foreach (var i in indexes) steps.Add(i);
            }
            if (steps.Count == 0 || steps[0] is not string) { error = "the target field must start with a name"; return null; }
            return steps;
        }

        public static bool TrySet(JsonNode root, string? path, string value, out string error)
        {
            var steps = Steps(path, out error);
            if (steps == null) return false;
            JsonNode cur = root;
            for (int i = 0; i < steps.Count; i++)
            {
                bool last = i == steps.Count - 1;
                if (steps[i] is string name)
                {
                    if (cur is not JsonObject o) { error = "'" + name + "' in '" + path + "' is not inside an object"; return false; }
                    if (last) { o[name] = JsonValue.Create(value); return true; }
                    var child = o[name];
                    if (child == null) { child = steps[i + 1] is int ? new JsonArray() : new JsonObject(); o[name] = child; }
                    cur = child;
                }
                else
                {
                    int idx = (int)steps[i];
                    if (cur is not JsonArray a) { error = "'[" + idx + "]' in '" + path + "' is not inside a list"; return false; }
                    while (a.Count <= idx) a.Add((JsonNode?)null);
                    if (last) { a[idx] = JsonValue.Create(value); return true; }
                    var child = a[idx];
                    if (child == null) { child = steps[i + 1] is int ? new JsonArray() : new JsonObject(); a[idx] = child; }
                    cur = child;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Applies a channel's saved field mappings to the JSON or FHIR output: for each row, read the Source field from the
    /// original HL7 message, apply the rule, and set the Target field in the output (replacing it, or adding it).
    /// A row that cannot be applied never stops the message. It is reported in the returned notes.
    /// </summary>
    public static class MappingOverlay
    {
        public static string Apply(string outputJson, string originalHl7, IEnumerable<FieldMapping> mappings, out List<string> notes)
        {
            notes = new List<string>();
            JsonNode? root;
            try { root = JsonNode.Parse(outputJson); }
            catch (JsonException) { notes.Add("Field mappings were not applied: the output is not JSON."); return outputJson; }
            if (root is not JsonObject)
            { notes.Add("Field mappings were not applied: the output is not a JSON object."); return outputJson; }

            var segments = Hl7SourcePath.Index(originalHl7);
            int applied = 0;
            foreach (var m in mappings)
            {
                var label = (m.SourceField ?? "") + " → " + (m.TargetField ?? "");
                // Rows whose source is the client's own XML path (Patient/MRN) belong to XML input and are not HL7 paths.
                if (!System.Text.RegularExpressions.Regex.IsMatch(m.SourceField ?? "", @"^\s*[A-Za-z0-9]{3}[.\-]\d+")) continue;
                var src = Hl7SourcePath.Get(segments, m.SourceField);
                if (src == null) { notes.Add("Mapping " + label + ": the source field is not a valid HL7 path such as PID.5.1."); continue; }

                var value = MappingRules.Apply(src, m.TransformRule, out var problems);
                foreach (var pr in problems) notes.Add("Mapping " + label + ": " + pr);
                if (string.IsNullOrEmpty(value)) continue;   // nothing to write; never blank out an existing field

                if (JsonTargetPath.TrySet(root, m.TargetField, value, out var err)) applied++;
                else notes.Add("Mapping " + label + ": " + err + ".");
            }
            if (applied == 0 && notes.Count == 0) return outputJson;
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
    }
}
