<#
.SYNOPSIS
  Load test for FolderWatch channels. Drops many HL7 files into each message type's inbound folder, waits until
  CareConnect has picked them all up, then counts what arrived in the outbound / error folders.

.DESCRIPTION
  For every type it copies the matching file from Samples\HL7 N times, each with a fresh control id (MSH-10),
  into <Root>\InBound\<TYPE>, then polls until the inbound folder is empty (or -TimeoutSeconds passes).
  It reports per type: files sent, files in outbound, files in errors, seconds taken and files per second.
  Use a TEST setup: one FolderWatch channel per type (Active), inbound <Root>\InBound\<TYPE>,
  outbound <Root>\outBound\<TYPE>, errors <Root>\errors\<TYPE>. ADT may use <Root>\InBound itself (pass -AdtInRoot).
  Made-up data only.

.EXAMPLE
  .\Load-Test-Folders.ps1 -Root D:\UpenderPort -Types ADT,SIU,DFT,ORU,MFN -Count 100
#>
param(
    [string]$Root = 'D:\UpenderPort',
    [string[]]$Types = @('ADT','SIU','DFT','ORU','MFN'),
    [int]$Count = 50,
    [int]$TimeoutSeconds = 600,
    [switch]$AdtInRoot,
    [string]$SamplesDir = (Join-Path $PSScriptRoot '..\Samples\HL7')
)
$ErrorActionPreference = 'Stop'
$sample = @{ ADT='ADT_A01_Admit'; SIU='SIU_S12_Schedule'; DFT='DFT_P03_Charge'; ORU='ORU_R01_Results'; MFN='MFN_M02_Staff'; BAR='BAR_P01_Billing'; ORM='ORM_O01_Order'; OML='OML_O21_LabOrder' }
$run = (Get-Date).ToString('HHmmss')
$rows = @()

foreach ($t in $Types) {
    if (-not $sample.ContainsKey($t)) { Write-Host "Unknown type $t" -ForegroundColor Red; continue }
    $inb = if ($t -eq 'ADT' -and $AdtInRoot) { Join-Path $Root 'InBound' } else { Join-Path $Root "InBound\$t" }
    $outb = Join-Path $Root "outBound\$t"; $err = Join-Path $Root "errors\$t"
    if (-not (Test-Path $inb)) { Write-Host "[$t] inbound folder missing: $inb  (create the channel first)" -ForegroundColor Red; continue }
    $text = [IO.File]::ReadAllText((Join-Path $SamplesDir "$($sample[$t]).hl7"))
    $outBefore = if (Test-Path $outb) { @(Get-ChildItem $outb -File).Count } else { 0 }
    $errBefore = if (Test-Path $err)  { @(Get-ChildItem $err  -File).Count } else { 0 }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 1; $i -le $Count; $i++) {
        $body = [regex]::Replace($text, '\|MSG\d+\|', "|LF$run-$t-$i|", 1)
        [IO.File]::WriteAllText((Join-Path $inb "LF$run-$t-$i.hl7"), $body)
    }
    Write-Host "[$t] dropped $Count files, waiting for CareConnect ..." -ForegroundColor Cyan
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $left = @(Get-ChildItem $inb -File -Filter "LF$run-$t-*").Count
        if ($left -eq 0) { break }
        Start-Sleep -Seconds 2
    }
    $secs = $sw.Elapsed.TotalSeconds
    Start-Sleep -Seconds 2
    $left = @(Get-ChildItem $inb -File -Filter "LF$run-$t-*").Count
    $outNew = if (Test-Path $outb) { @(Get-ChildItem $outb -File).Count - $outBefore } else { 0 }
    $errNew = if (Test-Path $err)  { @(Get-ChildItem $err  -File).Count - $errBefore } else { 0 }
    $rows += [pscustomobject]@{ Type=$t; Sent=$Count; Outbound=$outNew; Errors=$errNew; StillInbound=$left; Seconds=[math]::Round($secs,1); PerSecond=[math]::Round($Count/[math]::Max($secs,0.1),2) }
}
$rows | Format-Table -AutoSize
$bad = @($rows | Where-Object { $_.Outbound -lt $_.Sent -or $_.StillInbound -gt 0 })
if ($bad.Count) { Write-Host 'FAIL: some files were not delivered to outbound (see Errors / StillInbound).' -ForegroundColor Red; exit 1 }
Write-Host 'PASS: every file reached outbound.' -ForegroundColor Green
