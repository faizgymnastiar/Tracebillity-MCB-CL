#requires -Version 5.1
<#
.SYNOPSIS
    Aplikasi desktop otomatis untuk mencetak label INT, INNER, dan OUTER ke printer ARGOX X-3200 PPLB.
#>
[CmdletBinding()]
param(
    [string]$TemplateDir = ''
)

$ErrorActionPreference = 'Stop'
# $PSScriptRoot masih kosong di nilai bawaan param saat dijalankan dengan powershell -File (5.1).
if (!$TemplateDir) { $TemplateDir = Join-Path $PSScriptRoot 'templates' }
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
            ScalePercent  = 92.0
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
        AppUrl2     = 'http://192.168.1.198:8186'
        Email2      = ''
        PasswordEnc2 = ''
        AutoConnect = $false
    }
    if (Test-Path -LiteralPath $script:ConfigPath) {
        try {
            $raw = Get-Content -LiteralPath $script:ConfigPath -Raw | ConvertFrom-Json
            if ($raw.AppUrl) { $cfg.AppUrl = [string]$raw.AppUrl }
            if ($raw.PrinterName) { $cfg.PrinterName = [string]$raw.PrinterName }
            if ($raw.Email) { $cfg.Email = [string]$raw.Email }
            if ($raw.PasswordEnc) { $cfg.PasswordEnc = [string]$raw.PasswordEnc }
            if ($null -ne $raw.AppUrl2) { $cfg.AppUrl2 = [string]$raw.AppUrl2 }
            if ($raw.Email2) { $cfg.Email2 = [string]$raw.Email2 }
            if ($raw.PasswordEnc2) { $cfg.PasswordEnc2 = [string]$raw.PasswordEnc2 }
            if ($null -ne $raw.AutoConnect) { $cfg.AutoConnect = [bool]$raw.AutoConnect }
        } catch {
            # Gunakan default bila config rusak.
        }
    }
    return $cfg
}

