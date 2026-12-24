#requires -Version 5.1
<#
.SYNOPSIS
    Catat gulungan stiker yang sedang terpasang di printer ARGOX. Jalankan setiap kali gulungan diganti.

.DESCRIPTION
    Printer ARGOX tidak dapat melaporkan jenis gulungannya ke PC, jadi operator mencatatnya di sini.
    Print-NgLabel.ps1 membaca catatan ini dan menolak job yang tidak cocok dengan gulungan,
    sebelum job diambil dari server (job tetap bisa dicetak setelah gulungan diganti).

    INT / NG : 4 kolom stiker 20 x 10 mm
    INNER    : 1 kolom stiker 75 x 75 mm
    OUTER    : 2 kolom stiker berdiri 50 x 130 mm

.EXAMPLE
    .\Set-ArgoxRoll.ps1 -PrinterName 'Argox X-3200 PPLB' -Roll OUTER

.EXAMPLE
    .\Set-ArgoxRoll.ps1 -PrinterName 'Argox X-3200 PPLB'      # tampilkan gulungan tercatat
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PrinterName,
    [ValidateSet('INT', 'NG', 'INNER', 'OUTER')][string]$Roll
)

$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:ProgramData 'TraceLabel'
$safeName = ($PrinterName -replace '[^A-Za-z0-9._-]', '_')
$path = Join-Path $folder "roll-$safeName.txt"

if (!$Roll) {
    if (Test-Path -LiteralPath $path) {
        Write-Host "Gulungan tercatat di ${PrinterName}: $((Get-Content -LiteralPath $path -TotalCount 1).Trim())"
    } else {
        Write-Host "Belum ada gulungan tercatat untuk $PrinterName. Jalankan dengan -Roll INT/INNER/OUTER."
    }
    return
}

$canonicalRoll = if ($Roll -eq 'NG') { 'INT' } else { $Roll }
New-Item -ItemType Directory -Force -Path $folder | Out-Null
Set-Content -LiteralPath $path -Value $canonicalRoll -Encoding ASCII
Write-Host "Gulungan $PrinterName dicatat: $canonicalRoll. Job selain $canonicalRoll akan ditolak sampai gulungan diganti."
