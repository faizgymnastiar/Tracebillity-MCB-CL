#requires -Version 5.1
<#
.SYNOPSIS
    Pasang shortcut "Argox Auto-Print" di Desktop dan folder Startup Windows PC printer.
#>
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'Mulai-Argox-AutoPrint.cmd'
if (!(Test-Path -LiteralPath $target)) {
    throw "File tidak ditemukan: $target"
}

$shell = New-Object -ComObject WScript.Shell
$locations = @(
    [Environment]::GetFolderPath('Desktop'),
    [Environment]::GetFolderPath('Startup')
)

foreach ($dir in $locations) {
    if ([string]::IsNullOrWhiteSpace($dir)) { continue }
    $lnkPath = Join-Path $dir 'Argox Auto-Print.lnk'
    $shortcut = $shell.CreateShortcut($lnkPath)
    $shortcut.TargetPath = $target
    $shortcut.WorkingDirectory = $PSScriptRoot
    $shortcut.Description = 'Traceability MCB-CL Argox Auto-Print'
    $shortcut.Save()
    Write-Host "Shortcut dibuat: $lnkPath"
}
