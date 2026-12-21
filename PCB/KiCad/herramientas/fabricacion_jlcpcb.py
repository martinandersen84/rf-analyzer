"""Genera los archivos para JLCPCB en PCB/KiCad/fabricacion/:
gerbers + taladros en un zip, BOM y CPL con columnas de JLCPCB.
Uso: python herramientas/fabricacion_jlcpcb.py   (con kicad-cli en la ruta de KiCad 10)
"""
import csv, os, subprocess, zipfile, re, shutil, collections
HERE = os.path.dirname(os.path.abspath(__file__))
PRJ = os.path.dirname(HERE)
CLI = r"C:\Program Files\KiCad\10.0\bin\kicad-cli.exe"
PCB = os.path.join(PRJ, "AnalizadorRF.kicad_pcb")
SCH = os.path.join(PRJ, "AnalizadorRF.kicad_sch")
OUT = os.path.join(PRJ, "fabricacion")
GER = os.path.join(OUT, "gerbers")
NAME = "USBMultitool_v2.0"
# J2: pads ICSP, no hay pieza. J3-J9: tiras de pines y zocalo de insercion, a mano.
# A mano en el prototipo: SW1 y SW2 (pulsadores), F1 (fusible de 500 mA del cajon) y RV1
# (potenciometro Bourns 3313J, no esta en la biblioteca de JLCPCB).
# U1 (PIC16F1459-I/SS, C152208) tambien a mano: JLCPCB no tiene existencias.
NO_MONTAR = {"U1", "J2", "J3", "J4", "J5", "J6", "J7", "J8", "J9", "JP1", "SW1", "SW2", "F1", "RV1"}

shutil.rmtree(GER, ignore_errors=True)
os.makedirs(GER, exist_ok=True)
run = lambda *a: subprocess.run([CLI, *a], check=True, capture_output=True)
run("pcb", "export", "gerbers", "--layers", "F.Cu,B.Cu,F.Paste,B.Paste,F.SilkS,B.SilkS,F.Mask,B.Mask,Edge.Cuts",
    "--subtract-soldermask", "--no-netlist", "-o", GER, PCB)
run("pcb", "export", "drill", "--format", "excellon", "--excellon-units", "mm", "--excellon-separate-th",
    "--generate-map", "--map-format", "gerberx2", "-o", GER + os.sep, PCB)
zpath = os.path.join(OUT, NAME + "_gerbers.zip")
with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
    for f in sorted(os.listdir(GER)):
        z.write(os.path.join(GER, f), f)

# BOM: agrupado por valor, huella y LCSC
tmp = os.path.join(OUT, "_bom.csv")
run("sch", "export", "bom", "--fields", "Reference,Value,Footprint,LCSC", "--group-by", "Value,Footprint,LCSC",
    "--ref-range-delimiter", "", "-o", tmp, SCH)
rows = list(csv.DictReader(open(tmp, encoding="utf-8")))
os.remove(tmp)
with open(os.path.join(OUT, NAME + "_bom.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["Comment", "Designator", "Footprint", "LCSC Part #"])
    for r in rows:
        refs = [x for x in re.split(r"[ ,]+", r["Reference"]) if x and x not in NO_MONTAR]
        if not refs:
            continue
        w.writerow([r["Value"], ",".join(refs), r["Footprint"].split(":")[-1], r["LCSC"]])

# CPL: posiciones de la cara superior.
# JLCPCB coloca cada pieza con el origen y el giro de su huella de EasyEDA. Donde la
# huella de KiCad tiene otro origen u otro giro, se corrige aqui:
# huella KiCad -> (dx, dy en mm en los ejes de la huella KiCad, giro que se suma).
# Sacado comparando los pads de las dos huellas (API de EasyEDA, 14 y 15-12-2026).
# LED_0603_1608Metric (C2286) va tal cual: en EasyEDA el pad 1 es el anodo, pero el catodo cae en el
# mismo lado que en KiCad (hasta el 20-12-2026 se sumaban 180 y D3 salia invertido).
# D_SMA (C8678) y LED_SK6812-EC20_2.0x2.0mm (C2909058, misma huella EasyEDA) coinciden tal cual.
JLC_CORR = {
    "USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A": (0.0, -1.335, 0),  # C2894897
    "SW_TS-1224W": (0.0, -0.5, 180),                              # C2846757: girado 180
    "TSSOP-14_4.4x5mm_P0.65mm": (0.0, 0.0, -90),                  # C637213
    "SOT-23": (0.0, 0.0, 180),                                    # C15127 (15-12-2026)
    "SOT-223-3_TabPin2": (0.0, 0.0, 180),                         # C6186: aleta al otro lado
}
import math
tmp = os.path.join(OUT, "_pos.csv")
run("pcb", "export", "pos", "--format", "csv", "--units", "mm", "--side", "front", "-o", tmp, PCB)
rows = list(csv.DictReader(open(tmp, encoding="utf-8")))
os.remove(tmp)
with open(os.path.join(OUT, NAME + "_cpl.csv"), "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["Designator", "Mid X", "Mid Y", "Layer", "Rotation"])
    for r in rows:
        if r["Ref"] in NO_MONTAR:
            continue
        x, y, rot = float(r["PosX"]), float(r["PosY"]), float(r["Rot"])
        dx, dy, drot = JLC_CORR.get(r["Package"], (0.0, 0.0, 0))
        t = math.radians(rot)
        # ejes de la huella con Y hacia abajo; el CPL lleva Y hacia arriba
        x += dx * math.cos(t) + dy * math.sin(t)
        y -= -dx * math.sin(t) + dy * math.cos(t)
        w.writerow([r["Ref"], f"{x:.3f}mm", f"{y:.3f}mm", "Top", f"{(rot + drot) % 360:.0f}"])
print("listo:", sorted(os.listdir(OUT)))
