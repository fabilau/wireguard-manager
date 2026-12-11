#Requires -Version 5.1
param(
    [switch]$Uninstall,
    [switch]$EnableAutostart
)

$ErrorActionPreference = "Stop"
$InstallDir = Join-Path $env:ProgramFiles "Wireguard Manager"
$ServiceName = "WireguardManagerHelper"
$StartMenuDir = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"
$ShortcutPath = Join-Path $StartMenuDir "Wireguard Manager.lnk"

# Auto-elevate to Administrator for service registration
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = "-ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($Uninstall) { $argList += " -Uninstall" }
    if ($EnableAutostart) { $argList += " -EnableAutostart" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList -Wait
    exit $LASTEXITCODE
}

if ($Uninstall) {
    Write-Host "Deinstalliere WireGuard Manager ..."
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        sc.exe delete $ServiceName | Out-Null
    }
    Remove-Item -Path $ShortcutPath -Force -ErrorAction SilentlyContinue
    Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "WireguardManager" -ErrorAction SilentlyContinue
    Write-Host "OK: WireGuard Manager wurde vollstaendig entfernt."
    exit 0
}

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "..\..") -ErrorAction SilentlyContinue
$Arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$Rid = if ($Arch -eq "arm64") { "win-arm64" } else { "win-x64" }

# Stop existing service before replacing binaries
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null

if ((Test-Path (Join-Path $ScriptDir "WireguardManager.exe")) -and (Test-Path (Join-Path $ScriptDir "WireguardManager.Helper.exe"))) {
    Write-Host "Kopiere vorgebaute Binaries nach $InstallDir ..."
    Copy-Item -Path (Join-Path $ScriptDir "*") -Destination $InstallDir -Recurse -Force
} elseif ($RepoRoot -and (Test-Path (Join-Path $RepoRoot "WireguardManager.slnx")) -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host "Baue Self-Contained-Binaries fuer $Rid ..."
    dotnet publish (Join-Path $RepoRoot "src\WireguardManager.App\WireguardManager.App.csproj") `
        -c Release -r $Rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $InstallDir
    dotnet publish (Join-Path $RepoRoot "src\WireguardManager.Helper\WireguardManager.Helper.csproj") `
        -c Release -r $Rid --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $InstallDir
} else {
    throw "Weder vorgebaute Binaries noch .NET 10 SDK gefunden."
}

$HelperExe = Join-Path $InstallDir "WireguardManager.Helper.exe"
$AppExe = Join-Path $InstallDir "WireguardManager.exe"

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    sc.exe config $ServiceName binPath= "`"$HelperExe`"" start= auto | Out-Null
} else {
    New-Service -Name $ServiceName `
        -BinaryPathName "`"$HelperExe`"" `
        -DisplayName "WireGuard Manager Privileged Helper" `
        -Description "Privilegierter Hintergrunddienst fuer WireGuard Manager (Named Pipe, ohne wiederholtes UAC)" `
        -StartupType Automatic | Out-Null
}
Start-Service -Name $ServiceName

# Start Menu Shortcut
$WshShell = New-Object -ComObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut($ShortcutPath)
$Shortcut.TargetPath = $AppExe
$Shortcut.WorkingDirectory = $InstallDir
$Shortcut.IconLocation = "$AppExe,0"
$Shortcut.Description = "WireGuard Manager"
$Shortcut.Save()

if ($EnableAutostart) {
    Set-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "WireguardManager" -Value "`"$AppExe`" --tray"
}

Write-Host "OK: WireGuard Manager & Windows-Dienst '$ServiceName' erfolgreich installiert."
Write-Host "    App: $AppExe"
