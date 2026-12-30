#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][uri]$AppUrl,
    [Parameter(Mandatory)][string]$PrinterName,
    [ValidateRange(10, 200)][decimal]$WidthMm = 20,
    [ValidateRange(10, 200)][decimal]$HeightMm = 10,
    [ValidateRange(1, 4)][int]$Columns = 4,
    [ValidateRange(0, 20)][decimal]$GapMm = 3,
    [ValidateRange(0, 20)][decimal]$LeftMarginMm = 1,
    [ValidateRange(10, 300)][decimal]$MediaWidthMm = 95,
    [ValidateRange(0, 20)][decimal]$VerticalGapMm = 3,
    [switch]$ArgoxRaw,
    # Kalibrasi posisi QR pada stiker template INNER/OUTER (geser kanan/bawah = positif).
    [ValidateRange(-10, 10)][decimal]$BoxQrOffsetXMm = 0,
    [ValidateRange(-10, 10)][decimal]$BoxQrOffsetYMm = 0,
    # Folder gambar stiker box: inner-1p.jpg, inner-3p.jpg, outer-1p.jpg, outer-3p.jpg.
    [string]$TemplateDir = '',
    # Jarak tepi kiri kertas ke stiker pertama untuk gulungan box (mm).
    [ValidateRange(0, 20)][decimal]$BoxLeftMarginMm = 0,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{32}$')][string]$JobId,
    [Parameter(Mandatory)][pscredential]$Credential
)

$ErrorActionPreference = 'Stop'
if (!$TemplateDir) { $TemplateDir = Join-Path $PSScriptRoot 'templates' }
$isPrivateHttp = $AppUrl.Scheme -eq 'http' -and (
    $AppUrl.IsLoopback -or
    $AppUrl.Host -match '^localhost$' -or
    $AppUrl.Host -match '^10\.\d+\.\d+\.\d+$' -or
    $AppUrl.Host -match '^192\.168\.\d+\.\d+$' -or
    $AppUrl.Host -match '^172\.(1[6-9]|2\d|3[01])\.\d+\.\d+$'
)
if ($AppUrl.Scheme -ne 'https' -and !$isPrivateHttp) {
    throw 'Gunakan HTTPS atau alamat LAN/loopback.'
}

Add-Type -AssemblyName System.Drawing
$document = New-Object System.Drawing.Printing.PrintDocument
$document.PrintController = New-Object System.Drawing.Printing.StandardPrintController
$document.PrinterSettings.PrinterName = $PrinterName
$document.PrinterSettings.Copies = 1
if (!$document.PrinterSettings.IsValid) {
    $document.Dispose()
    throw 'Antrean printer tidak tersedia. Periksa nama printer dan driver Windows.'
}
if ($ArgoxRaw) {
    if ($document.PrinterSettings.PrinterName -notmatch 'X-3200.*PPLB') {
        $document.Dispose()
        throw 'Gunakan antrean Argox X-3200 PPLB untuk mode RAW.'
    }
}
# Dipakai jalur RAW dan juga stiker template INNER/OUTER di jalur driver Windows.
Add-Type -Path (Join-Path $PSScriptRoot 'ArgoxPplb.cs') -ReferencedAssemblies System.Drawing

