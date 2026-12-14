# Actualiza el firmware USB del analizador sin tocar la placa (como murf_flash con el MuRF).
# Uso:  .\flash.ps1                 -> graba build\rf_analyzer_usb_hid.hex (HID)
#       .\flash.ps1 -Cdc            -> graba build\rf_analyzer_usb_cdc.hex (CDC)
#       .\flash.ps1 otro.hex [-Port COM7]
# Vale para pasar de una variante a la otra.
#
# 1. Si el analizador esta funcionando, le manda la orden de entrar en el bootloader
#    (FF 55 52 46 41 FF 42): por el puerto COM (CDC, 04D8:000A) o en un informe HID
#    (HID, 04D8:003F).
# 2. Espera al bootloader HID y graba con murf_flash.ps1 del MuRF (mismo bootloader).
# 3. Espera a que vuelva el analizador (COM o HID) y comprueba la identidad.
# Si ya esta en el bootloader (por ejemplo, tras pulsar SYNC 2 s), empieza en el paso 2.
param(
    [Parameter(Position = 0)][string]$Hex,
    [switch]$Cdc,
    [string]$Port,
    [string]$MurfTools,
    [int]$Esperar = 15000
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Hex) { $Hex = Join-Path $here $(if ($Cdc) { 'build\rf_analyzer_usb_cdc.hex' } else { 'build\rf_analyzer_usb_hid.hex' }) }
if (-not $MurfTools) { $MurfTools = Join-Path $here '..\..\..\MuRF\Frimware\MuRF.X\tools' }
$Hex = (Resolve-Path $Hex).Path
$flash = Join-Path $MurfTools 'murf_flash.ps1'
if (-not (Test-Path $flash)) { throw "No encuentro murf_flash.ps1 en $MurfTools (usa -MurfTools)" }
if (-not ('MurfHid' -as [type])) { Add-Type -TypeDefinition (Get-Content (Join-Path $MurfTools 'MurfHid.cs') -Raw) }

$CdcId = 'VID_04D8&PID_000A'
$HidId = 'vid_04d8&pid_003f'
$BootCmd = [byte[]](0xFF, 0x55, 0x52, 0x46, 0x41, 0xFF, 0x42)
$IdentCmd = [byte[]](0xFF, 0x55, 0x52, 0x46, 0x41, 0, 0)

function Find-AnalyzerPort {
    $d = Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPDeviceID -match $CdcId -and $_.Name -match '\((COM\d+)\)' } | Select-Object -First 1
    if ($d) { $null = $d.Name -match '\((COM\d+)\)'; $Matches[1] }
}
function Find-AnalyzerHid {
    [MurfHid].GetMethod('Paths', [Reflection.BindingFlags]'NonPublic,Static').Invoke($null, @()) |
        Where-Object { $_ -match $HidId } | Select-Object -First 1
}
function Send-HidBytes($dev, [byte[]]$bytes) {
    $r = New-Object byte[] 65; $r[1] = $bytes.Length; [Array]::Copy($bytes, 0, $r, 2, $bytes.Length); $dev.Write($r)
}
function Wait-Until([scriptblock]$Cond, [int]$Ms) {
    $fin = (Get-Date).AddMilliseconds($Ms)
    while ((Get-Date) -lt $fin) { $r = & $Cond; if ($r) { return $r }; Start-Sleep -Milliseconds 200 }
}

# --- 1. Al bootloader ---
if (-not [MurfHid]::FindBootloader()) {
    if (-not $Port) { $Port = Find-AnalyzerPort }
    $hid = if (-not $Port) { Find-AnalyzerHid }
    if ($Port) {
        "Pasando el analizador de $Port al bootloader..."
        $sp = New-Object System.IO.Ports.SerialPort $Port, 250000, 'None', 8, 'One'
        $sp.Open()
        $sp.Write($BootCmd, 0, $BootCmd.Length)
        Start-Sleep -Milliseconds 200
        try { $sp.Close() } catch {}     # el puerto desaparece al reiniciarse
    }
    elseif ($hid) {
        'Pasando el analizador HID al bootloader...'
        $dev = New-Object MurfHid $hid
        try { Send-HidBytes $dev $BootCmd } finally { try { $dev.Dispose() } catch {} }
    }
    else { throw 'No hay ningun analizador USB (CDC 04D8:000A o HID 04D8:003F) ni bootloader conectado' }
    if (-not (Wait-Until { [MurfHid]::FindBootloader() } $Esperar)) {
        throw "El bootloader no ha aparecido en $($Esperar / 1000) s (firmware sin la orden BOOT? pulsa SYNC 2 s)"
    }
    Start-Sleep -Milliseconds 500        # que Windows termine de instalarlo
}

# --- 2. Grabar (murf_flash espera a la app HID del MuRF, que aqui no aparece) ---
& $flash $Hex -Esperar 2000 | Where-Object { $_ -notmatch 'la app no ha aparecido' }

# --- 3. Comprobar ---
$found = Wait-Until { $p = Find-AnalyzerPort; if ($p) { "COM:$p" } else { $h = Find-AnalyzerHid; if ($h) { "HID:$h" } } } $Esperar
if (-not $found) { throw "Grabado, pero el analizador no ha vuelto en $($Esperar / 1000) s" }
Start-Sleep -Milliseconds 300
$r = $null
if ($found.StartsWith('COM:')) {
    $Port = $found.Substring(4); $where = $Port
    $sp = New-Object System.IO.Ports.SerialPort $Port, 250000, 'None', 8, 'One'
    $sp.ReadTimeout = 500; $sp.Open()
    $sp.Write($IdentCmd, 0, $IdentCmd.Length)
    $r = New-Object byte[] 13; $n = 0
    try { while ($n -lt 13) { $n += $sp.Read($r, $n, 13 - $n) } } catch {}
    $sp.Close()
    if ($n -ne 13) { $r = $null }
}
else {
    $where = 'HID'
    $dev = New-Object MurfHid $found.Substring(4)
    try {
        Send-HidBytes $dev $IdentCmd
        $rep = $dev.Read(1000)
        if ($rep -ne $null -and $rep[1] -ge 13) { $r = $rep[2..14] }
    } finally { $dev.Dispose() }
}
if ($r -ne $null -and $r[5] -eq 0x52) { "Analizador en $where, capacidades 0x{0:X2}" -f $r[12] }
else { "Analizador en $where, pero no ha contestado a la identidad" }
