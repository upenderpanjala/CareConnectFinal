<#
 Setup-SftpServer.ps1  -  local SFTP server for CareConnect (Windows OpenSSH)

 Creates an SFTP server on its OWN port (default 2222, not the CareConnect web port)
 whose root folder lives on D:. Senders can push files to it, and the CareConnect
 SFTP channel polls the same folder.

 Run once, in an elevated (Administrator) PowerShell:
     .\Setup-SftpServer.ps1
     .\Setup-SftpServer.ps1 -Root "D:\CareConnectSFTP" -Port 2222 -User ccsftp

 Then create a CareConnect channel:  Source Protocol = SFTP
     Host = localhost    Port = 2222    User = ccsftp    Password = (the one you typed)
     Inbound = /inbound  Processed = /processed  Errors = /errors  Outbound = /outbound
 (paths are relative to the chroot, so "/inbound" means D:\CareConnectSFTP\inbound)
#>
param(
    [string]$Root = "D:\CareConnectSFTP",
    [int]   $Port = 2222,
    [string]$User = "ccsftp"
)

$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
           ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Run this script from an elevated (Administrator) PowerShell." }

if (-not (Test-Path (Split-Path $Root -Qualifier))) { throw "Drive $(Split-Path $Root -Qualifier) not found." }

# 1. OpenSSH Server
$cap = Get-WindowsCapability -Online -Name "OpenSSH.Server*" | Select-Object -First 1
if ($cap.State -ne "Installed") {
    Write-Host "Installing OpenSSH Server..."
    Add-WindowsCapability -Online -Name $cap.Name | Out-Null
}

# 2. Folders on D:
foreach ($d in "inbound","processed","errors","outbound") {
    New-Item -ItemType Directory -Force -Path (Join-Path $Root $d) | Out-Null
}

# 3. Local user (skip if it exists)
if (-not (Get-LocalUser -Name $User -ErrorAction SilentlyContinue)) {
    $pw = Read-Host "Choose a password for SFTP user '$User'" -AsSecureString
    New-LocalUser -Name $User -Password $pw -PasswordNeverExpires -UserMayNotChangePassword `
                  -Description "CareConnect SFTP user" | Out-Null
} else {
    Write-Host "User '$User' already exists - keeping its password."
}

# 4. Permissions. OpenSSH requires the chroot root to be admin-owned and not writable
#    by the user; the user gets Modify on the sub-folders only.
icacls $Root /inheritance:r | Out-Null
icacls $Root /grant "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" "${User}:(RX)" | Out-Null
foreach ($d in "inbound","processed","errors","outbound") {
    icacls (Join-Path $Root $d) /grant "${User}:(OI)(CI)M" | Out-Null
}

# 5. sshd_config (backed up once). The Match block must be last in the file.
$cfg = "$env:ProgramData\ssh\sshd_config"
if (-not (Test-Path $cfg)) { Start-Service sshd; Stop-Service sshd }   # first start generates it
if (-not (Test-Path "$cfg.careconnect.bak")) { Copy-Item $cfg "$cfg.careconnect.bak" }

$lines = Get-Content $cfg
$marker = "# --- CareConnect SFTP ---"
$idx = [Array]::IndexOf($lines, $marker)
if ($idx -ge 0) { $lines = $lines[0..($idx-1)] }                     # re-run: drop our old block
$lines = $lines | Where-Object { $_ -notmatch "^\s*Port\s+\d+" }      # drop explicit Port lines
$lines = ,"Port $Port" + $lines
$lines += $marker
$lines += "Match User $User"
$lines += "    ChrootDirectory $Root"
$lines += "    ForceCommand internal-sftp"
$lines += "    AllowTcpForwarding no"
$lines += "    X11Forwarding no"
$lines += "    PasswordAuthentication yes"
Set-Content -Path $cfg -Value $lines -Encoding ascii

# 6. Firewall + service
if (-not (Get-NetFirewallRule -DisplayName "CareConnect SFTP ($Port)" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "CareConnect SFTP ($Port)" -Direction Inbound `
        -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}
Set-Service -Name sshd -StartupType Automatic
Restart-Service sshd

Write-Host ""
Write-Host "SFTP server ready on port $Port, root $Root"
Write-Host "Test:  sftp -P $Port $User@localhost"
