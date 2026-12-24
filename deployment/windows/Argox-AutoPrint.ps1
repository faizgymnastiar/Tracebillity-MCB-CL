#requires -Version 5.1
<#
.SYNOPSIS
    Aplikasi desktop otomatis untuk mencetak label INT, INNER, dan OUTER ke printer ARGOX X-3200 PPLB.
#>
[CmdletBinding()]
param(
    [string]$TemplateDir = (Join-Path $PSScriptRoot 'templates')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Printing
Add-Type -Path (Join-Path $PSScriptRoot 'ArgoxPplb.cs') -ReferencedAssemblies System.Drawing

[System.Windows.Forms.Application]::EnableVisualStyles()

$script:ProgramFolder = Join-Path $env:ProgramData 'TraceLabel'
$script:ProfilesPath = Join-Path $script:ProgramFolder 'argox-profiles.json'
$script:UserFolder = Join-Path $env:LOCALAPPDATA 'TraceLabel'
$script:ConfigPath = Join-Path $script:UserFolder 'agent-config.json'

function Test-AllowedAppUrl {
    param([string]$UrlText)
    try {
        $uri = [uri]$UrlText.Trim()
    } catch {
        return $false
    }
    if ($uri.Scheme -eq 'https') { return $true }
    if ($uri.Scheme -ne 'http') { return $false }
    if ($uri.IsLoopback) { return $true }
    $hostName = $uri.Host
    if ($hostName -match '^localhost$' -or
        $hostName -match '^10\.\d+\.\d+\.\d+$' -or
        $hostName -match '^192\.168\.\d+\.\d+$' -or
        $hostName -match '^172\.(1[6-9]|2\d|3[01])\.\d+\.\d+$') {
        return $true
    }
    return $false
}

function Get-DefaultProfiles {
    return @{
        INT = @{
            MediaWidthMm  = 95.0
            WidthMm       = 20.0
            HeightMm      = 10.0
            Columns       = 4
            GapMm         = 3.0
            LeftMarginMm  = 1.0
            VerticalGapMm = 3.0
            QrOffsetXMm   = 0.0
            QrOffsetYMm   = 0.0
        }
        INNER = @{
            LeftMarginMm  = 15.0
            VerticalGapMm = 3.0
            QrOffsetXMm   = 0.0
            QrOffsetYMm   = 0.0
        }
        OUTER = @{
            LeftMarginMm  = 0.0
            VerticalGapMm = 5.0
            QrOffsetXMm   = 0.0
            QrOffsetYMm   = 0.0
        }
    }
}

function Load-Profiles {
    $defaults = Get-DefaultProfiles
    if (!(Test-Path -LiteralPath $script:ProfilesPath)) {
        return $defaults
    }
    try {
        $raw = Get-Content -LiteralPath $script:ProfilesPath -Raw | ConvertFrom-Json
        foreach ($rollName in @('INT', 'INNER', 'OUTER')) {
            if ($raw.PSObject.Properties[$rollName]) {
                $src = $raw.$rollName
                foreach ($prop in $defaults[$rollName].Keys.Clone()) {
                    if ($null -ne $src.$prop) {
                        $defaults[$rollName][$prop] = [double]$src.$prop
                    }
                }
            }
        }
    } catch {
        # Abaikan file profil yang rusak; gunakan default.
    }
    return $defaults
}

function Save-Profiles {
    param([hashtable]$Profiles)
    New-Item -ItemType Directory -Force -Path $script:ProgramFolder | Out-Null
    $Profiles | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $script:ProfilesPath -Encoding UTF8
}

function Get-RollFilePath {
    param([string]$PrinterName)
    $safe = ($PrinterName -replace '[^A-Za-z0-9._-]', '_')
    return Join-Path $script:ProgramFolder ("roll-$safe.txt")
}

function Get-ActiveRoll {
    param([string]$PrinterName)
    if ([string]::IsNullOrWhiteSpace($PrinterName)) { return 'INT' }
    $path = Get-RollFilePath -PrinterName $PrinterName
    if (Test-Path -LiteralPath $path) {
        $val = (Get-Content -LiteralPath $path -TotalCount 1).Trim().ToUpperInvariant()
        if ($val -eq 'NG') { $val = 'INT' }
        if ($val -in @('INT', 'INNER', 'OUTER')) { return $val }
    }
    return 'INT'
}

function Set-ActiveRollFile {
    param([string]$PrinterName, [string]$Roll)
    if ([string]::IsNullOrWhiteSpace($PrinterName)) { return }
    New-Item -ItemType Directory -Force -Path $script:ProgramFolder | Out-Null
    $path = Get-RollFilePath -PrinterName $PrinterName
    Set-Content -LiteralPath $path -Value $Roll -Encoding ASCII
}

function Load-AgentConfig {
    $cfg = @{
        AppUrl      = 'http://192.168.1.198:8080'
        PrinterName = ''
        Email       = ''
        PasswordEnc = ''
        AutoConnect = $false
    }
    if (Test-Path -LiteralPath $script:ConfigPath) {
        try {
            $raw = Get-Content -LiteralPath $script:ConfigPath -Raw | ConvertFrom-Json
            if ($raw.AppUrl) { $cfg.AppUrl = [string]$raw.AppUrl }
            if ($raw.PrinterName) { $cfg.PrinterName = [string]$raw.PrinterName }
            if ($raw.Email) { $cfg.Email = [string]$raw.Email }
            if ($raw.PasswordEnc) { $cfg.PasswordEnc = [string]$raw.PasswordEnc }
            if ($null -ne $raw.AutoConnect) { $cfg.AutoConnect = [bool]$raw.AutoConnect }
        } catch {
            # Gunakan default bila config rusak.
        }
    }
    return $cfg
}

function Save-AgentConfig {
    param([string]$AppUrl, [string]$PrinterName, [string]$Email, [string]$PlainPassword, [bool]$AutoConnect)
    New-Item -ItemType Directory -Force -Path $script:UserFolder | Out-Null
    $enc = ''
    if (![string]::IsNullOrEmpty($PlainPassword)) {
        $sec = ConvertTo-SecureString -String $PlainPassword -AsPlainText -Force
        $enc = ConvertFrom-SecureString -SecureString $sec
    }
    @{
        AppUrl      = $AppUrl
        PrinterName = $PrinterName
        Email       = $Email
        PasswordEnc = $enc
        AutoConnect = $AutoConnect
    } | ConvertTo-Json | Set-Content -LiteralPath $script:ConfigPath -Encoding UTF8
}

function Unprotect-SavedPassword {
    param([string]$Enc)
    if ([string]::IsNullOrWhiteSpace($Enc)) { return '' }
    try {
        $sec = ConvertTo-SecureString -String $Enc
        $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
        try {
            return [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr)
        } finally {
            [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
    } catch {
        return ''
    }
}

function Get-InstalledPrinters {
    $names = [System.Collections.Generic.List[string]]::new()
    try {
        foreach ($p in [System.Drawing.Printing.PrinterSettings]::InstalledPrinters) {
            $names.Add([string]$p)
        }
    } catch {
        # Fallback kosong
    }
    return $names.ToArray()
}

function Test-PrinterReady {
    param([string]$PrinterName)
    if ([string]::IsNullOrWhiteSpace($PrinterName)) {
        return 'Pilih nama printer terlebih dahulu.'
    }
    $settings = New-Object System.Drawing.Printing.PrinterSettings
    $settings.PrinterName = $PrinterName
    if (!$settings.IsValid) {
        return "Printer '$PrinterName' tidak ditemukan di Windows."
    }
    try {
        $server = New-Object System.Printing.LocalPrintServer
        $queue = $server.GetPrintQueue($PrinterName)
        $queue.Refresh()
        if ($queue.IsOffline) { return "Printer '$PrinterName' sedang Offline. Cek kabel USB/power." }
        if ($queue.IsOutOfPaper) { return "Printer '$PrinterName' kehabisan kertas/stiker." }
        if ($queue.HasPaperProblem) { return "Printer '$PrinterName' mengalami masalah kertas/sensor." }
        if ($queue.IsInError) { return "Printer '$PrinterName' dalam status Error." }
    } catch {
        # Jika LocalPrintServer tidak bisa membaca status queue, tetap izinkan PrintDocument/RAW spool.
    }
    return $null
}

# ---------------------------------------------------------------------------
# State runtime
# ---------------------------------------------------------------------------
$script:Profiles = Load-Profiles
$script:Config = Load-AgentConfig
$script:AuthSession = $null
$script:Connected = $false
$script:BusyPrinting = $false
$script:ActiveRoll = 'INT'
$script:PendingCounts = @{ INT = 0; INNER = 0; OUTER = 0 }

# ---------------------------------------------------------------------------
# GUI Form
# ---------------------------------------------------------------------------
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Argox Auto-Print — Traceability MCB-CL'
$form.Size = New-Object System.Drawing.Size(820, 680)
$form.MinimumSize = New-Object System.Drawing.Size(780, 640)
$form.StartPosition = 'CenterScreen'
$form.Font = New-Object System.Drawing.Font('Segoe UI', 9.5)

$panelConn = New-Object System.Windows.Forms.GroupBox
$panelConn.Text = 'Koneksi Server & Printer'
$panelConn.Location = New-Object System.Drawing.Point(14, 10)
$panelConn.Size = New-Object System.Drawing.Size(776, 122)
$form.Controls.Add($panelConn)

$lblUrl = New-Object System.Windows.Forms.Label
$lblUrl.Text = 'URL Server:'
$lblUrl.Location = New-Object System.Drawing.Point(14, 26)
$lblUrl.Size = New-Object System.Drawing.Size(82, 22)
$panelConn.Controls.Add($lblUrl)

$txtUrl = New-Object System.Windows.Forms.TextBox
$txtUrl.Location = New-Object System.Drawing.Point(100, 23)
$txtUrl.Size = New-Object System.Drawing.Size(270, 24)
$txtUrl.Text = $script:Config.AppUrl
$panelConn.Controls.Add($txtUrl)

$lblPrn = New-Object System.Windows.Forms.Label
$lblPrn.Text = 'Printer:'
$lblPrn.Location = New-Object System.Drawing.Point(385, 26)
$lblPrn.Size = New-Object System.Drawing.Size(55, 22)
$panelConn.Controls.Add($lblPrn)

$cmbPrinter = New-Object System.Windows.Forms.ComboBox
$cmbPrinter.Location = New-Object System.Drawing.Point(445, 23)
$cmbPrinter.Size = New-Object System.Drawing.Size(314, 24)
$cmbPrinter.DropDownStyle = 'DropDownList'
$printers = Get-InstalledPrinters
foreach ($p in $printers) { [void]$cmbPrinter.Items.Add($p) }
if ($script:Config.PrinterName -and $cmbPrinter.Items.Contains($script:Config.PrinterName)) {
    $cmbPrinter.SelectedItem = $script:Config.PrinterName
} else {
    $argoxMatch = $printers | Where-Object { $_ -match 'Argox.*PPLB' -or $_ -match 'X-3200' } | Select-Object -First 1
    if ($argoxMatch) { $cmbPrinter.SelectedItem = $argoxMatch }
    elseif ($cmbPrinter.Items.Count -gt 0) { $cmbPrinter.SelectedIndex = 0 }
}
$panelConn.Controls.Add($cmbPrinter)

$lblEmail = New-Object System.Windows.Forms.Label
$lblEmail.Text = 'Email Akun:'
$lblEmail.Location = New-Object System.Drawing.Point(14, 58)
$lblEmail.Size = New-Object System.Drawing.Size(82, 22)
$panelConn.Controls.Add($lblEmail)

$txtEmail = New-Object System.Windows.Forms.TextBox
$txtEmail.Location = New-Object System.Drawing.Point(100, 55)
$txtEmail.Size = New-Object System.Drawing.Size(220, 24)
$txtEmail.Text = $script:Config.Email
$panelConn.Controls.Add($txtEmail)

$lblPass = New-Object System.Windows.Forms.Label
$lblPass.Text = 'Password:'
$lblPass.Location = New-Object System.Drawing.Point(335, 58)
$lblPass.Size = New-Object System.Drawing.Size(68, 22)
$panelConn.Controls.Add($lblPass)

$txtPass = New-Object System.Windows.Forms.TextBox
$txtPass.Location = New-Object System.Drawing.Point(406, 55)
$txtPass.Size = New-Object System.Drawing.Size(180, 24)
$txtPass.UseSystemPasswordChar = $true
$txtPass.Text = Unprotect-SavedPassword -Enc $script:Config.PasswordEnc
$panelConn.Controls.Add($txtPass)

$btnConnect = New-Object System.Windows.Forms.Button
$btnConnect.Text = 'Hubungkan & Auto-Print'
$btnConnect.Location = New-Object System.Drawing.Point(598, 53)
$btnConnect.Size = New-Object System.Drawing.Size(161, 29)
$btnConnect.BackColor = [System.Drawing.Color]::FromArgb(22, 101, 52)
$btnConnect.ForeColor = [System.Drawing.Color]::White
$btnConnect.FlatStyle = 'Flat'
$panelConn.Controls.Add($btnConnect)

$lblConnStatus = New-Object System.Windows.Forms.Label
$lblConnStatus.Text = 'Status: Belum terhubung'
$lblConnStatus.Location = New-Object System.Drawing.Point(14, 90)
$lblConnStatus.Size = New-Object System.Drawing.Size(740, 22)
$lblConnStatus.ForeColor = [System.Drawing.Color]::FromArgb(71, 85, 105)
$panelConn.Controls.Add($lblConnStatus)

# ---------------------------------------------------------------------------
# Panel Pilih Gulungan Stiker (3 tombol besar)
# ---------------------------------------------------------------------------
$panelRolls = New-Object System.Windows.Forms.GroupBox
$panelRolls.Text = '1. Pilih Gulungan Stiker yang Sedang Terpasang di Printer ARGOX'
$panelRolls.Location = New-Object System.Drawing.Point(14, 140)
$panelRolls.Size = New-Object System.Drawing.Size(776, 134)
$form.Controls.Add($panelRolls)

$btnRollInt = New-Object System.Windows.Forms.Button
$btnRollInt.Location = New-Object System.Drawing.Point(16, 26)
$btnRollInt.Size = New-Object System.Drawing.Size(238, 92)
$btnRollInt.FlatStyle = 'Flat'
$btnRollInt.Font = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$panelRolls.Controls.Add($btnRollInt)

$btnRollInner = New-Object System.Windows.Forms.Button
$btnRollInner.Location = New-Object System.Drawing.Point(268, 26)
$btnRollInner.Size = New-Object System.Drawing.Size(238, 92)
$btnRollInner.FlatStyle = 'Flat'
$btnRollInner.Font = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$panelRolls.Controls.Add($btnRollInner)

$btnRollOuter = New-Object System.Windows.Forms.Button
$btnRollOuter.Location = New-Object System.Drawing.Point(520, 26)
$btnRollOuter.Size = New-Object System.Drawing.Size(238, 92)
$btnRollOuter.FlatStyle = 'Flat'
$btnRollOuter.Font = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$panelRolls.Controls.Add($btnRollOuter)

# ---------------------------------------------------------------------------
# Panel Kalibrasi Terkunci Per-Gulungan
# ---------------------------------------------------------------------------
$panelCal = New-Object System.Windows.Forms.GroupBox
$panelCal.Text = '2. Posisi Terkunci untuk Gulungan Aktif (Tidak Memengaruhi Gulungan Lain)'
$panelCal.Location = New-Object System.Drawing.Point(14, 282)
$panelCal.Size = New-Object System.Drawing.Size(776, 102)
$form.Controls.Add($panelCal)

$lblLeftM = New-Object System.Windows.Forms.Label
$lblLeftM.Text = 'Margin Kiri / Geser Kanan (mm):'
$lblLeftM.Location = New-Object System.Drawing.Point(14, 28)
$lblLeftM.Size = New-Object System.Drawing.Size(205, 22)
$panelCal.Controls.Add($lblLeftM)

$numLeftM = New-Object System.Windows.Forms.NumericUpDown
$numLeftM.Location = New-Object System.Drawing.Point(222, 25)
$numLeftM.Size = New-Object System.Drawing.Size(72, 24)
$numLeftM.DecimalPlaces = 1
$numLeftM.Increment = [decimal]0.5
$numLeftM.Minimum = [decimal]0
$numLeftM.Maximum = [decimal]30
$panelCal.Controls.Add($numLeftM)

$lblVGap = New-Object System.Windows.Forms.Label
$lblVGap.Text = 'Celah Baris (mm):'
$lblVGap.Location = New-Object System.Drawing.Point(312, 28)
$lblVGap.Size = New-Object System.Drawing.Size(112, 22)
$panelCal.Controls.Add($lblVGap)

$numVGap = New-Object System.Windows.Forms.NumericUpDown
$numVGap.Location = New-Object System.Drawing.Point(426, 25)
$numVGap.Size = New-Object System.Drawing.Size(72, 24)
$numVGap.DecimalPlaces = 1
$numVGap.Increment = [decimal]0.5
$numVGap.Minimum = [decimal]0
$numVGap.Maximum = [decimal]20
$panelCal.Controls.Add($numVGap)

$lblQrX = New-Object System.Windows.Forms.Label
$lblQrX.Text = 'Geser QR X (mm):'
$lblQrX.Location = New-Object System.Drawing.Point(14, 62)
$lblQrX.Size = New-Object System.Drawing.Size(115, 22)
$panelCal.Controls.Add($lblQrX)

$numQrX = New-Object System.Windows.Forms.NumericUpDown
$numQrX.Location = New-Object System.Drawing.Point(132, 59)
$numQrX.Size = New-Object System.Drawing.Size(72, 24)
$numQrX.DecimalPlaces = 1
$numQrX.Increment = [decimal]0.5
$numQrX.Minimum = [decimal]-10
$numQrX.Maximum = [decimal]10
$panelCal.Controls.Add($numQrX)

$lblQrY = New-Object System.Windows.Forms.Label
$lblQrY.Text = 'Geser QR Y (mm):'
$lblQrY.Location = New-Object System.Drawing.Point(222, 62)
$lblQrY.Size = New-Object System.Drawing.Size(115, 22)
$panelCal.Controls.Add($lblQrY)

$numQrY = New-Object System.Windows.Forms.NumericUpDown
$numQrY.Location = New-Object System.Drawing.Point(340, 59)
$numQrY.Size = New-Object System.Drawing.Size(72, 24)
$numQrY.DecimalPlaces = 1
$numQrY.Increment = [decimal]0.5
$numQrY.Minimum = [decimal]-10
$numQrY.Maximum = [decimal]10
$panelCal.Controls.Add($numQrY)

$btnSaveCal = New-Object System.Windows.Forms.Button
$btnSaveCal.Text = 'Simpan Posisi Roll Ini'
$btnSaveCal.Location = New-Object System.Drawing.Point(518, 23)
$btnSaveCal.Size = New-Object System.Drawing.Size(240, 30)
$panelCal.Controls.Add($btnSaveCal)

$btnTestPrint = New-Object System.Windows.Forms.Button
$btnTestPrint.Text = 'Tes Cetak 1 Baris'
$btnTestPrint.Location = New-Object System.Drawing.Point(518, 59)
$btnTestPrint.Size = New-Object System.Drawing.Size(240, 30)
$panelCal.Controls.Add($btnTestPrint)

# ---------------------------------------------------------------------------
# Panel Log Aktivitas
# ---------------------------------------------------------------------------
$lblLog = New-Object System.Windows.Forms.Label
$lblLog.Text = 'Log Cetak Otomatis:'
$lblLog.Location = New-Object System.Drawing.Point(16, 392)
$lblLog.Size = New-Object System.Drawing.Size(200, 20)
$form.Controls.Add($lblLog)

$txtLog = New-Object System.Windows.Forms.TextBox
$txtLog.Location = New-Object System.Drawing.Point(14, 414)
$txtLog.Size = New-Object System.Drawing.Size(776, 212)
$txtLog.Multiline = $true
$txtLog.ScrollBars = 'Vertical'
$txtLog.ReadOnly = $true
$txtLog.BackColor = [System.Drawing.Color]::White
$txtLog.Font = New-Object System.Drawing.Font('Consolas', 9)
$form.Controls.Add($txtLog)

function Write-AgentLog {
    param([string]$Message)
    $stamp = (Get-Date).ToString('HH:mm:ss')
    $txtLog.AppendText("[$stamp] $Message`r`n")
}

function Refresh-RollButtons {
    $specs = @(
        @{ Key = 'INT';   Btn = $btnRollInt;   Title = 'ID INTERNAL (QR 20x10 • 4 Kolom)' },
        @{ Key = 'INNER'; Btn = $btnRollInner; Title = 'INNER BOX (75x75 • 1 Kolom)' },
        @{ Key = 'OUTER'; Btn = $btnRollOuter; Title = 'OUTER BOX (50x130 • 2 Kolom)' }
    )
    foreach ($s in $specs) {
        $key = $s.Key
        $btn = $s.Btn
        $cnt = [int]$script:PendingCounts[$key]
        $isActive = ($script:ActiveRoll -eq $key)
        $statusLine = if ($isActive) { '>>> TERPASANG AKTIF <<<' } else { 'Klik saat pasang roll ini' }
        $btn.Text = "$($s.Title)`r`n$statusLine`r`nAntrean tunggu: $cnt job"
        if ($isActive) {
            $btn.BackColor = [System.Drawing.Color]::FromArgb(22, 101, 52)
            $btn.ForeColor = [System.Drawing.Color]::White
        } elseif ($cnt -gt 0) {
            $btn.BackColor = [System.Drawing.Color]::FromArgb(254, 243, 199)
            $btn.ForeColor = [System.Drawing.Color]::FromArgb(146, 64, 14)
        } else {
            $btn.BackColor = [System.Drawing.Color]::FromArgb(241, 245, 249)
            $btn.ForeColor = [System.Drawing.Color]::FromArgb(30, 41, 59)
        }
    }
}

function Load-CalibrationInputs {
    $p = $script:Profiles[$script:ActiveRoll]
    $panelCal.Text = "2. Posisi Terkunci untuk Gulungan $($script:ActiveRoll) (Tidak Memengaruhi Gulungan Lain)"
    $numLeftM.Value = [decimal]$p.LeftMarginMm
    $numVGap.Value = [decimal]$p.VerticalGapMm
    $isBox = ($script:ActiveRoll -ne 'INT')
    $numQrX.Enabled = $isBox
    $numQrY.Enabled = $isBox
    $numQrX.Value = [decimal]$p.QrOffsetXMm
    $numQrY.Value = [decimal]$p.QrOffsetYMm
}

function Select-Roll {
    param([string]$Roll)
    $script:ActiveRoll = $Roll
    Set-ActiveRollFile -PrinterName ([string]$cmbPrinter.SelectedItem) -Roll $Roll
    Refresh-RollButtons
    Load-CalibrationInputs
    Write-AgentLog "Gulungan aktif diubah ke $Roll."
    if ($script:Connected) {
        Poll-QueueAndPrint
    }
}

function Invoke-ApiLogin {
    $base = $txtUrl.Text.Trim().TrimEnd('/')
    if (!(Test-AllowedAppUrl -UrlText $base)) {
        throw 'Gunakan HTTPS atau alamat LAN/lokal (http://192.168.x.x / 10.x.x.x / localhost).'
    }
    $body = @{ email = $txtEmail.Text.Trim(); password = $txtPass.Text } | ConvertTo-Json
    $session = $null
    Invoke-RestMethod -Uri "$base/api/v1/auth/login" -Method Post -ContentType 'application/json' -Body $body -SessionVariable session | Out-Null
    $script:AuthSession = $session
}

function Print-ClaimedJob {
    param($Job, [string]$PrinterName)
    $ns = ([string]$Job.namespace).ToUpperInvariant()
    if ($ns -eq 'NG') { $ns = 'INT' }
    $profile = $script:Profiles[$ns]

    $ids = [System.Collections.Generic.List[string]]::new()
    $captions = [System.Collections.Generic.List[string]]::new()
    $matrices = [System.Collections.Generic.List[string[]]]::new()
    foreach ($page in $Job.pages) {
        $ids.Add([string]$page.id)
        $cap = if ($page.caption) { [string]$page.caption } else { [ArgoxPplb]::FormatCaption([string]$page.id) }
        $captions.Add($cap)
        $matrices.Add([string[]]$page.rows)
    }

    $docName = "Trace $ns $($Job.batchId)"
    $progressCb = [Action[int, int]]{
        param($done, $total)
        $lblConnStatus.Text = "Mencetak $ns ($($Job.batchId)): $done / $total label..."
        [System.Windows.Forms.Application]::DoEvents()
    }

    if ($ns -eq 'INT') {
        [ArgoxPplb]::SendIntBatched($PrinterName, $docName,
            $ids.ToArray(), $captions.ToArray(), $matrices.ToArray(),
            [double]$profile.MediaWidthMm, [double]$profile.WidthMm, [double]$profile.HeightMm,
            [double]$profile.GapMm, [double]$profile.VerticalGapMm, [double]$profile.LeftMarginMm,
            [int]$profile.Columns, 25, $progressCb)
        return
    }

    $boxTemplates = @{
        INNER = @{ Width = 75.0; Height = 75.0; QrLeft = 6.0; QrTop = 58.6; QrSize = 11.8; Rotate = $false; Columns = 1; ColumnGap = 0.0 }
        OUTER = @{ Width = 130.0; Height = 50.0; QrLeft = 66.0; QrTop = 37.5; QrSize = 8.6; Rotate = $true; Columns = 2; ColumnGap = 5.0 }
    }
    $tpl = $boxTemplates[$ns]
    $pole = ([string]$Job.pole).ToLowerInvariant()
    $imgPath = Join-Path $TemplateDir ("{0}-{1}.jpg" -f $ns.ToLowerInvariant(), $pole)
    if (!$pole -or !(Test-Path -LiteralPath $imgPath)) {
        throw "Template stiker untuk $ns pole '$pole' tidak ditemukan ($imgPath)."
    }

    [ArgoxPplb]::SendTemplateBatched($PrinterName, $docName, $imgPath,
        $ids.ToArray(), $captions.ToArray(), $matrices.ToArray(),
        [double]$tpl.Width, [double]$tpl.Height,
        [double]$tpl.QrLeft + [double]$profile.QrOffsetXMm,
        [double]$tpl.QrTop + [double]$profile.QrOffsetYMm,
        [double]$tpl.QrSize, [bool]$tpl.Rotate, [int]$tpl.Columns, [double]$tpl.ColumnGap,
        [double]$profile.LeftMarginMm, [double]$profile.VerticalGapMm, 25, $progressCb)
}

function Poll-QueueAndPrint {
    if (!$script:Connected -or $script:BusyPrinting) { return }
    $base = $txtUrl.Text.Trim().TrimEnd('/')
    $printerName = [string]$cmbPrinter.SelectedItem
    try {
        $queue = Invoke-RestMethod -Uri "$base/api/v1/labels/usb-queue" -WebSession $script:AuthSession
        $script:PendingCounts['INT'] = [int]($queue.pendingCounts.INT)
        $script:PendingCounts['INNER'] = [int]($queue.pendingCounts.INNER)
        $script:PendingCounts['OUTER'] = [int]($queue.pendingCounts.OUTER)
        Refresh-RollButtons

        $activeCount = [int]$script:PendingCounts[$script:ActiveRoll]
        if ($activeCount -le 0) {
            $lblConnStatus.Text = "Terhubung ($base) — Siap mencetak roll $($script:ActiveRoll)"
            return
        }

        $printerErr = Test-PrinterReady -PrinterName $printerName
        if ($printerErr) {
            $lblConnStatus.Text = $printerErr
            return
        }

        $script:BusyPrinting = $true
        $claimBody = @{ roll = $script:ActiveRoll } | ConvertTo-Json
        $claimed = Invoke-RestMethod -Uri "$base/api/v1/labels/usb-queue/claim-next" -Method Post `
            -ContentType 'application/json' -Body $claimBody -WebSession $script:AuthSession
        $job = $claimed.job
        if ($null -eq $job) { return }

        $jobId = [string]$job.jobId
        Write-AgentLog "Mengambil job $jobId ($($job.namespace) • $($job.batchId) • $($job.quantity) label)..."
        $state = 'FAILED'
        try {
            Print-ClaimedJob -Job $job -PrinterName $printerName
            $state = 'SPOOLED'
            Write-AgentLog "Selesai kirim ke Argox: $($job.batchId) ($($job.quantity) label) [SPOOLED]."
        } catch {
            $state = 'FAILED'
            Write-AgentLog "GAGAL cetak $($job.batchId): $($_.Exception.Message)"
        } finally {
            try {
                $reportBody = @{ state = $state } | ConvertTo-Json
                Invoke-RestMethod -Uri "$base/api/v1/labels/print-jobs/$jobId/usb/report" -Method Post `
                    -ContentType 'application/json' -Body $reportBody -WebSession $script:AuthSession | Out-Null
            } catch {
                Write-AgentLog "Peringatan: gagal melapor status $state untuk job $jobId."
            }
        }
    } catch {
        $msg = $_.Exception.Message
        if ($msg -match '401' -or $msg -match 'Unauthorized') {
            try {
                Invoke-ApiLogin
                Write-AgentLog 'Sesi diperbarui otomatis.'
            } catch {
                $lblConnStatus.Text = "Sesi habis / gagal login ulang: $($_.Exception.Message)"
            }
        } else {
            $lblConnStatus.Text = "Gagal cek antrean: $msg"
        }
    } finally {
        $script:BusyPrinting = $false
    }
}

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({ Poll-QueueAndPrint })

function Start-AgentConnection {
    $printerName = [string]$cmbPrinter.SelectedItem
    if ([string]::IsNullOrWhiteSpace($printerName)) {
        [System.Windows.Forms.MessageBox]::Show('Pilih printer ARGOX terlebih dahulu.', 'Perhatian') | Out-Null
        return
    }
    try {
        $btnConnect.Enabled = $false
        Invoke-ApiLogin
        Save-AgentConfig -AppUrl $txtUrl.Text.Trim() -PrinterName $printerName -Email $txtEmail.Text.Trim() `
            -PlainPassword $txtPass.Text -AutoConnect $true
        $script:Connected = $true
        $btnConnect.Text = 'Berhenti'
        $btnConnect.BackColor = [System.Drawing.Color]::FromArgb(185, 28, 28)
        $txtUrl.Enabled = $false
        $txtEmail.Enabled = $false
        $txtPass.Enabled = $false
        $cmbPrinter.Enabled = $false
        $script:ActiveRoll = Get-ActiveRoll -PrinterName $printerName
        Refresh-RollButtons
        Load-CalibrationInputs
        Write-AgentLog "Terhubung ke $($txtUrl.Text.Trim()) | Printer: $printerName | Roll aktif: $($script:ActiveRoll)"
        $timer.Start()
        Poll-QueueAndPrint
    } catch {
        [System.Windows.Forms.MessageBox]::Show("Gagal terhubung: $($_.Exception.Message)", 'Error Koneksi') | Out-Null
    } finally {
        $btnConnect.Enabled = $true
    }
}

function Stop-AgentConnection {
    $timer.Stop()
    $script:Connected = $false
    $btnConnect.Text = 'Hubungkan & Auto-Print'
    $btnConnect.BackColor = [System.Drawing.Color]::FromArgb(22, 101, 52)
    $txtUrl.Enabled = $true
    $txtEmail.Enabled = $true
    $txtPass.Enabled = $true
    $cmbPrinter.Enabled = $true
    $lblConnStatus.Text = 'Status: Dihentikan oleh operator'
    Write-AgentLog 'Auto-Print dihentikan.'
}

$btnConnect.Add_Click({
    if ($script:Connected) { Stop-AgentConnection }
    else { Start-AgentConnection }
})

$btnRollInt.Add_Click({ Select-Roll -Roll 'INT' })
$btnRollInner.Add_Click({ Select-Roll -Roll 'INNER' })
$btnRollOuter.Add_Click({ Select-Roll -Roll 'OUTER' })

$cmbPrinter.Add_SelectedIndexChanged({
    $script:ActiveRoll = Get-ActiveRoll -PrinterName ([string]$cmbPrinter.SelectedItem)
    Refresh-RollButtons
    Load-CalibrationInputs
})

$btnSaveCal.Add_Click({
    $p = $script:Profiles[$script:ActiveRoll]
    $p.LeftMarginMm = [double]$numLeftM.Value
    $p.VerticalGapMm = [double]$numVGap.Value
    $p.QrOffsetXMm = [double]$numQrX.Value
    $p.QrOffsetYMm = [double]$numQrY.Value
    Save-Profiles -Profiles $script:Profiles
    Write-AgentLog "Posisi roll $($script:ActiveRoll) disimpan (MarginKiri=$($p.LeftMarginMm)mm, Gap=$($p.VerticalGapMm)mm, QrX=$($p.QrOffsetXMm)mm, QrY=$($p.QrOffsetYMm)mm)."
})

$btnTestPrint.Add_Click({
    $printerName = [string]$cmbPrinter.SelectedItem
    $err = Test-PrinterReady -PrinterName $printerName
    if ($err) {
        [System.Windows.Forms.MessageBox]::Show($err, 'Printer Belum Siap') | Out-Null
        return
    }
    try {
        $data = [ArgoxPplb]::BuildTestRow($script:ActiveRoll, $TemplateDir,
            [double]$numLeftM.Value, [double]$numVGap.Value,
            [double]$numQrX.Value, [double]$numQrY.Value)
        [ArgoxPplb]::Send($printerName, "Tes Kalibrasi $($script:ActiveRoll)", $data)
        Write-AgentLog "Tes cetak 1 baris $($script:ActiveRoll) dikirim ke $printerName."
    } catch {
        [System.Windows.Forms.MessageBox]::Show("Tes cetak gagal: $($_.Exception.Message)", 'Error Cetak') | Out-Null
    }
})

$form.Add_Shown({
    $script:ActiveRoll = Get-ActiveRoll -PrinterName ([string]$cmbPrinter.SelectedItem)
    Refresh-RollButtons
    Load-CalibrationInputs
    if ($script:Config.AutoConnect -and $txtEmail.Text -and $txtPass.Text -and $cmbPrinter.SelectedItem) {
        Start-AgentConnection
    }
})

$form.Add_FormClosing({
    $timer.Stop()
    $timer.Dispose()
})

[void]$form.ShowDialog()
