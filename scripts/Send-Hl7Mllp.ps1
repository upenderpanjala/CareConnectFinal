<#
 Send-Hl7Mllp.ps1 - send one HL7 v2 message to an MLLP port (tests CareConnect's INBOUND listener).

   .\Send-Hl7Mllp.ps1 -Port 6661                         # built-in sample ADT^A01
   .\Send-Hl7Mllp.ps1 -Port 6661 -File D:\test\msg.hl7
   .\Send-Hl7Mllp.ps1 -HostName 203.0.113.5 -Port 6661 -Tls            # TLS (validates certificate)
   .\Send-Hl7Mllp.ps1 -Port 6661 -Tls -SkipCertCheck                   # TLS with a self-signed cert (test only)

 Prints the ACK. Then check CareConnect > Monitoring for the message.
#>
param(
    [string]$HostName = "localhost",
    [int]   $Port = 6661,
    [string]$File,
    [switch]$Tls,
    [switch]$SkipCertCheck
)

$ts = Get-Date -Format yyyyMMddHHmmss
$text = if ($File) { (Get-Content -Raw $File) } else {
    "MSH|^~\&|TESTSND|TESTFAC|CareConnect|CC|$ts||ADT^A01|MSG$ts|P|2.5`r" +
    "EVN|A01|$ts`r" +
    "PID|1||MRN1001^^^HOSP^MR||Doe^John^A||19800101|M|||1 Main St^^Albany^NY^12207||5185551234`r" +
    "PV1|1|I|ICU^101^1||||1234^Smith^Jane|||||||||||V1001"
}
$text = ($text -replace "`r`n", "`r" -replace "`n", "`r").TrimEnd("`r") + "`r"

$client = [System.Net.Sockets.TcpClient]::new()
$client.Connect($HostName, $Port)
$stream = $client.GetStream()
if ($Tls) {
    $cb = if ($SkipCertCheck) { [System.Net.Security.RemoteCertificateValidationCallback]{ $true } } else { $null }
    $ssl = [System.Net.Security.SslStream]::new($stream, $false, $cb)
    $ssl.AuthenticateAsClient($HostName)
    $stream = $ssl
}

$bytes = [byte[]](,0x0B + [Text.Encoding]::UTF8.GetBytes($text) + 0x1C + 0x0D)
$stream.Write($bytes, 0, $bytes.Length); $stream.Flush()

$buf = New-Object System.Collections.Generic.List[byte]; $prev = 0; $started = $false
$stream.ReadTimeout = 30000
while ($true) {
    $b = $stream.ReadByte()
    if ($b -lt 0) { break }
    if (-not $started) { $started = ($b -eq 0x0B); continue }
    if ($prev -eq 0x1C -and $b -eq 0x0D) { $buf.RemoveAt($buf.Count - 1); break }
    $buf.Add([byte]$b); $prev = $b
}
Write-Host "ACK:"
Write-Host (([Text.Encoding]::UTF8.GetString($buf.ToArray())) -replace "`r", "`n")
$client.Close()
