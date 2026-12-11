# Compila el firmware USB (CDC) del analizador con el compilador de consola de CCS.
# Uso:  .\build.ps1        -> build\rf_analyzer_usb.hex     (CDC: puerto COM virtual)
#       .\build.ps1 -Hid   -> build\rf_analyzer_usb_hid.hex (HID: informes de 64 bytes)
# Las dos son apps para el bootloader HID del MuRF.
# Grabar: con el bootloader activo, MuRF\Frimware\MuRF.X\tools\murf_flash.ps1 build\rf_analyzer_usb.hex
# (para pasar al bootloader desde este firmware: orden FF 55 52 46 41 FF 42, o SYNC 2 s)
param([switch]$Hid)
$ErrorActionPreference = 'Stop'
$ccs = 'C:\Program Files (x86)\PICC\CCSCON.exe'
$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item (Join-Path $out 'main.*') -ErrorAction SilentlyContinue
$args = @("out=`"$out`"", 'main.c', '+FM', '+EA', '+Y=9', '+T', '+A', '+M', '-J', '-Z', '-P')
if ($Hid) { $args += '#RFA_HID=1' }
$name = if ($Hid) { 'rf_analyzer_usb_hid' } else { 'rf_analyzer_usb' }
Start-Process -Wait -NoNewWindow -FilePath $ccs -WorkingDirectory $PSScriptRoot -ArgumentList $args `
    -RedirectStandardOutput (Join-Path $out 'ccs.txt') | Out-Null
$hex = Join-Path $out 'main.hex'
if (-not (Test-Path $hex)) { Get-Content (Join-Path $out 'main.err') -ErrorAction SilentlyContinue; Get-Content (Join-Path $out 'ccs.txt'); throw 'Fallo al compilar' }
Copy-Item $hex (Join-Path $out "$name.hex") -Force
"$name.hex"
Get-Content (Join-Path $out 'main.err') | Select-String 'Error|Warning|Memory|Build'
