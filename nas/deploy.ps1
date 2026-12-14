<#
.SYNOPSIS
  Installs the Ballast agent on your NAS with a narrow sudo rule (Installed mode).

.DESCRIPTION
  Ballast for Windows. Windows counterpart of deploy.sh. GPL-3.0.

  For Synology, OpenMediaVault and other systems whose /usr/local/bin and
  /etc/sudoers.d survive a reboot. Not needed for QNAP, Unraid, TrueNAS SCALE or
  Asustor: use Inline mode in Ballast's settings for those, which installs nothing.

  Run .\deploy-key.ps1 first so key sign-in works. You'll be asked for the sudo password once.

.EXAMPLE
  .\deploy.ps1 you@diskstation.local
#>
param([Parameter(Mandatory = $true, Position = 0)][string]$Destination)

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

$identity = @()
$sshDir = Join-Path $env:USERPROFILE '.ssh'
if (Test-Path (Join-Path $sshDir 'id_ballast')) {
    foreach ($k in 'id_ballast', 'id_rsa', 'id_ecdsa', 'id_ecdsa_sk', 'id_ed25519', 'id_ed25519_sk') {
        $p = Join-Path $sshDir $k
        if (Test-Path $p) { $identity += @('-o', "IdentityFile=$p") }
    }
}
$identityText = ($identity | ForEach-Object { if ($_ -like 'IdentityFile=*') { "`"$_`"" } else { $_ } }) -join ' '

$dir = "/tmp/ballast-install.$PID"
$bundle = "mkdir -p $dir || exit 1`n"
foreach ($name in 'ballast-agent', 'install.sh') {
    $path = Join-Path $PSScriptRoot $name
    if (-not (Test-Path $path)) { throw "$name is missing from $PSScriptRoot" }
    $bundle += "cat > '$dir/$name' <<'BALLAST_EOF'`n" + ((Get-Content -Raw $path) -replace "`r`n", "`n").TrimEnd("`n") + "`nBALLAST_EOF`n"
}
Write-Host "Copying the agent to $Destination"
$code = Invoke-SshWithInput "$identityText $Destination sh -s" $bundle
if ($code -ne 0) { throw "Copying to the NAS failed (ssh exit code $code). Did .\deploy-key.ps1 finish?" }

Write-Host "Running the installer (sudo password required)"
$code = Invoke-CommandLine $ssh "$identityText -t $Destination `"cd $dir && sudo sh install.sh; rc=`$?; rm -rf $dir; exit `$rc`""
if ($code -ne 0) { throw "The installer failed (exit code $code). Its output is above." }

Write-Host ""
Write-Host "Checking unattended access, exactly as Ballast does it"
& $ssh -o BatchMode=yes @identity $Destination 'sudo -n /usr/local/bin/ballast-agent check'
if ($LASTEXITCODE -eq 0) {
    Write-Host ""
    Write-Host "Ready. In Ballast's Settings use $Destination, with 'Installed on the NAS' and Use sudo ticked." -ForegroundColor Green
}
else {
    Write-Host ""
    Write-Host "The agent installed, but unattended access isn't working. See the sudo notes above." -ForegroundColor Red
    exit 1
}
