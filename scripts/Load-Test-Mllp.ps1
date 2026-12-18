<#
.SYNOPSIS
  Sends many HL7 ADT^A01 messages to a CareConnect MLLP channel over several connections and reports
  throughput, latency and how many were acknowledged.

.DESCRIPTION
  Each message has a unique control id (MSH-10), so the duplicate guard accepts it. Use a TEST channel:
  every message creates a real log row. The messages contain made-up data only.
  Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
  .\Load-Test-Mllp.ps1 -Port 2575 -Messages 2000 -Connections 10

.EXAMPLE
  # realistic mix: ADT, ORU, ORM, SIU and DFT in rotation, each ORU carrying 40 results
  .\Load-Test-Mllp.ps1 -Port 2575 -Messages 5000 -Connections 10 -Mix -ResultsPerOru 40
#>
param(
    [string]$ServerHost = '127.0.0.1',
    [int]$Port = 2575,
    [int]$Messages = 1000,
    [int]$Connections = 10,
    [int]$MaxP95Ms = 0,          # optional: exit with an error when the 95th percentile is slower than this
    [switch]$Mix,                 # rotate ADT, ORU, ORM, SIU, DFT instead of ADT only (the channel must accept them)
    [int]$ResultsPerOru = 5,      # OBX lines in each ORU (use 40-100 to test large result messages)
    [double]$MinAckPercent = 99.9 # exit with an error when fewer than this percent are acknowledged with AA
)

$ErrorActionPreference = 'Stop'
if ($Messages -lt 1 -or $Connections -lt 1) { throw 'Messages and Connections must be at least 1.' }
if ($Connections -gt $Messages) { $Connections = $Messages }

$src = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public class MllpLoadResult
{
    public int Sent;
    public int Aa;
    public int Rejected;
    public int Errors;
    public double Seconds;
    public List<double> LatenciesMs = new List<double>();
    public List<string> FirstProblems = new List<string>();
    public Dictionary<string, int[]> ByType = new Dictionary<string, int[]>(); // type -> {sent, aa}
}

public static class MllpLoad
{
    public static string Build(string type, int n, string id, string ts, int obx)
    {
        string pid = "PID|1||LT" + n.ToString("D6") + "^^^TEST^MR||LOAD^TEST||19800101|M\r";
        string msh = "MSH|^~\\&|LOADTEST|TEST|CARECONNECT|CC|" + ts + "||" + type + "|" + id + "|P|2.5.1\r";
        string o = "O" + n;
        if (type.StartsWith("ORU"))
        {
            var sb = new StringBuilder(msh + pid + "OBR|1|P" + o + "|F" + o + "|CBC^Complete Blood Count^L|||" + ts + "\r");
            for (int i = 1; i <= obx; i++) sb.Append("OBX|" + i + "|NM|T" + i + "^Test " + i + "^L||" + (i * 3) + "|mg/dL|1-100|N|||F\r");
            return sb.ToString();
        }
        if (type.StartsWith("ORM")) return msh + pid + "PV1|1|O\rORC|NW|P" + o + "||||||" + ts + "\rOBR|1|P" + o + "||GLU^Glucose^L|||" + ts + "\r";
        if (type.StartsWith("SIU")) return msh + "SCH|" + n + "|" + n + "||||ROUTINE^Routine|Checkup||||^^30^" + ts + "^" + ts + "|||||||||||||||Booked\r" + pid + "RGS|1|A\rAIS|1|A|99213^Office Visit^L|" + ts + "|||30|m\r";
        if (type.StartsWith("DFT")) return msh + "EVN|P03|" + ts + "\r" + pid + "PV1|1|O\rFT1|1|||" + ts + "|" + ts + "|CG|99213^Office Visit^CPT||1|125.00\r";
        return msh.Replace(type, "ADT^A01") + "EVN|A01|" + ts + "\r" + pid + "PV1|1|O\r";
    }

