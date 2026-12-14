<#
.SYNOPSIS
  Sets up SSH key sign-in from this PC to your NAS, so Ballast never needs a password.

.DESCRIPTION
  Ballast for Windows. Windows counterpart of deploy-key.sh. GPL-3.0.

  Default (Synology, OpenMediaVault, Linux): copies install-key.sh and your public
  key to the NAS and runs it with sudo. The key goes to /etc/ssh/authorized_keys/<user>,
  which survives DSM updates and needs no home folder.

  -Simple (QNAP, Asustor, TerraMaster): adds the key to the account's own
  ~/.ssh/authorized_keys. On QNAP it is also written to /etc/config/ssh, the part of
  QNAP's system that survives a reboot. Nothing else on the NAS changes.

  You'll be asked for the NAS password: once with -Simple, two or three times otherwise
  (Windows' ssh can't reuse one sign-in across commands).

.EXAMPLE
  .\deploy-key.ps1 you@diskstation.local
.EXAMPLE
  .\deploy-key.ps1 admin@qnap.local -Simple
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Destination,
    [Parameter(Position = 1)][string]$PublicKey,
    [switch]$Simple
)

$ErrorActionPreference = 'Stop'
if ($Destination -notmatch '^[A-Za-z0-9_.@:%\[\]-]+$' -or $Destination.StartsWith('-')) {
    throw "That doesn't look like an SSH destination: $Destination"
}
$ssh = Join-Path $env:SystemRoot 'System32\OpenSSH\ssh.exe'
if (-not (Test-Path $ssh)) { $ssh = (Get-Command ssh -ErrorAction Stop).Source }

# Windows PowerShell 5.1 mangles native arguments that contain double quotes, so
# commands are passed as one verbatim command line through Start-Process instead.
function Invoke-CommandLine([string]$File, [string]$Arguments) {
    $p = Start-Process -FilePath $File -ArgumentList $Arguments -NoNewWindow -Wait -PassThru
    return $p.ExitCode
}

