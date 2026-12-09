<#
 Start-MllpTestListener.ps1 - tiny MLLP receiver for testing CareConnect's OUTBOUND delivery.
 Accepts MLLP-framed HL7 messages on a port, prints them, and replies with an AA ACK.

   .\Start-MllpTestListener.ps1 -Port 6700
   .\Start-MllpTestListener.ps1 -Port 6700 -Nack      # reply AE to test failure handling

 Then create a CareConnect channel with Destination protocol = MLLP, Destination = localhost:6700,
 Output format = HL7 v2. Stop with Ctrl+C.
#>
param([int]$Port = 6700, [switch]$Nack)

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, $Port)
$listener.Start()
Write-Host "MLLP test listener on port $Port (reply: $(if($Nack){'AE'}else{'AA'})). Ctrl+C to stop."
try {
    while ($true) {
        $client = $listener.AcceptTcpClient()
        $stream = $client.GetStream()
        $buf = New-Object System.Collections.Generic.List[byte]
        $prev = 0; $started = $false
        while ($client.Connected) {
            $b = $stream.ReadByte()
            if ($b -lt 0) { break }
            if (-not $started) { if ($b -eq 0x0B) { $started = $true; $buf.Clear() }; continue }
            if ($prev -eq 0x1C -and $b -eq 0x0D) {
                $buf.RemoveAt($buf.Count - 1)
                $msg = [Text.Encoding]::UTF8.GetString($buf.ToArray())
                Write-Host "`n--- received $(Get-Date -Format T) ---"
                Write-Host ($msg -replace "`r", "`n")
                $ctrl = ($msg -split "`r")[0].Split('|')[9]
                $code = if ($Nack) { 'AE' } else { 'AA' }
                $ack  = "MSH|^~\&|TESTRCV|TEST|CareConnect|CC|$(Get-Date -Format yyyyMMddHHmmss)||ACK|ACK$ctrl|P|2.5.1`rMSA|$code|$ctrl`r"
                $bytes = [byte[]](,0x0B + [Text.Encoding]::UTF8.GetBytes($ack) + 0x1C + 0x0D)
                $stream.Write($bytes, 0, $bytes.Length); $stream.Flush()
                $started = $false; $prev = 0; continue
            }
            $buf.Add([byte]$b); $prev = $b
        }
        $client.Close()
    }
} finally { $listener.Stop() }
