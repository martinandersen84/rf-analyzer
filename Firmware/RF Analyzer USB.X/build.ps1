# Compila el firmware USB del analizador con el compilador de consola de CCS.
# Uso:  .\build.ps1        -> build\rf_analyzer_usb_hid.hex (HID, la variante elegida)
#       .\build.ps1 -Cdc   -> build\rf_analyzer_usb_cdc.hex (CDC: puerto COM virtual, alternativa)
# Las dos son apps para el bootloader HID del MuRF.
# Grabar: .\flash.ps1 (HID) o .\flash.ps1 -Cdc, sin tocar la placa.
param([switch]$Cdc)
$ErrorActionPreference = 'Stop'
$ccs = 'C:\Program Files (x86)\PICC\CCSCON.exe'
$out = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item (Join-Path $out 'main.*') -ErrorAction SilentlyContinue
$args = @("out=`"$out`"", 'main.c', '+FM', '+EA', '+Y=9', '+T', '+A', '+M', '-J', '-Z', '-P')
$args += if ($Cdc) { '#RFA_HID=0' } else { '#RFA_HID=1' }
$name = if ($Cdc) { 'rf_analyzer_usb_cdc' } else { 'rf_analyzer_usb_hid' }
Start-Process -Wait -NoNewWindow -FilePath $ccs -WorkingDirectory $PSScriptRoot -ArgumentList $args `
    -RedirectStandardOutput (Join-Path $out 'ccs.txt') | Out-Null
$hex = Join-Path $out 'main.hex'
if (-not (Test-Path $hex)) { Get-Content (Join-Path $out 'main.err') -ErrorAction SilentlyContinue; Get-Content (Join-Path $out 'ccs.txt'); throw 'Fallo al compilar' }
Copy-Item $hex (Join-Path $out "$name.hex") -Force
"$name.hex"
Get-Content (Join-Path $out 'main.err') | Select-String 'Error|Warning|Memory|Build'