# Runs ssh with a file as its stdin, byte for byte (cmd's < redirect, not a PowerShell pipe).
function Invoke-SshWithInput([string]$SshArguments, [string]$Text) {
    $tmp = [IO.Path]::GetTempFileName()
    [IO.File]::WriteAllText($tmp, ($Text -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
    try { return Invoke-CommandLine $env:ComSpec "/d /s /c `"`"$ssh`" $SshArguments < `"$tmp`"`"" }
    finally { Remove-Item $tmp -ErrorAction SilentlyContinue }
}
$keygen = Join-Path $env:SystemRoot 'System32\OpenSSH\ssh-keygen.exe'
if (-not (Test-Path $keygen)) { $keygen = 'ssh-keygen' }
$sshDir = Join-Path $env:USERPROFILE '.ssh'

if (-not $PublicKey) {
    foreach ($name in 'id_ballast.pub', 'id_ed25519.pub', 'id_ecdsa.pub', 'id_rsa.pub') {
        $candidate = Join-Path $sshDir $name
        if (Test-Path $candidate) { $PublicKey = $candidate; break }
    }
}
if (-not $PublicKey) {
    Write-Host "No SSH key found. Creating one for Ballast at $sshDir\id_ballast (no passphrase, so Ballast can use it unattended)."
    New-Item -ItemType Directory -Force -Path $sshDir | Out-Null
    $private = Join-Path $sshDir 'id_ballast'
    # Through cmd so the empty passphrase ("") reaches ssh-keygen intact on Windows PowerShell 5.1.
    cmd /c "`"$keygen`" -q -t ed25519 -f `"$private`" -N `"`" -C ballast"
    if ($LASTEXITCODE -ne 0) { throw "ssh-keygen failed." }
    $PublicKey = "$private.pub"
}
if (-not (Test-Path $PublicKey)) { throw "No public key at $PublicKey" }

$key = (Get-Content -Raw $PublicKey).Trim()
if ($key -notmatch "^(ssh-(rsa|ed25519|dss)|ecdsa-sha2-[a-z0-9-]+|sk-[a-z0-9@.-]+) [A-Za-z0-9+/=]+( [^'`r`n]*)?$") {
    throw "$PublicKey doesn't look like an SSH public key."
}
Write-Host "Using key $PublicKey"

if ($Simple) {
    Write-Host "Connecting to $Destination (enter the NAS password when asked)"
    $script = @"
k='$key'
umask 077
mkdir -p "`$HOME/.ssh" && touch "`$HOME/.ssh/authorized_keys" || exit 1
grep -qxF "`$k" "`$HOME/.ssh/authorized_keys" || printf '%s\n' "`$k" >> "`$HOME/.ssh/authorized_keys"
chmod 700 "`$HOME/.ssh"; chmod 600 "`$HOME/.ssh/authorized_keys"
if [ -d /etc/config/ssh ] && [ "`$(id -u)" = 0 ]; then
    touch /etc/config/ssh/authorized_keys
    grep -qxF "`$k" /etc/config/ssh/authorized_keys || printf '%s\n' "`$k" >> /etc/config/ssh/authorized_keys
    chmod 600 /etc/config/ssh/authorized_keys
    echo "  also saved in /etc/config/ssh, which QNAP keeps across reboots"
fi
echo "  key added for `$(id -un)"
"@
    $code = Invoke-SshWithInput "-o StrictHostKeyChecking=ask $Destination sh -s" $script
    if ($code -ne 0) { throw "Adding the key failed (ssh exit code $code)." }
}
else {
    $installer = Join-Path $PSScriptRoot 'install-key.sh'
    if (-not (Test-Path $installer)) { throw "install-key.sh is missing from $PSScriptRoot" }
    $dir = "/tmp/ballast-key.$PID"

    # The installer and key travel as one shell script on stdin.
    $bundle = "mkdir -p $dir || exit 1`n" +
              "cat > '$dir/install-key.sh' <<'BALLAST_EOF'`n" + ((Get-Content -Raw $installer) -replace "`r`n", "`n").TrimEnd("`n") + "`nBALLAST_EOF`n" +
              "printf '%s\n' '$key' > '$dir/key.pub'`n"
    Write-Host "Copying the key installer to $Destination (enter the NAS password when asked)"
    $code = Invoke-SshWithInput "-o StrictHostKeyChecking=ask $Destination sh -s" $bundle
    if ($code -ne 0) { throw "Copying to the NAS failed (ssh exit code $code)." }

    Write-Host "Running the installer (NAS password, then the sudo password, which is usually the same)"
    $code = Invoke-CommandLine $ssh "-t $Destination `"cd $dir && sudo sh install-key.sh `$(id -un) $dir/key.pub; rc=`$?; rm -rf $dir; exit `$rc`""
    if ($code -ne 0) { throw "The key installer failed (exit code $code). Its output is above." }
}

Write-Host ""
Write-Host "Checking key sign-in on a fresh connection"
$identity = @()
if (Test-Path (Join-Path $sshDir 'id_ballast')) { $identity = @('-o', "IdentityFile=$($PublicKey -replace '\.pub$','')") }
& $ssh -o BatchMode=yes -o PreferredAuthentications=publickey @identity $Destination true 2>$null
if ($LASTEXITCODE -eq 0) {
    Write-Host "Key sign-in works." -ForegroundColor Green
    if ($Simple) { Write-Host "Next: in Ballast's Settings, enter $Destination and press Test connection." }
    else { Write-Host "Next: .\deploy.ps1 $Destination   (or pick Inline mode in Ballast and skip it)" }
}
else {
    Write-Host "Key sign-in still isn't working." -ForegroundColor Red
    Write-Host "Check that SSH key (public key) sign-in is allowed in the NAS's SSH settings, and the output above."
    exit 1
}
