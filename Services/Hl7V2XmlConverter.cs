using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CareConnect.Services
{
    /// <summary>
    /// Converts HL7 v2 XML (the urn:hl7-org:v2xml encoding, or any client variant of it)
    /// into standard pipe-delimited HL7 v2 (ER7), so it runs through the same, already
    /// proven HL7 v2 path as MLLP / .hl7 input — no per-client mapping table needed.
    ///
    /// Tolerates what clients actually send:
    ///   • any root element name (ADT_A01, SIU_S12, HL7Message, Root, ...) or none at all
    ///     (several top-level segments are wrapped before parsing)
    ///   • any namespace or prefix (matching is on local names only)
    ///   • segment groups (SIU_S12.RESOURCES, ADT_A01.INSURANCE, ...) at any depth
    ///   • a leading byte-order mark
    /// Detection keys on the message header (MSH with MSH.9), never on the root.
    /// </summary>
    public static class Hl7V2XmlConverter
    {
        private static readonly Regex SegmentName = new(@"^[A-Z][A-Z0-9]{2}$", RegexOptions.Compiled);
        private static readonly Regex TrailingNumber = new(@"\.(\d+)$", RegexOptions.Compiled);

        /// <summary>
        /// Returns true and the ER7 text when <paramref name="input"/> is HL7 v2 XML.
        /// Returns false (and leaves the caller's input alone) for ProPM XML, other XML,
        /// pipe HL7, JSON or anything that does not parse.
        /// </summary>
        public static bool TryConvertToEr7(string? input, out string er7)
        {
            er7 = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return false;

            var text = input.TrimStart('﻿', '​').Trim();
            if (!text.StartsWith("<", StringComparison.Ordinal)) return false;
            // Cheap pre-check before parsing: a v2 XML message must carry an MSH.9 element.
            if (text.IndexOf("MSH.9", StringComparison.Ordinal) < 0) return false;

            var root = ParseLenient(text);
            if (root == null) return false;

            var msh = root.DescendantsAndSelf().FirstOrDefault(e => e.Name.LocalName == "MSH");
            if (msh == null || Child(msh, "MSH.9") == null) return false;

            // Encoding characters come from the message itself (MSH-1 / MSH-2).
            var fieldSep = FirstChar(Child(msh, "MSH.1")?.Value, '|');
            var enc = (Child(msh, "MSH.2")?.Value ?? "").Trim();
            if (enc.Length < 4) enc = "^~\\&";
            var compSep = enc[0];
            var repSep = enc[1];
            var escChar = enc[2];
            var subSep = enc[3];

            var segments = root.DescendantsAndSelf()
                               .Where(IsSegment)
                               .ToList();
            if (segments.Count == 0 || segments[0].Name.LocalName != "MSH")
            {
                // MSH must come first in ER7; move it there if the client ordered differently.
                segments.Remove(msh);
                segments.Insert(0, msh);
            }

            string Escape(string v)
            {
                if (string.IsNullOrEmpty(v)) return "";
                var sb = new StringBuilder(v.Length);
                foreach (var ch in v)
                {
                    if (ch == escChar) sb.Append(escChar).Append('E').Append(escChar);
                    else if (ch == fieldSep) sb.Append(escChar).Append('F').Append(escChar);
                    else if (ch == compSep) sb.Append(escChar).Append('S').Append(escChar);
                    else if (ch == subSep) sb.Append(escChar).Append('T').Append(escChar);
                    else if (ch == repSep) sb.Append(escChar).Append('R').Append(escChar);
                    else if (ch == '\r' || ch == '\n') sb.Append(' ');
                    else sb.Append(ch);
                }
                return sb.ToString();
            }

            // <CX.4><HD.1>MEMORIAL</HD.1></CX.4>  ->  "MEMORIAL" (sub-components joined by &)
            string Component(XElement comp)
            {
                if (!comp.HasElements) return Escape(comp.Value.Trim());
                return JoinByPosition(comp.Elements(), e => Escape(e.Value.Trim()), subSep);
            }

            // One repetition of a field: plain value or components joined by ^
            string Repetition(XElement field)
            {
                if (!field.HasElements) return Escape(field.Value.Trim());
                return JoinByPosition(field.Elements(), Component, compSep);
            }

            var lines = new List<string>(segments.Count);
            foreach (var seg in segments)
            {
                var name = seg.Name.LocalName;
                var byField = new SortedDictionary<int, List<XElement>>();
                foreach (var f in seg.Elements())
                {
                    var n = FieldNumber(name, f.Name.LocalName);
                    if (n <= 0) continue;
                    if (!byField.TryGetValue(n, out var reps)) byField[n] = reps = new List<XElement>();
                    reps.Add(f);   // same element repeated = HL7 repetition (~)
                }

                var max = byField.Count == 0 ? 0 : byField.Keys.Max();
                var sb = new StringBuilder(name);
                if (name == "MSH")
                {
                    // MSH-1 is the separator itself and MSH-2 the encoding characters (never escaped).
                    sb.Append(fieldSep).Append(enc);
                    for (int i = 3; i <= max; i++)
                        sb.Append(fieldSep).Append(FieldText(byField, i, Repetition, repSep));
                }
                else
                {
                    for (int i = 1; i <= max; i++)
                        sb.Append(fieldSep).Append(FieldText(byField, i, Repetition, repSep));
                }
                lines.Add(sb.ToString());
            }

            er7 = string.Join("\r", lines) + "\r";
            return true;
        }

        /// <summary>True when the text looks like HL7 v2 XML (MSH with MSH.9), whatever its root.</summary>
        public static bool IsHl7V2Xml(string? input) => TryConvertToEr7(input, out _);

        // ── helpers ────────────────────────────────────────────────────────

        /// <summary>Parse XML safely (no DTD); wrap several top-level elements in &lt;Root&gt; when needed.</summary>
        private static XElement? ParseLenient(string text)
        {
            var doc = SafeParse(text);
            if (doc?.Root != null) return doc.Root;

            var decl = Regex.Match(text, @"^<\?xml[^>]*\?>");
            var body = decl.Success ? text[decl.Length..] : text;
            doc = SafeParse("<Root>" + body + "</Root>");
            return doc?.Root;
        }

        private static XDocument? SafeParse(string text)
        {
            try
            {
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using var xr = XmlReader.Create(new StringReader(text), settings);
                return XDocument.Load(xr);
            }
            catch { return null; }
        }

        /// <summary>A segment is a 3-character element whose children are named SEG.n (or that is empty).</summary>
        private static bool IsSegment(XElement e)
        {
            var name = e.Name.LocalName;
            if (!SegmentName.IsMatch(name)) return false;
            var kids = e.Elements().ToList();
            return kids.Count == 0 || kids.All(k => FieldNumber(name, k.Name.LocalName) > 0);
        }

        private static int FieldNumber(string segment, string localName)
        {
            if (!localName.StartsWith(segment + ".", StringComparison.Ordinal)) return -1;
            return int.TryParse(localName[(segment.Length + 1)..], out var n) ? n : -1;
        }

        private static string FieldText(SortedDictionary<int, List<XElement>> byField, int n,
                                        Func<XElement, string> repetition, char repSep)
            => byField.TryGetValue(n, out var reps) ? string.Join(repSep, reps.Select(repetition)) : "";

        /// <summary>Joins children by their trailing number (XPN.1, XPN.3 → "a^^c"); trailing blanks dropped.</summary>
        private static string JoinByPosition(IEnumerable<XElement> children, Func<XElement, string> text, char sep)
        {
            var byPos = new SortedDictionary<int, string>();
            int next = 1;
            foreach (var c in children)
            {
                var m = TrailingNumber.Match(c.Name.LocalName);
                var pos = m.Success ? int.Parse(m.Groups[1].Value) : next;
                next = pos + 1;
                byPos[pos] = byPos.TryGetValue(pos, out var existing) ? existing + text(c) : text(c);
            }
            if (byPos.Count == 0) return "";
            var max = byPos.Keys.Max();
            var parts = new string[max];
            for (int i = 1; i <= max; i++) parts[i - 1] = byPos.TryGetValue(i, out var v) ? v : "";
            return string.Join(sep, parts).TrimEnd(sep);
        }

        private static XElement? Child(XElement parent, string localName) =>
            parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

        private static char FirstChar(string? s, char fallback)
        {
            var t = (s ?? "").Trim();
            return t.Length > 0 ? t[0] : fallback;
        }
    }
}
