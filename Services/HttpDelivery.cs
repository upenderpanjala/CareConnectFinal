using CareConnect.Models;
using System.Net.Http;
using System.Text;

namespace CareConnect.Services
{
    /// <summary>Builds the outbound HTTP request for a channel's HTTP destination.</summary>
    public static class HttpDelivery
    {
        public static string ExtFor(string fmt) => fmt switch
        {
            "FHIRR4" or "JSON" => "json", "SQL" => "sql", "XML" => "xml", _ => "hl7"
        };
        public static string MediaFor(string fmt) => fmt switch
        {
            "FHIRR4" => "application/fhir+json", "JSON" => "application/json", "XML" => "application/xml", _ => "text/plain"
        };

        /// <summary>The Authorization-style header value for a stored token ("Bearer x" unless the client typed a full value).</summary>
        public static void AddAuth(HttpRequestMessage req, string? headerName, string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            var hn = string.IsNullOrWhiteSpace(headerName) ? "Authorization" : headerName.Trim();
            var hv = hn.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && !token.Contains(' ')
                ? "Bearer " + token.Trim() : token.Trim();
            req.Headers.TryAddWithoutValidation(hn, hv);
        }

        /// <summary>
        /// HttpPost destination: message goes in the Body, as a form Parameter, or as an uploaded File.
        /// HttpGet destination: message goes in the query string as a Parameter.
        /// </summary>
        public static HttpRequestMessage Build(HL7Channel ch, string payload, string outputFormat, string? token)
        {
            var url   = (ch.DestinationUrl ?? "").Trim();
            var mode  = string.IsNullOrWhiteSpace(ch.DestHttpBodyMode) ? "Body" : ch.DestHttpBodyMode.Trim();
            var param = string.IsNullOrWhiteSpace(ch.DestHttpParamName) ? (mode == "File" ? "file" : "message") : ch.DestHttpParamName.Trim();
            HttpRequestMessage req;
            if (ch.DestProtocol == TransportProtocol.HttpGet)
            {
                var full = url + (url.Contains('?') ? "&" : "?") + Uri.EscapeDataString(param) + "=" + Uri.EscapeDataString(payload);
                if (full.Length > 7500)
                    throw new InvalidOperationException("Message is too large for an HTTP GET. Use HttpPost for the destination.");
                req = new HttpRequestMessage(HttpMethod.Get, full);
            }
            else
            {
                req = new HttpRequestMessage(HttpMethod.Post, url);
                if (mode == "Parameter")
                    req.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>(param, payload) });
                else if (mode == "File")
                {
                    var mp = new MultipartFormDataContent();
                    mp.Add(new StringContent(payload, Encoding.UTF8, MediaFor(outputFormat)), param,
                           $"message_{DateTime.UtcNow:yyyyMMddHHmmssfff}.{ExtFor(outputFormat)}");
                    req.Content = mp;
                }
                else
                    req.Content = new StringContent(payload, Encoding.UTF8, MediaFor(outputFormat));
            }
            AddAuth(req, ch.DestHttpAuthHeader, token);
            return req;
        }
    }
}