    public static MllpLoadResult Run(string host, int port, int total, int connections, string runId, bool mix, int obx)
    {
        var res = new MllpLoadResult();
        object gate = new object();
        int next = 0;
        var sw = Stopwatch.StartNew();
        var tasks = new List<Task>();
        for (int c = 0; c < connections; c++)
        {
            tasks.Add(Task.Run((Action)delegate
            {
                TcpClient cl = null;
                NetworkStream ns = null;
                try
                {
                    cl = new TcpClient();
                    cl.NoDelay = true;
                    cl.ReceiveTimeout = 15000;
                    cl.SendTimeout = 15000;
                    cl.Connect(host, port);
                    ns = cl.GetStream();
                    while (true)
                    {
                        int n = Interlocked.Increment(ref next);
                        if (n > total) break;
                        string id = "LT" + runId + "-" + n;
                        string ts = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                        string[] kinds = new string[] { "ADT^A01", "ORU^R01", "ORM^O01", "SIU^S12", "DFT^P03" };
                        string kind = mix ? kinds[(n - 1) % kinds.Length] : "ADT^A01";
                        string hl7 = Build(kind, n, id, ts, obx);
                        byte[] payload = Encoding.UTF8.GetBytes("\u000b" + hl7 + "\u001c\r");
                        var t0 = Stopwatch.StartNew();
                        ns.Write(payload, 0, payload.Length);
                        var buf = new byte[4096];
                        var sb = new StringBuilder();
                        bool done = false;
                        while (!done)
                        {
                            int r = ns.Read(buf, 0, buf.Length);
                            if (r <= 0) throw new Exception("the server closed the connection");
                            sb.Append(Encoding.UTF8.GetString(buf, 0, r));
                            if (sb.ToString().IndexOf('\u001c') >= 0) done = true;
                        }
                        t0.Stop();
                        string ack = sb.ToString();
                        lock (gate)
                        {
                            res.Sent++;
                            int[] bt; if (!res.ByType.TryGetValue(kind, out bt)) { bt = new int[2]; res.ByType[kind] = bt; }
                            bt[0]++;
                            res.LatenciesMs.Add(t0.Elapsed.TotalMilliseconds);
                            if (ack.Contains("MSA|AA")) { res.Aa++; bt[1]++; }
                            else
                            {
                                res.Rejected++;
                                if (res.FirstProblems.Count < 5) res.FirstProblems.Add(id + " not accepted: " + ack.Replace("\r", " ").Replace("\u000b", "").Replace("\u001c", "").Trim());
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        res.Errors++;
                        if (res.FirstProblems.Count < 5) res.FirstProblems.Add("connection failed: " + ex.Message);
                    }
                }
                finally
                {
                    if (ns != null) ns.Dispose();
                    if (cl != null) cl.Close();
                }
            }));
        }
        Task.WaitAll(tasks.ToArray());
        sw.Stop();
        res.Seconds = sw.Elapsed.TotalSeconds;
        return res;
    }
}
'@

if (-not ('MllpLoad' -as [type])) { Add-Type -TypeDefinition $src -Language CSharp }

$runId = (Get-Date).ToString('HHmmss')
Write-Host "Sending $Messages $(if ($Mix) { 'mixed-type ' })messages over $Connections connection(s) to ${ServerHost}:$Port ..." -ForegroundColor Cyan
$r = [MllpLoad]::Run($ServerHost, $Port, $Messages, $Connections, $runId, [bool]$Mix, $ResultsPerOru)

$lat = @($r.LatenciesMs | Sort-Object)
function Pct([double[]]$a, [double]$p) {
    if ($a.Count -eq 0) { return 0 }
    $i = [math]::Min($a.Count - 1, [math]::Max(0, [int][math]::Ceiling($p / 100 * $a.Count) - 1))
    return $a[$i]
}
$avg = if ($lat.Count) { ($lat | Measure-Object -Average).Average } else { 0 }
$p95 = Pct $lat 95
$ackPct = if ($Messages) { 100.0 * $r.Aa / $Messages } else { 0 }
$notSent = $Messages - $r.Sent

Write-Host ''
Write-Host ('Messages asked for : {0}' -f $Messages)
Write-Host ('Acknowledged (AA)  : {0}  ({1:N2} %)' -f $r.Aa, $ackPct)
Write-Host ('Refused (AE/AR)    : {0}' -f $r.Rejected)
Write-Host ('Not sent / failed  : {0}   (connection errors: {1})' -f $notSent, $r.Errors)
Write-Host ('Time               : {0:N1} s   =>  {1:N0} messages/second' -f $r.Seconds, $(if ($r.Seconds -gt 0) { $r.Sent / $r.Seconds } else { 0 }))
Write-Host ('Latency (ms)       : avg {0:N1}   p50 {1:N1}   p95 {2:N1}   p99 {3:N1}   max {4:N1}' -f $avg, (Pct $lat 50), $p95, (Pct $lat 99), $(if ($lat.Count) { $lat[-1] } else { 0 }))
if ($Mix) { foreach ($k in ($r.ByType.Keys | Sort-Object)) { Write-Host ('  {0,-8} sent {1,6}   AA {2,6}' -f $k, $r.ByType[$k][0], $r.ByType[$k][1]) } }
foreach ($p in $r.FirstProblems) { Write-Host "  ! $p" -ForegroundColor Yellow }

$fail = $false
if ($ackPct -lt $MinAckPercent) { Write-Host "FAIL: only $([math]::Round($ackPct,2)) % acknowledged (need $MinAckPercent %)." -ForegroundColor Red; $fail = $true }
if ($MaxP95Ms -gt 0 -and $p95 -gt $MaxP95Ms) { Write-Host "FAIL: p95 latency $([math]::Round($p95,1)) ms is above $MaxP95Ms ms." -ForegroundColor Red; $fail = $true }
if ($fail) { exit 1 }
Write-Host 'PASS' -ForegroundColor Green
