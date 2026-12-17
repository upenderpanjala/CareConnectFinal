<#
 Test-Delivery-EndToEnd.ps1 - end-to-end delivery check against a real receiver.

 What it does, for every file in Samples\HL7:
   1. sends the message to a channel's MLLP listener (so the full engine runs: parse, map, transform),
   2. checks the ACK says AA,
   3. asks the receiver what it got (CareConnect's built-in echo receiver keeps the last 50 calls at /history),
   4. checks the received text contains the patient or order id from the sample.

 Setup (once, in CareConnect):
   - Create a channel: Source = MLLP on port 6661 (any free port), Output = JSON or FHIR R4.
   - Destination = HTTP POST to http://localhost:5999/echo  (the echo receiver runs inside CareConnect).
   - Set the channel Active.
 Run:
   .\Test-Delivery-EndToEnd.ps1 -Port 6661
   .\Test-Delivery-EndToEnd.ps1 -Port 6661 -EchoUrl http://localhost:5999
 Exit code 0 = every sample was acknowledged AA and arrived. 1 = something failed (listed below).
 Duplicate control IDs are rejected by CareConnect, so each send gets a fresh control ID.
#>
param(
    [string]$HostName = "localhost",
    [int]   $Port = 6661,
    [string]$EchoUrl = "http://localhost:5999",
    [string]$SamplesDir = (Join-Path $PSScriptRoot "..\Samples\HL7"),
    [int]   $WaitSeconds = 5
)

function Send-Mllp([string]$text) {
    $c = New-Object System.Net.Sockets.TcpClient
    $c.Connect($HostName, $Port)
    $s = $c.GetStream(); $s.ReadTimeout = 15000
    $framed = [byte[]](@(0x0B) + [System.Text.Encoding]::UTF8.GetBytes($text) + @(0x1C, 0x0D))
    $s.Write($framed, 0, $framed.Length)
    $buf = New-Object byte[] 8192; $n = $s.Read($buf, 0, $buf.Length); $c.Close()
    [System.Text.Encoding]::UTF8.GetString($buf, 0, $n)
}

$fails = @(); $n = 0
foreach ($f in Get-ChildItem $SamplesDir -Filter *.hl7 | Sort-Object Name) {
    $n++
    $ts = Get-Date -Format yyyyMMddHHmmssfff
    $raw = (Get-Content -Raw $f.FullName) -replace "`r?`n", "`r"
    $lines = $raw.Split("`r") | Where-Object { $_ -ne "" }
    $msh = $lines[0].Split("|"); $msh[9] = "E2E$ts$n"; $lines[0] = $msh -join "|"
    $msg = ($lines -join "`r") + "`r"

    # a value that must survive: PID-3.1 (patient id) or, for messages without PID, the first order/staff id
    $pid = $lines | Where-Object { $_ -like "PID|*" } | Select-Object -First 1
    $needle = $null
    if ($pid) { $needle = $pid.Split("|")[3].Split("^")[0] }
    if (-not $needle) { $needle = $lines[1].Split("|")[2].Split("^")[0] }

    try { $ack = Send-Mllp $msg } catch { $fails += "$($f.Name): could not send - $($_.Exception.Message)"; continue }
    if ($ack -notmatch "MSA\|AA") { $fails += "$($f.Name): not acknowledged AA. Reply: $($ack -replace "`r", ' / ')"; continue }

    $deadline = (Get-Date).AddSeconds($WaitSeconds); $seen = $false
    while ((Get-Date) -lt $deadline -and -not $seen) {
        try {
            $hist = Invoke-RestMethod "$EchoUrl/history"
            $seen = [bool]($hist | Where-Object { $_.Preview -like "*$needle*" } | Select-Object -First 1)
        } catch { }
        if (-not $seen) { Start-Sleep -Milliseconds 500 }
    }
    if ($seen) { Write-Host ("PASS {0,-28} acknowledged AA and '{1}' arrived at the receiver" -f $f.Name, $needle) }
    else { $fails += "$($f.Name): acknowledged AA but '$needle' never reached $EchoUrl/history" }
}

if ($fails.Count) { Write-Host ""; $fails | ForEach-Object { Write-Host "FAIL $_" -ForegroundColor Red }; exit 1 }
Write-Host "`nAll $n samples delivered." -ForegroundColor Green; exit 0