function Save-AgentConfig {
    param([string]$PrinterName, [object[]]$Sites, [bool]$AutoConnect)
    New-Item -ItemType Directory -Force -Path $script:UserFolder | Out-Null
    $enc = foreach ($site in $Sites) {
        $plain = $site.TxtPass.Text
        if ([string]::IsNullOrEmpty($plain)) { '' }
        else { ConvertFrom-SecureString -SecureString (ConvertTo-SecureString -String $plain -AsPlainText -Force) }
    }
    # Kunci tanpa akhiran "2" sama dengan aplikasi lama, jadi pengaturan Web 1 yang tersimpan tetap terbaca.
    @{
        AppUrl       = $Sites[0].TxtUrl.Text.Trim()
        Email        = $Sites[0].TxtEmail.Text.Trim()
        PasswordEnc  = @($enc)[0]
        AppUrl2      = $Sites[1].TxtUrl.Text.Trim()
        Email2       = $Sites[1].TxtEmail.Text.Trim()
        PasswordEnc2 = @($enc)[1]
        PrinterName  = $PrinterName
        AutoConnect  = $AutoConnect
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
$script:Connected = $false
$script:BusyPrinting = $false
$script:ActiveRoll = 'INT'
$script:PendingCounts = @{ INT = 0; INNER = 0; OUTER = 0 }

# ---------------------------------------------------------------------------
# GUI Form
# ---------------------------------------------------------------------------
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Argox Auto-Print — Traceability MCB-CL'
$form.Size = New-Object System.Drawing.Size(820, 702)
$form.MinimumSize = New-Object System.Drawing.Size(780, 662)
$form.StartPosition = 'CenterScreen'
$form.Font = New-Object System.Drawing.Font('Segoe UI', 9.5)

$panelConn = New-Object System.Windows.Forms.GroupBox
$panelConn.Text = 'Koneksi Server dan Printer (kosongkan baris web yang tidak dipakai)'
$panelConn.Location = New-Object System.Drawing.Point(14, 10)
$panelConn.Size = New-Object System.Drawing.Size(776, 144)
$form.Controls.Add($panelConn)

$lblPrn = New-Object System.Windows.Forms.Label
$lblPrn.Text = 'Printer:'
$lblPrn.Location = New-Object System.Drawing.Point(14, 26)
$lblPrn.Size = New-Object System.Drawing.Size(82, 22)
$panelConn.Controls.Add($lblPrn)

$cmbPrinter = New-Object System.Windows.Forms.ComboBox
$cmbPrinter.Location = New-Object System.Drawing.Point(100, 23)
$cmbPrinter.Size = New-Object System.Drawing.Size(480, 24)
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

$btnConnect = New-Object System.Windows.Forms.Button
$btnConnect.Text = 'Hubungkan & Auto-Print'
$btnConnect.Location = New-Object System.Drawing.Point(598, 21)
$btnConnect.Size = New-Object System.Drawing.Size(161, 29)
$btnConnect.BackColor = [System.Drawing.Color]::FromArgb(22, 101, 52)
$btnConnect.ForeColor = [System.Drawing.Color]::White
$btnConnect.FlatStyle = 'Flat'
$panelConn.Controls.Add($btnConnect)

function New-SiteRow {
    # Satu baris koneksi: alamat web, email, dan password. Status login/antrean disimpan per web.
    param([string]$Name, [int]$Top, [string]$Url, [string]$Email, [string]$PasswordEnc)
    $site = @{
        Name    = $Name
        Session = $null
        RetryAt = [DateTime]::MinValue
        Enabled = $false
        Error   = ''
        Pending = @{ INT = 0; INNER = 0; OUTER = 0 }
    }
    $specs = @(
        @{ Key = $null;      Text = "${Name} URL:"; X = 14;  W = 82 },
        @{ Key = 'TxtUrl';   Text = $Url;           X = 100; W = 236 },
        @{ Key = $null;      Text = 'Email:';       X = 346; W = 44 },
        @{ Key = 'TxtEmail'; Text = $Email;         X = 392; W = 170 },
        @{ Key = $null;      Text = 'Password:';    X = 572; W = 66 },
        @{ Key = 'TxtPass';  Text = '';             X = 640; W = 119 }
    )
    foreach ($s in $specs) {
        if ($s.Key) { $ctl = New-Object System.Windows.Forms.TextBox } else { $ctl = New-Object System.Windows.Forms.Label }
        $offset = if ($s.Key) { 0 } else { 3 }
        $ctl.Location = New-Object System.Drawing.Point($s.X, ($Top + $offset))
        $ctl.Size = New-Object System.Drawing.Size($s.W, 24)
        $ctl.Text = $s.Text
        $panelConn.Controls.Add($ctl)
        if ($s.Key) { $site[$s.Key] = $ctl }
    }
    $site.TxtPass.UseSystemPasswordChar = $true
    $site.TxtPass.Text = Unprotect-SavedPassword -Enc $PasswordEnc
    return $site
}

$script:Sites = @(
    (New-SiteRow -Name 'Web 1' -Top 55 -Url $script:Config.AppUrl -Email $script:Config.Email -PasswordEnc $script:Config.PasswordEnc),
    (New-SiteRow -Name 'Web 2' -Top 86 -Url $script:Config.AppUrl2 -Email $script:Config.Email2 -PasswordEnc $script:Config.PasswordEnc2)
)

$lblConnStatus = New-Object System.Windows.Forms.Label
$lblConnStatus.Text = 'Status: Belum terhubung'
$lblConnStatus.Location = New-Object System.Drawing.Point(14, 117)
$lblConnStatus.Size = New-Object System.Drawing.Size(745, 22)
$lblConnStatus.ForeColor = [System.Drawing.Color]::FromArgb(71, 85, 105)
$panelConn.Controls.Add($lblConnStatus)

# ---------------------------------------------------------------------------
# Panel Pilih Gulungan Stiker (3 tombol besar)
# ---------------------------------------------------------------------------
$panelRolls = New-Object System.Windows.Forms.GroupBox
$panelRolls.Text = '1. Pilih Gulungan Stiker yang Sedang Terpasang di Printer ARGOX'
$panelRolls.Location = New-Object System.Drawing.Point(14, 162)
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
$panelCal.Location = New-Object System.Drawing.Point(14, 304)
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
$lblQrX.Text = 'Geser QR X:'
$lblQrX.Location = New-Object System.Drawing.Point(14, 62)
$lblQrX.Size = New-Object System.Drawing.Size(78, 22)
$panelCal.Controls.Add($lblQrX)

$numQrX = New-Object System.Windows.Forms.NumericUpDown
$numQrX.Location = New-Object System.Drawing.Point(94, 59)
$numQrX.Size = New-Object System.Drawing.Size(60, 24)
$numQrX.DecimalPlaces = 1
$numQrX.Increment = [decimal]0.5
$numQrX.Minimum = [decimal]-10
$numQrX.Maximum = [decimal]10
$panelCal.Controls.Add($numQrX)

$lblQrY = New-Object System.Windows.Forms.Label
$lblQrY.Text = 'QR Y:'
$lblQrY.Location = New-Object System.Drawing.Point(164, 62)
$lblQrY.Size = New-Object System.Drawing.Size(42, 22)
$panelCal.Controls.Add($lblQrY)

$numQrY = New-Object System.Windows.Forms.NumericUpDown
$numQrY.Location = New-Object System.Drawing.Point(208, 59)
$numQrY.Size = New-Object System.Drawing.Size(60, 24)
$numQrY.DecimalPlaces = 1
$numQrY.Increment = [decimal]0.5
$numQrY.Minimum = [decimal]-10
$numQrY.Maximum = [decimal]10
$panelCal.Controls.Add($numQrY)

$lblScale = New-Object System.Windows.Forms.Label
$lblScale.Text = 'Skala Outer (%):'
$lblScale.Location = New-Object System.Drawing.Point(312, 62)
$lblScale.Size = New-Object System.Drawing.Size(112, 22)
$panelCal.Controls.Add($lblScale)

$numScale = New-Object System.Windows.Forms.NumericUpDown
$numScale.Location = New-Object System.Drawing.Point(426, 59)
$numScale.Size = New-Object System.Drawing.Size(72, 24)
$numScale.Minimum = [decimal]80
$numScale.Maximum = [decimal]100
$numScale.Value = [decimal]100
$panelCal.Controls.Add($numScale)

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
$lblLog.Location = New-Object System.Drawing.Point(16, 414)
$lblLog.Size = New-Object System.Drawing.Size(200, 20)
$form.Controls.Add($lblLog)

$txtLog = New-Object System.Windows.Forms.TextBox
$txtLog.Location = New-Object System.Drawing.Point(14, 436)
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
        @{ Key = 'INT';   Btn = $btnRollInt;   Title = 'INT / NG (QR 20x10 • 4 Kolom)' },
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
    # Hanya desain Outer yang bisa dikecilkan; roll lain selalu 100%.
    $numScale.Enabled = ($script:ActiveRoll -eq 'OUTER')
    $scaleValue = if ($script:ActiveRoll -eq 'OUTER') { [double]$p.ScalePercent } else { 100 }
    $numScale.Value = [decimal][Math]::Min(100, [Math]::Max(80, $scaleValue))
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
    param([hashtable]$Site)
    $base = $Site.TxtUrl.Text.Trim().TrimEnd('/')
    if (!(Test-AllowedAppUrl -UrlText $base)) {
        throw 'Gunakan HTTPS atau alamat LAN/lokal (http://192.168.x.x / 10.x.x.x / localhost).'
    }
    $body = @{ email = $Site.TxtEmail.Text.Trim(); password = $Site.TxtPass.Text } | ConvertTo-Json
    $session = $null
    Invoke-RestMethod -Uri "$base/api/v1/auth/login" -Method Post -ContentType 'application/json' -Body $body `
        -SessionVariable session -TimeoutSec 8 | Out-Null
    $Site.Session = $session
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
    $scale = if ($ns -eq 'OUTER') { [double]$profile.ScalePercent / 100 } else { 1.0 }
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
        [double]$profile.LeftMarginMm, [double]$profile.VerticalGapMm, 25, $progressCb, $scale)
}

function Update-QueueTotals {
    foreach ($key in @('INT', 'INNER', 'OUTER')) {
        $sum = 0
        foreach ($site in $script:Sites) { if ($site.Enabled) { $sum += [int]$site.Pending[$key] } }
        $script:PendingCounts[$key] = $sum
    }
    Refresh-RollButtons
}

function Update-StatusLine {
    param([string]$Extra = '')
    $parts = foreach ($site in $script:Sites) {
        if (!$site.Enabled) { continue }
        if ($site.Error) { "$($site.Name): $($site.Error)" } else { "$($site.Name): terhubung" }
    }
    $tail = if ($Extra) { $Extra } else { "Siap mencetak roll $($script:ActiveRoll)" }
    $lblConnStatus.Text = (@($parts) -join ' | ') + " | $tail"
}

function Invoke-SitePoll {
    # Cek antrean satu web lalu cetak paling banyak satu job. Kegagalan satu web tidak menghentikan web lainnya.
    param([hashtable]$Site, [string]$PrinterName)
    if (!$Site.Enabled -or [DateTime]::Now -lt $Site.RetryAt) { return }
    $base = $Site.TxtUrl.Text.Trim().TrimEnd('/')
    try {
        if ($null -eq $Site.Session) {
            Invoke-ApiLogin -Site $Site
            Write-AgentLog "$($Site.Name) terhubung ke $base."
        }
        $queue = Invoke-RestMethod -Uri "$base/api/v1/labels/usb-queue" -WebSession $Site.Session -TimeoutSec 8
        foreach ($key in @('INT', 'INNER', 'OUTER')) { $Site.Pending[$key] = [int]($queue.pendingCounts.$key) }
        $Site.Error = ''
        Update-QueueTotals

        if ([int]$Site.Pending[$script:ActiveRoll] -le 0) { return }
        $printerErr = Test-PrinterReady -PrinterName $PrinterName
        if ($printerErr) { return $printerErr }

        $claimBody = @{ roll = $script:ActiveRoll } | ConvertTo-Json
        $claimed = Invoke-RestMethod -Uri "$base/api/v1/labels/usb-queue/claim-next" -Method Post `
            -ContentType 'application/json' -Body $claimBody -WebSession $Site.Session
        $job = $claimed.job
        if ($null -eq $job) { return }

        $jobId = [string]$job.jobId
        Write-AgentLog "[$($Site.Name)] Mengambil job $jobId ($($job.namespace) • $($job.batchId) • $($job.quantity) label)..."
        $state = 'FAILED'
        try {
            Print-ClaimedJob -Job $job -PrinterName $PrinterName
            $state = 'SPOOLED'
            Write-AgentLog "[$($Site.Name)] Selesai kirim ke Argox: $($job.batchId) ($($job.quantity) label) [SPOOLED]."
        } catch {
            $state = 'FAILED'
            Write-AgentLog "[$($Site.Name)] GAGAL cetak $($job.batchId): $($_.Exception.Message)"
        } finally {
            try {
                $reportBody = @{ state = $state } | ConvertTo-Json
                Invoke-RestMethod -Uri "$base/api/v1/labels/print-jobs/$jobId/usb/report" -Method Post `
                    -ContentType 'application/json' -Body $reportBody -WebSession $Site.Session | Out-Null
            } catch {
                Write-AgentLog "[$($Site.Name)] Peringatan: gagal melapor status $state untuk job $jobId."
            }
        }
    } catch {
        $msg = $_.Exception.Message
        if ($null -ne $Site.Session -and ($msg -match '401' -or $msg -match 'Unauthorized')) {
            # Sesi habis: login ulang pada putaran berikutnya.
            $Site.Session = $null
            return
        }
        if ($Site.Error -ne $msg) { Write-AgentLog "[$($Site.Name)] Gagal: $msg" }
        $Site.Error = $msg
        $Site.RetryAt = [DateTime]::Now.AddSeconds(20)
        foreach ($key in @('INT', 'INNER', 'OUTER')) { $Site.Pending[$key] = 0 }
        Update-QueueTotals
    }
}

function Poll-QueueAndPrint {
    if (!$script:Connected -or $script:BusyPrinting) { return }
    $printerName = [string]$cmbPrinter.SelectedItem
    $script:BusyPrinting = $true
    try {
        $extra = ''
        foreach ($site in $script:Sites) {
            if (!$script:Connected) { return }
            # Gulungan dibaca ulang sebelum tiap web, termasuk bila dicatat lewat Set-ArgoxRoll.ps1.
            $recorded = Get-ActiveRoll -PrinterName $printerName
            if ($recorded -ne $script:ActiveRoll) {
                $script:ActiveRoll = $recorded
                Refresh-RollButtons
                Load-CalibrationInputs
                Write-AgentLog "Gulungan aktif mengikuti catatan printer: $recorded."
            }
            $result = Invoke-SitePoll -Site $site -PrinterName $printerName
            if ($result) { $extra = [string]$result }
        }
        if ($script:Connected) { Update-StatusLine -Extra $extra }
    } finally {
        $script:BusyPrinting = $false
    }
}

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 2000
$timer.Add_Tick({ Poll-QueueAndPrint })

function Set-ConnectionInputs {
    param([bool]$Enabled)
    foreach ($site in $script:Sites) {
        $site.TxtUrl.Enabled = $Enabled
        $site.TxtEmail.Enabled = $Enabled
        $site.TxtPass.Enabled = $Enabled
    }
    $cmbPrinter.Enabled = $Enabled
}

function Start-AgentConnection {
    $printerName = [string]$cmbPrinter.SelectedItem
    if ([string]::IsNullOrWhiteSpace($printerName)) {
        [System.Windows.Forms.MessageBox]::Show('Pilih printer ARGOX terlebih dahulu.', 'Perhatian') | Out-Null
        return
    }
    foreach ($site in $script:Sites) {
        $site.Enabled = [bool]($site.TxtUrl.Text.Trim() -and $site.TxtEmail.Text.Trim() -and $site.TxtPass.Text)
        $site.Session = $null
        $site.Error = ''
        $site.RetryAt = [DateTime]::MinValue
    }
    $active = @($script:Sites | Where-Object { $_.Enabled })
    if ($active.Count -eq 0) {
        [System.Windows.Forms.MessageBox]::Show('Isi URL, email, dan password minimal untuk satu web.', 'Perhatian') | Out-Null
        return
    }
    $btnConnect.Enabled = $false
    try {
        $errors = @()
        foreach ($site in $active) {
            try {
                Invoke-ApiLogin -Site $site
                Write-AgentLog "$($site.Name) terhubung ke $($site.TxtUrl.Text.Trim())."
            } catch {
                $site.Error = $_.Exception.Message
                $site.RetryAt = [DateTime]::Now.AddSeconds(20)
                $errors += "$($site.Name): $($site.Error)"
                Write-AgentLog "$($site.Name) gagal terhubung: $($site.Error)"
            }
        }
        if ($errors.Count -eq $active.Count) {
            [System.Windows.Forms.MessageBox]::Show("Gagal terhubung.`r`n$($errors -join "`r`n")", 'Error Koneksi') | Out-Null
            return
        }
        Save-AgentConfig -PrinterName $printerName -Sites $script:Sites -AutoConnect $true
        $script:Connected = $true
        $btnConnect.Text = 'Berhenti'
        $btnConnect.BackColor = [System.Drawing.Color]::FromArgb(185, 28, 28)
        Set-ConnectionInputs -Enabled $false
        $script:ActiveRoll = Get-ActiveRoll -PrinterName $printerName
        Refresh-RollButtons
        Load-CalibrationInputs
        Write-AgentLog "Printer: $printerName | Roll aktif: $($script:ActiveRoll)"
        $timer.Start()
        Poll-QueueAndPrint
    } finally {
        $btnConnect.Enabled = $true
    }
}

function Stop-AgentConnection {
    $timer.Stop()
    $script:Connected = $false
    $btnConnect.Text = 'Hubungkan & Auto-Print'
    $btnConnect.BackColor = [System.Drawing.Color]::FromArgb(22, 101, 52)
    Set-ConnectionInputs -Enabled $true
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
    if ($script:ActiveRoll -eq 'OUTER') { $p.ScalePercent = [double]$numScale.Value }
    Save-Profiles -Profiles $script:Profiles
    Write-AgentLog "Posisi roll $($script:ActiveRoll) disimpan (MarginKiri=$($p.LeftMarginMm)mm, Gap=$($p.VerticalGapMm)mm, QrX=$($p.QrOffsetXMm)mm, QrY=$($p.QrOffsetYMm)mm, Skala=$($numScale.Value)%)."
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
            [double]$numQrX.Value, [double]$numQrY.Value, [double]$numScale.Value / 100)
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
    if ($script:Config.AutoConnect -and $cmbPrinter.SelectedItem) {
        Start-AgentConnection
    }
})

$form.Add_FormClosing({
    $timer.Stop()
    $timer.Dispose()
})

[void]$form.ShowDialog()