$width = [double]$WidthMm * 100 / 25.4
$height = [double]$HeightMm * 100 / 25.4
$gap = [double]$GapMm * 100 / 25.4
$leftMargin = [double]$LeftMarginMm * 100 / 25.4
$rowWidth = [double]$MediaWidthMm * 100 / 25.4
if ($leftMargin + $Columns * $width + ($Columns - 1) * $gap -gt $rowWidth) {
    $document.Dispose()
    throw 'Susunan label melebihi lebar media.'
}
$paper = New-Object System.Drawing.Printing.PaperSize('Trace NG QR Row', ([int][Math]::Round($rowWidth)), ([int][Math]::Round($height)))
$document.DefaultPageSettings.PaperSize = $paper
$document.DefaultPageSettings.Landscape = $false
$document.DefaultPageSettings.Margins = New-Object System.Drawing.Printing.Margins(0, 0, 0, 0)
$document.DocumentName = "Trace NG $JobId"
$base = $AppUrl.AbsoluteUri.TrimEnd('/')
$route = "$base/api/v1/labels/print-jobs/$JobId/usb"
$progress = @{ Index = 0 }
try {
    $login = @{ email = $Credential.UserName; password = $Credential.GetNetworkCredential().Password }
    Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -ContentType 'application/json' `
        -Body (ConvertTo-Json -InputObject $login) -SessionVariable authSession | Out-Null
    $login.Clear()
    # Pengaman gulungan: cocokkan jenis label job dengan gulungan yang dicatat lewat Set-ArgoxRoll.ps1,
    # SEBELUM claim, supaya job yang ditolak tidak tersangkut dan bisa dicetak setelah gulungan diganti.
    $rollPath = Join-Path (Join-Path $env:ProgramData 'TraceLabel') ("roll-{0}.txt" -f ($PrinterName -replace '[^A-Za-z0-9._-]', '_'))
    if (!(Test-Path -LiteralPath $rollPath)) {
        throw "Gulungan printer $PrinterName belum dicatat. Jalankan: .\Set-ArgoxRoll.ps1 -PrinterName '$PrinterName' -Roll NG|INNER|OUTER"
    }
    $loadedRoll = (Get-Content -LiteralPath $rollPath -TotalCount 1).Trim().ToUpperInvariant()
    $jobInfo = Invoke-RestMethod "$base/api/v1/labels/print-jobs/$JobId" -WebSession $authSession
    $batchInfo = Invoke-RestMethod ("$base/api/v1/labels/batches/{0}?labelLimit=0" -f [uri]::EscapeDataString([string]$jobInfo.batchId)) -WebSession $authSession
    $jobKind = ([string]$batchInfo.batch.namespace).ToUpperInvariant()
    # Label NG (Web 2) dan INT (Web 1) memakai gulungan 20x10 mm yang sama.
    if ($jobKind -eq 'NG') { $jobKind = 'INT' }
    if ($loadedRoll -eq 'NG') { $loadedRoll = 'INT' }
    if ($jobKind -ne $loadedRoll) {
        throw "Job $JobId adalah label $jobKind, tetapi gulungan terpasang $loadedRoll. Ganti gulungan ke $jobKind, jalankan .\Set-ArgoxRoll.ps1 -PrinterName '$PrinterName' -Roll $jobKind, lalu cetak ulang job ini. Job belum diambil, jadi aman dicetak nanti."
    }
    $job = Invoke-RestMethod "$route/claim" -Method Post -WebSession $authSession
    $profileNs = if (([string]$job.namespace).ToUpperInvariant() -eq 'NG') { 'INT' } else { ([string]$job.namespace).ToUpperInvariant() }
    $saved = $null
    $profilesPath = Join-Path (Join-Path $env:ProgramData 'TraceLabel') 'argox-profiles.json'
    if (Test-Path -LiteralPath $profilesPath) {
        try {
            $savedProfiles = Get-Content -LiteralPath $profilesPath -Raw | ConvertFrom-Json
            $saved = $savedProfiles.$profileNs
            if ($saved) {
                if (!$PSBoundParameters.ContainsKey('VerticalGapMm') -and $null -ne $saved.VerticalGapMm) { $VerticalGapMm = [decimal]$saved.VerticalGapMm }
                if ($profileNs -eq 'INT' -and !$PSBoundParameters.ContainsKey('LeftMarginMm') -and $null -ne $saved.LeftMarginMm) { $LeftMarginMm = [decimal]$saved.LeftMarginMm }
                if ($profileNs -ne 'INT' -and !$PSBoundParameters.ContainsKey('BoxLeftMarginMm') -and $null -ne $saved.LeftMarginMm) { $BoxLeftMarginMm = [decimal]$saved.LeftMarginMm }
                if ($profileNs -ne 'INT' -and !$PSBoundParameters.ContainsKey('BoxQrOffsetXMm') -and $null -ne $saved.QrOffsetXMm) { $BoxQrOffsetXMm = [decimal]$saved.QrOffsetXMm }
                if ($profileNs -ne 'INT' -and !$PSBoundParameters.ContainsKey('BoxQrOffsetYMm') -and $null -ne $saved.QrOffsetYMm) { $BoxQrOffsetYMm = [decimal]$saved.QrOffsetYMm }
            }
        } catch {
            # Abaikan profil JSON yang rusak; pakai parameter bawaan.
        }
    }
    $state = 'UNKNOWN'
    # Stiker box di kertas polos: seluruh template JPG (templates\inner-1p.jpg, dst.) dicetak, lalu
    # QR ditempel di kotak kosong template. Desain (mm): Inner 75 x 75 (QR kiri bawah),
    # Outer 130 x 50 (QR tengah bawah). Posisi QR sama untuk 1P & 3P.
    # Gulungan: Inner 1 stiker 75 x 75 per baris; Outer 2 stiker berdiri 50 x 130 per baris (celah
    # 5 mm), sehingga desain Outer diputar 90 derajat. Nilai harus sama dengan trace-web/src/lib/boxLabelTemplates.ts.
    $boxTemplates = @{
        INNER = @{ Width = 75.0; Height = 75.0; QrLeft = 6.0; QrTop = 58.6; QrSize = 11.8
                   Rotate = $false; Columns = 1; ColumnGap = 0.0; RowGap = 3.0 }
        OUTER = @{ Width = 130.0; Height = 50.0; QrLeft = 66.0; QrTop = 37.5; QrSize = 8.6
                   Rotate = $true; Columns = 2; ColumnGap = 5.0; RowGap = 5.0 }
    }
    $template = $boxTemplates[[string]$job.namespace]
    # Desain Outer dikecilkan di tengah stiker agar tidak mepet tepi; bisa diubah di Argox Auto-Print.
    $scale = 1.0
    if ([string]$job.namespace -eq 'OUTER') {
        $scale = if ($saved -and $null -ne $saved.ScalePercent) { [double]$saved.ScalePercent / 100 } else { 0.92 }
    }
    try {
        if ($template) {
            $imagePath = Join-Path $TemplateDir ("{0}-{1}.jpg" -f ([string]$job.namespace).ToLower(), ([string]$job.pole).ToLower())
            if (!$job.pole -or !(Test-Path -LiteralPath $imagePath)) {
                $state = 'FAILED'
                throw "Template stiker untuk $($job.namespace) pole '$($job.pole)' tidak ditemukan ($imagePath). Label tanpa pole harus di-generate ulang dengan pilihan 1P/3P."
            }
            $qrLeft = $template.QrLeft + [double]$BoxQrOffsetXMm
            $qrTop = $template.QrTop + [double]$BoxQrOffsetYMm
            $rowGap = if ($PSBoundParameters.ContainsKey('VerticalGapMm')) { [double]$VerticalGapMm } else { $template.RowGap }
            $boxLeft = [double]$BoxLeftMarginMm
            $document.DocumentName = "Trace $($job.namespace) $($job.pole) $JobId"
            $matrices = [System.Collections.Generic.List[string[]]]::new()
            foreach ($item in $job.pages) { $matrices.Add([string[]]$item.rows) }
            if ($ArgoxRaw) {
                $ids = [string[]]@($job.pages | ForEach-Object { [string]$_.id })
                $captions = [string[]]@($job.pages | ForEach-Object {
                    if ($_.caption) { [string]$_.caption } else { [ArgoxPplb]::FormatCaption([string]$_.id) }
                })
                $data = [ArgoxPplb]::BuildTemplate($imagePath, $ids, $captions, $matrices.ToArray(),
                    $template.Width, $template.Height, $qrLeft, $qrTop, $template.QrSize,
                    $template.Rotate, $template.Columns, $template.ColumnGap, $boxLeft, $rowGap, $scale)
                [ArgoxPplb]::Send($PrinterName, $document.DocumentName, $data)
                $state = 'SPOOLED'
                return
            }
            # Jalur driver Windows: susun satu baris gulungan (300 dpi) per halaman.
            $dpmm = 300 / 25.4
            $design = [ArgoxPplb]::LoadTemplate($imagePath,
                [int][Math]::Round($template.Width * $dpmm), [int][Math]::Round($template.Height * $dpmm), $scale)
            $qrLeft = [ArgoxPplb]::ScaledQrLeft($qrLeft, $template.QrSize, $template.Width, $scale)
            $qrTop = [ArgoxPplb]::ScaledQrTop($qrTop, $template.Height, $scale)
            $stickerW = if ($template.Rotate) { $template.Height } else { $template.Width }
            $stickerH = if ($template.Rotate) { $template.Width } else { $template.Height }
            $rowMm = $boxLeft + $template.Columns * $stickerW + ($template.Columns - 1) * $template.ColumnGap
            $boxWidth = $rowMm * 100 / 25.4
            $boxHeight = $stickerH * 100 / 25.4
            $document.DefaultPageSettings.PaperSize = New-Object System.Drawing.Printing.PaperSize(
                "Trace $($job.namespace) Box", ([int][Math]::Round($boxWidth)), ([int][Math]::Round($boxHeight)))
            $boxDraw = {
                param($sender, $eventArgs)
                $pageBounds = $eventArgs.PageBounds
                if ($eventArgs.PageSettings.Landscape -or
                    [Math]::Abs($pageBounds.Width - $boxWidth) -gt 2 -or
                    [Math]::Abs($pageBounds.Height - $boxHeight) -gt 2) {
                    $eventArgs.Cancel = $true
                    throw "Driver mengubah ukuran atau orientasi media. Atur stock $rowMm x $stickerH mm tanpa rotasi pada Printing Preferences ARGOX."
                }
                $graphics = $eventArgs.Graphics
                $graphics.TranslateTransform(-$eventArgs.PageSettings.HardMarginX, -$eventArgs.PageSettings.HardMarginY)
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
                $take = [Math]::Min($template.Columns, $matrices.Count - $progress.Index)
                $rowMatrices = [string[][]]$matrices.GetRange($progress.Index, $take).ToArray()
                $canvas = [ArgoxPplb]::ComposeRow($design, $rowMatrices, $qrLeft, $qrTop, $template.QrSize,
                    $template.Rotate, $template.Columns, $template.ColumnGap, $boxLeft)
                $bitmap = [ArgoxPplb]::ToBitmap($canvas)
                try { $graphics.DrawImage($bitmap, 0, 0, [single]$boxWidth, [single]$boxHeight) }
                finally { $bitmap.Dispose() }
                $progress.Index += $take
                $eventArgs.HasMorePages = $progress.Index -lt $matrices.Count
            }.GetNewClosure()
            $document.add_PrintPage($boxDraw)
            $document.Print()
            $state = 'SPOOLED'
            return
        }
        if ($ArgoxRaw) {
            $ids = [System.Collections.Generic.List[string]]::new()
            $captions = [System.Collections.Generic.List[string]]::new()
            $matrices = [System.Collections.Generic.List[string[]]]::new()
            foreach ($item in $job.pages) {
                $ids.Add([string]$item.id)
                $captions.Add($(if ($item.caption) { [string]$item.caption } else { [ArgoxPplb]::FormatCaption([string]$item.id) }))
                $matrices.Add([string[]]$item.rows)
            }
            $data = [ArgoxPplb]::Build($ids.ToArray(), $captions.ToArray(), $matrices.ToArray(), $MediaWidthMm,
                $WidthMm, $HeightMm, $GapMm, $VerticalGapMm, $LeftMarginMm, $Columns)
            [ArgoxPplb]::Send($PrinterName, $document.DocumentName, $data)
            $state = 'SPOOLED'
            return
        }
        $draw = {
            param($sender, $eventArgs)
            $pageBounds = $eventArgs.PageBounds
            if ($eventArgs.PageSettings.Landscape -or
                [Math]::Abs($pageBounds.Width - $rowWidth) -gt 2 -or
                [Math]::Abs($pageBounds.Height - $height) -gt 2) {
                $eventArgs.Cancel = $true
                throw "Driver mengubah ukuran atau orientasi media. Atur stock baris $MediaWidthMm x $HeightMm mm tanpa rotasi pada Printing Preferences ARGOX."
            }
            $graphics = $eventArgs.Graphics
            $graphics.TranslateTransform(-$eventArgs.PageSettings.HardMarginX, -$eventArgs.PageSettings.HardMarginY)
            $qrArea = [Math]::Min($height * 0.88, $width * 0.45)
            $dotsX = $graphics.DpiX / 100
            $dotsY = $graphics.DpiY / 100
            $font = New-Object Drawing.Font('Arial', 5.5, [Drawing.FontStyle]::Bold)
            $format = New-Object Drawing.StringFormat
            $format.Alignment = [Drawing.StringAlignment]::Near
            $format.LineAlignment = [Drawing.StringAlignment]::Center
            $format.FormatFlags = [Drawing.StringFormatFlags]::NoWrap
            try {
                for ($column = 0; $column -lt $Columns -and $progress.Index -lt $job.pages.Count; $column++) {
                    $page = $job.pages[$progress.Index]
                    $rows = $page.rows
                    $labelLeft = $leftMargin + $column * ($width + $gap)
                    $cellX = [Math]::Floor($qrArea / $rows.Count * $dotsX) / $dotsX
                    $cellY = [Math]::Floor($qrArea / $rows.Count * $dotsY) / $dotsY
                    if ([Math]::Min($cellX * $dotsX, $cellY * $dotsY) -lt 2) {
                        throw 'Resolusi printer terlalu rendah untuk QR pada ukuran label ini.'
                    }
                    $left = [Math]::Round(($labelLeft + ($qrArea - $rows.Count * $cellX) / 2) * $dotsX) / $dotsX
                    $top = [Math]::Round((($height - $rows.Count * $cellY) / 2) * $dotsY) / $dotsY
                    for ($y = 0; $y -lt $rows.Count; $y++) {
                        for ($x = 0; $x -lt $rows[$y].Length; $x++) {
                            if ($rows[$y][$x] -eq '1') {
                                $graphics.FillRectangle([Drawing.Brushes]::Black,
                                    [single]($left + $x * $cellX), [single]($top + $y * $cellY),
                                    [single]$cellX, [single]$cellY)
                            }
                        }
                    }
                    $textLeft = $labelLeft + $qrArea + 1
                    $textWidth = $width - $qrArea - 3
                    $textRect = New-Object Drawing.RectangleF($textLeft, 0, $textWidth, $height)
                    $measured = $graphics.MeasureString([string]$page.id, $font)
                    if ($measured.Width -gt $textWidth) {
                        $smallFont = New-Object Drawing.Font('Arial', ([single]($font.Size * $textWidth / $measured.Width)), [Drawing.FontStyle]::Bold)
                        try { $graphics.DrawString([string]$page.id, $smallFont, [Drawing.Brushes]::Black, $textRect, $format) }
                        finally { $smallFont.Dispose() }
                    } else {
                        $graphics.DrawString([string]$page.id, $font, [Drawing.Brushes]::Black, $textRect, $format)
                    }
                    $progress.Index++
                }
            } finally {
                $format.Dispose()
                $font.Dispose()
            }
            $eventArgs.HasMorePages = $progress.Index -lt $job.pages.Count
        }.GetNewClosure()
        $document.add_PrintPage($draw)
        $document.Print()
        $state = 'SPOOLED'
    } finally {
        try {
            Invoke-RestMethod "$route/report" -Method Post -WebSession $authSession -ContentType 'application/json' `
                -Body (ConvertTo-Json -InputObject @{ state = $state }) | Out-Null
            Write-Host "Job ${JobId}: $state. Periksa hasil fisik sebelum konfirmasi atau cetak ulang."
        } catch {
            Write-Warning "Status job $JobId belum tercatat. Periksa antrean Windows dan hasil fisik sebelum membuat job baru."
        }
    }
} finally {
    $document.Dispose()
    if ($authSession) {
        try { Invoke-RestMethod "$base/api/v1/auth/logout" -Method Post -WebSession $authSession | Out-Null }
        catch { Write-Warning 'Sesi komponen cetak tidak dapat ditutup dari PC ini.' }
    }
}
