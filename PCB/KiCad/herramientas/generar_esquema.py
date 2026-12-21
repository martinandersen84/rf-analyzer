"""Genera el proyecto KiCad del USB Multitool (PIC16F1459): librerias propias y esquema.
Uso: python -I gen_kicad.py <carpeta_destino> <carpeta_symbols_kicad>
"""
import sys, os, re, uuid, json

OUT, KSYM = sys.argv[1], sys.argv[2]
PRJ = "AnalizadorRF"
U = lambda: str(uuid.uuid4())

# ---------------------------------------------------------------- librerias KiCad
_cache = {}
def lib_text(lib):
    if lib not in _cache:
        _cache[lib] = open(os.path.join(KSYM, lib + ".kicad_sym"), encoding="utf-8").read()
    return _cache[lib]

def balanced(s, i):
    d, k = 0, i
    while k < len(s):
        c = s[k]
        if c == '"':
            k += 1
            while s[k] != '"':
                k += 2 if s[k] == '\\' else 1
        elif c == '(':
            d += 1
        elif c == ')':
            d -= 1
            if d == 0:
                return s[i:k + 1]
        k += 1
    raise ValueError("sin cerrar")

def raw_symbol(lib, name, text=None):
    s = text if text is not None else lib_text(lib)
    m = re.search(r'\n\t\(symbol "%s"\n' % re.escape(name), s)
    return balanced(s, m.start() + 2)

def flat_symbol(lib, name, text=None, renumber=None, newname=None, props=None):
    """Simbolo listo para lib_symbols del esquema: sin extends y con nombre Lib:Nombre."""
    s = text if text is not None else lib_text(lib)
    blk = raw_symbol(lib, name, s)
    m = re.search(r'\(extends "([^"]+)"\)', blk)
    if m:
        parent = raw_symbol(lib, m.group(1), s)
        # subunidades del padre, renombradas
        subs = re.findall(r'\n\t\t\(symbol "%s_\d+_\d+"' % re.escape(m.group(1)), parent)
        sub_txt = []
        for mm in re.finditer(r'\n\t\t\(symbol "%s_(\d+_\d+)"' % re.escape(m.group(1)), parent):
            sb = balanced(parent, mm.start() + 3)
            sub_txt.append(sb.replace('(symbol "%s_' % m.group(1), '(symbol "%s_' % name, 1))
        # cabecera del padre (pin_names, flags...) antes de la primera propiedad
        head = parent[:parent.index('(property')]
        head = head.replace('(symbol "%s"' % m.group(1), '(symbol "%s"' % name, 1)
        child_props = re.findall(r'\(property "[^"]*".*?\n\t\t\)', blk, re.S)
        child_props = [balanced(blk, blk.index(p)) for p in child_props]
        blk = head + "\n\t\t".join(child_props) + "\n\t\t" + "\n\t\t".join(sub_txt) + "\n\t\t(embedded_fonts no)\n\t)"
    nm = newname or name
    if newname:
        blk = blk.replace('(symbol "%s"' % name, '(symbol "%s"' % nm, 1)
        blk = re.sub(r'\(symbol "%s_(\d+_\d+)"' % re.escape(name), r'(symbol "%s_\1"' % nm, blk)
    if renumber:
        blk = re.sub(r'\(number "(\w+)"', lambda mm: '(number "%s"' % renumber.get(mm.group(1), mm.group(1)), blk)
    for k, v in (props or {}).items():
        blk = re.sub(r'\(property "%s" "[^"]*"' % k, '(property "%s" "%s"' % (k, v), blk, 1)
    pins = {}
    for mm in re.finditer(r'\(pin (\w+) \w+\s*\(at ([-\d.]+) ([-\d.]+) (\d+)\).*?\(name "([^"]*)".*?\(number "([^"]*)"', blk, re.S):
        pins.setdefault(mm.group(6), []).append((float(mm.group(2)), float(mm.group(3)), int(mm.group(4)), mm.group(5), mm.group(1)))
    return blk, pins

SYMS = {}   # lib_id -> (texto, pines)
def use(lib_id, **kw):
    if lib_id not in SYMS:
        lib, name = lib_id.split(":")
        blk, pins = flat_symbol(lib, name, **kw) if lib != PRJ else kw.pop("_custom")
        blk = blk.replace('(symbol "%s"' % name, '(symbol "%s"' % lib_id, 1)
        SYMS[lib_id] = (blk, pins)
    return SYMS[lib_id][1]

# ---------------------------------------------------------------- simbolo propio SK6812-EC20
# Mismos numeros de pin que el WS2812B de KiCad: 1 VDD, 2 DOUT, 3 GND, 4 DIN (hoja de datos de OPSCO)
ws_blk, ws_pins = flat_symbol("LED", "WS2812B", newname="SK6812-EC20",
                              props={"Value": "SK6812-EC20",
                                     "Footprint": PRJ + ":LED_SK6812-EC20_2.0x2.0mm",
                                     "Datasheet": "https://datasheet.lcsc.com/datasheet/pdf/71bc9889daf7731d2def479e04f99e6c.pdf",
                                     "Description": "LED RGB direccionable compatible WS2812, 2,0 x 2,0 mm (OPSCO SK6812-EC20, LCSC C2909058). Pines: 1 VDD, 2 DOUT, 3 GND, 4 DIN"})
with open(os.path.join(OUT, PRJ + ".kicad_sym"), "w", encoding="utf-8", newline="\n") as f:
    f.write('(kicad_symbol_lib\n\t(version 20241209)\n\t(generator "claude")\n\t(generator_version "10.0")\n\t' + ws_blk + "\n)\n")
use(PRJ + ":SK6812-EC20", _custom=(ws_blk, ws_pins))

# ---------------------------------------------------------------- huellas propias
FP = os.path.join(OUT, PRJ + ".pretty")
os.makedirs(FP, exist_ok=True)

def fp_text(name, descr, body, attr="smd", ref_y=-2.0, val_y=2.0):
    return f'''(footprint "{name}"
	(version 20241229)
	(generator "claude")
	(generator_version "10.0")
	(layer "F.Cu")
	(descr "{descr}")
	(property "Reference" "REF**" (at 0 {ref_y} 0) (layer "F.SilkS") (effects (font (size 0.8 0.8) (thickness 0.12))))
	(property "Value" "{name}" (at 0 {val_y} 0) (layer "F.Fab") (effects (font (size 0.8 0.8) (thickness 0.12))))
	(attr {attr})
{body}
	(embedded_fonts no)
)
'''
def ln(x1, y1, x2, y2, layer="F.SilkS", w=0.12):
    return f'\t(fp_line (start {x1} {y1}) (end {x2} {y2}) (stroke (width {w}) (type solid)) (layer "{layer}"))\n'
def rect(x1, y1, x2, y2, layer, w=0.05):
    return f'\t(fp_rect (start {x1} {y1}) (end {x2} {y2}) (stroke (width {w}) (type solid)) (fill no) (layer "{layer}"))\n'
def smd(n, x, y, w, h, shape="rect"):
    extra = " (roundrect_rratio 0.25)" if shape == "roundrect" else ""
    return f'\t(pad "{n}" smd {shape} (at {x} {y}) (size {w} {h}) (layers "F.Cu" "F.Paste" "F.Mask"){extra})\n'

# LED SK6812-EC20: pads de la huella EasyEDA de LCSC C2909058 (0,8 x 0,8 mm a +-0,65 mm),
# vista superior de la hoja de datos: 3 GND arriba izq., 2 DOUT arriba der., 4 DIN abajo izq., 1 VDD abajo der.
b = ""
for n, x, y in [("1", 0.65, 0.65), ("2", 0.65, -0.65), ("3", -0.65, -0.65), ("4", -0.65, 0.65)]:
    b += smd(n, x, y, 0.8, 0.8)
b += rect(-1.0, -1.0, 1.0, 1.0, "F.Fab", 0.1)
b += ln(-0.2, -1.15, 0.2, -1.15) + ln(-0.2, 1.15, 0.2, 1.15)
b += f'\t(fp_circle (center 1.5 1.0) (end 1.6 1.0) (stroke (width 0.2) (type solid)) (fill yes) (layer "F.SilkS"))\n'
b += rect(-1.35, -1.35, 1.35, 1.35, "F.CrtYd")
open(os.path.join(FP, "LED_SK6812-EC20_2.0x2.0mm.kicad_mod"), "w", newline="\n").write(
    fp_text("LED_SK6812-EC20_2.0x2.0mm", "SK6812-EC20 2,0 x 2,0 mm (OPSCO, LCSC C2909058). Pads segun la huella EasyEDA de LCSC. 1 VDD, 2 DOUT, 3 GND, 4 DIN", b, ref_y=-1.9, val_y=1.9))

# Pulsador TS-1224W (0_IDEAALAB.lbr): 2 pads SMD y 2 agujeros de centrado,
# mas las 2 patas de sujecion del BZCN TSA002A3518B (C2846757), sin red
b = smd("1", -1.7, -1.3, 0.7, 1.2) + smd("2", 1.7, -1.3, 0.7, 1.2)
b += smd("", -2.3, 0.35, 0.6, 1.1) + smd("", 2.3, 0.35, 0.6, 1.1)
for x in (-0.85, 0.85):
    b += f'\t(pad "" np_thru_hole circle (at {x} 0) (size 0.7 0.7) (drill 0.7) (layers "*.Cu" "*.Mask"))\n'
b += ln(-2.25, -0.5, -2.25, -1.4) + ln(-1.15, -1.4, 1.15, -1.4) + ln(2.25, -0.5, 2.25, -1.4) + ln(-1.35, 0.9, 1.35, 0.9)
b += rect(-2.25, -1.15, 2.25, 0.9, "F.Fab", 0.1) + rect(-1.0, 0.9, 1.0, 2.1, "F.Fab", 0.1)
b += '\t(fp_poly (pts (xy -2.6 -2.2) (xy 2.6 -2.2) (xy 2.6 -0.3) (xy 2.85 -0.3) (xy 2.85 2.4) (xy -2.85 2.4) (xy -2.85 -0.3) (xy -2.6 -0.3)) (stroke (width 0.05) (type solid)) (fill no) (layer "F.CrtYd"))\n'
open(os.path.join(FP, "SW_TS-1224W.kicad_mod"), "w", newline="\n").write(
    fp_text("SW_TS-1224W", "Pulsador lateral TS-1224W (de 0_IDEAALAB.lbr), con las patas de sujecion del BZCN TSA002A3518B (LCSC C2846757). El actuador sale hacia +Y", b, ref_y=-2.9, val_y=3.0))

# Pads ICSP 2 mm (como ICSP-VIA-2MM de la v1.1): 1 VPP, 2 VCC, 3 GND, 4 DAT, 5 CLK
b = ""
for i, x in enumerate((-4, -2, 0, 2, 4), 1):
    b += f'\t(pad "{i}" thru_hole {"rect" if i == 1 else "circle"} (at {x} 0) (size 0.9 0.9) (drill 0.4) (layers "*.Cu" "*.Mask"))\n'
for i, t in enumerate(("VPP", "5V", "GND", "DAT", "CLK")):
    b += f'\t(fp_text user "{t}" (at {-4 + 2 * i} 0.75 270) (layer "F.SilkS") (effects (font (size 0.8 0.8) (thickness 0.12)) (justify left)))\n'
b += rect(-4.75, -0.75, 4.75, 1.9, "F.CrtYd")
open(os.path.join(FP, "ICSP_Pads_1x05_P2.00mm.kicad_mod"), "w", newline="\n").write(
    fp_text("ICSP_Pads_1x05_P2.00mm", "Pads ICSP en linea, paso 2 mm (como la v1.1): VPP, VCC, GND, DAT, CLK", b, attr="through_hole", ref_y=-1.5, val_y=2.8))

# Potenciometro de ajuste Bourns 3313J (como en PopControl, LCSC C124616): 2 = cursor, arriba
b = smd("2", 0, -1.5, 1.6, 1.5) + smd("1", 1.15, 1.45, 1.1, 1.6) + smd("3", -1.15, 1.45, 1.1, 1.6)
b += ln(-1.6, 0.5, -1.6, -1.75) + ln(-1.6, -1.75, -1.0, -1.75) + ln(1.0, -1.75, 1.6, -1.75) + ln(1.6, -1.75, 1.6, 0.5)
b += rect(-1.6, -1.75, 1.6, 1.75, "F.Fab", 0.1)
b += f'\t(fp_circle (center 0 0) (end 1 0) (stroke (width 0.1) (type solid)) (fill no) (layer "F.Fab"))\n'
b += rect(-2.0, -2.5, 2.0, 2.5, "F.CrtYd")
open(os.path.join(FP, "POT_Bourns_3313J.kicad_mod"), "w", newline="\n").write(
    fp_text("POT_Bourns_3313J", "Potenciometro de ajuste SMD Bourns 3313J (huella de PopControl, LCSC C124616). 1 y 3 extremos, 2 cursor", b, ref_y=-3.0, val_y=3.0))

# ---------------------------------------------------------------- tablas de librerias y proyecto
open(os.path.join(OUT, "sym-lib-table"), "w", newline="\n").write(
    f'(sym_lib_table\n\t(version 7)\n\t(lib (name "{PRJ}") (type "KiCad") (uri "${{KIPRJMOD}}/{PRJ}.kicad_sym") (options "") (descr "Simbolos propios del analizador"))\n)\n')
open(os.path.join(OUT, "fp-lib-table"), "w", newline="\n").write(
    f'(fp_lib_table\n\t(version 7)\n\t(lib (name "{PRJ}") (type "KiCad") (uri "${{KIPRJMOD}}/{PRJ}.pretty") (options "") (descr "Huellas propias del analizador"))\n)\n')
pro = os.path.join(OUT, PRJ + ".kicad_pro")
if not os.path.exists(pro):
    json.dump({"meta": {"filename": PRJ + ".kicad_pro", "version": 3}}, open(pro, "w"), indent=2)

# ---------------------------------------------------------------- esquema
ROOT = U()
items, comps = [], []
pwr_n = [0]

def fmt(v):
    return ("%.4f" % v).rstrip("0").rstrip(".")

def prop(name, val, x, y, hide=False, rot=0):
    h = " (hide yes)" if hide else ""
    return f'\t\t(property "{name}" "{val}" (at {fmt(x)} {fmt(y)} {rot}) (effects (font (size 1.27 1.27)){h}))\n'

def place(lib_id, ref, value, x, y, fp="", lcsc="", rot=0, extra=None, refpos=(2.54, -1.27), valpos=(2.54, 1.27), **kw):
    pins = use(lib_id, **kw)
    is_pwr = ref.startswith("#")
    s = f'\t(symbol (lib_id "{lib_id}") (at {fmt(x)} {fmt(y)} {rot}) (unit 1) (exclude_from_sim no) (in_bom {"no" if is_pwr else "yes"}) (on_board {"no" if is_pwr else "yes"}) (dnp no) (uuid "{U()}")\n'
    s += prop("Reference", ref, x + refpos[0], y + refpos[1], hide=is_pwr)
    s += prop("Value", value, x + valpos[0], y + valpos[1], hide=False)
    s += prop("Footprint", fp, x, y, hide=True)
    s += prop("Datasheet", "", x, y, hide=True)
    if lcsc:
        s += prop("LCSC", lcsc, x, y, hide=True)
    for k, v in (extra or {}).items():
        s += prop(k, v, x, y, hide=True)
    for n in pins:
        s += f'\t\t(pin "{n}" (uuid "{U()}"))\n'
    s += f'\t\t(instances (project "{PRJ}" (path "/{ROOT}" (reference "{ref}") (unit 1))))\n\t)\n'
    items.append(s)
    if not is_pwr:
        comps.append((ref, value, fp, lcsc))
    # posiciones absolutas de los pines (solo rotacion 0)
    out = {}
    for n, lst in pins.items():
        out[n] = [(x + px, y - py, prot) for px, py, prot, _, _ in lst]
    return out

def pwr(kind, pt, rot=0):
    pwr_n[0] += 1
    ref = ("#FLG%02d" if kind == "PWR_FLAG" else "#PWR%02d") % pwr_n[0]
    place("power:" + kind, ref, kind, pt[0], pt[1], rot=rot)

LABEL_ANG = {0: 180, 180: 0, 270: 90, 90: 270}   # orientacion del pin -> angulo de la etiqueta
def label(name, pt):
    x, y, prot = pt
    ang = LABEL_ANG[prot]
    j = "right" if ang == 180 else ("left" if ang == 0 else ("left" if ang == 90 else "right"))
    items.append(f'\t(label "{name}" (at {fmt(x)} {fmt(y)} {ang}) (fields_autoplaced yes) (effects (font (size 1.27 1.27)) (justify {j} bottom)) (uuid "{U()}"))\n')

def flag(pt, dx=-5.08):
    x, y = pt[0], pt[1]
    items.append(f'\t(wire (pts (xy {fmt(x)} {fmt(y)}) (xy {fmt(x + dx)} {fmt(y)})) (stroke (width 0) (type default)) (uuid "{U()}"))\n')
    pwr("PWR_FLAG", (x + dx, y))

def nc(pt):
    items.append(f'\t(no_connect (at {fmt(pt[0])} {fmt(pt[1])}) (uuid "{U()}"))\n')

def text(t, x, y, size=1.27):
    items.append(f'\t(text "{t}" (exclude_from_sim no) (at {fmt(x)} {fmt(y)} 0) (effects (font (size {size} {size})) (justify left bottom)) (uuid "{U()}"))\n')

P5 = lambda pt, r=0: pwr("+5V", pt, r)
GND = lambda pt, r=0: pwr("GND", pt, r)

R0402, C0402, C0603 = "Resistor_SMD:R_0402_1005Metric", "Capacitor_SMD:C_0402_1005Metric", "Capacitor_SMD:C_0603_1608Metric"

# --- USB-C de datos y alimentacion de la logica
def usb_c(ref, x, y, vbus, cc1, cc2, data=True, lcsc="C2894897"):
    j = place("Connector:USB_C_Receptacle_USB2.0_16P", ref, "USB-C", x, y,
              fp="Connector_USB:USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A", lcsc=lcsc, refpos=(-7.62, -25.4), valpos=(-7.62, -22.86))
    label(vbus, j["A4"][0])
    label(cc1, j["A5"][0]); label(cc2, j["B5"][0])
    if data:
        label("USB_DP", j["A6"][0]); label("USB_DP", j["B6"][0])
        label("USB_DN", j["A7"][0]); label("USB_DN", j["B7"][0])
    else:
        for p in ("A6", "B6", "A7", "B7"):
            nc(j[p][0])
    nc(j["A8"][0]); nc(j["B8"][0])
    GND(j["A1"][0]); GND(j["SH"][0])
    return j

usb_c("J1", 40.64, 66.04, "VBUS", "CC1", "CC2")
r1 = place("Device:R", "R1", "5k1", 68.58, 86.36, fp=R0402, lcsc="C25905")
label("CC1", r1["1"][0]); GND(r1["2"][0])
r2 = place("Device:R", "R2", "5k1", 76.2, 86.36, fp=R0402, lcsc="C25905")
label("CC2", r2["1"][0]); GND(r2["2"][0])
f1 = place("Device:Polyfuse", "F1", "500mA", 81.28, 45.72, fp="Fuse:Fuse_1206_3216Metric", lcsc="C170165")
label("VBUS", f1["1"][0]); flag(f1["1"][0])
P5(f1["2"][0], 180); flag(f1["2"][0])

# --- USB-C solo de alimentacion para los puertos (servos, tiras LED...): VSRC sale de aqui por D4 o,
# sin el, del +5V del PC por Q1. Con tension en VBUS2 la puerta de Q1 sube y lo corta.
# El jumper JP1 elige que llega a los puertos y al I2C (VPORT): VSRC (5V) o 3,3 V del AMS1117.
usb_c("J10", 40.64, 142.24, "VBUS2", "CC1B", "CC2B", data=False)
r12 = place("Device:R", "R12", "5k1", 68.58, 162.56, fp=R0402, lcsc="C25905")
label("CC1B", r12["1"][0]); GND(r12["2"][0])
r13 = place("Device:R", "R13", "5k1", 76.2, 162.56, fp=R0402, lcsc="C25905")
label("CC2B", r13["1"][0]); GND(r13["2"][0])
d4 = place("Diode:SS34", "D4", "SS34", 91.44, 132.08, fp="Diode_SMD:D_SMA", lcsc="C8678",
           props={"Footprint": "Diode_SMD:D_SMA"})
label("VSRC", d4["1"][0]); label("VBUS2", d4["2"][0])
q1 = place("Transistor_FET:AO3401A", "Q1", "AO3401A", 104.14, 152.4, fp="Package_TO_SOT_SMD:SOT-23", lcsc="C15127",
           props={"Footprint": "Package_TO_SOT_SMD:SOT-23"})
label("VBUS2", q1["1"][0]); P5(q1["2"][0], 0); label("VSRC", q1["3"][0])
c5 = place("Device:C", "C5", "22uF", 121.92, 152.4, fp="Capacitor_SMD:C_0805_2012Metric", lcsc="C45783")
label("VSRC", c5["1"][0]); GND(c5["2"][0]); flag(c5["1"][0])
# Medida en RC3 (AN7) de VBUS2 y de VPORT a la vez: 20k desde VBUS2, 10k desde VPORT y 10k a GND.
# VDET = 0,2 VBUS2 + 0,4 VPORT: cada combinacion (USB externo si/no, jumper 5V/3V3/quitado) da un valor
# distinto. Tambien deja la puerta de Q1 baja sin el segundo USB.
r14 = place("Device:R", "R14", "20k", 134.62, 152.4, fp=R0402, lcsc="C25765")
label("VBUS2", r14["1"][0]); label("VDET_RC3", r14["2"][0])
r15 = place("Device:R", "R15", "10k", 142.24, 152.4, fp=R0402, lcsc="C25744")
label("VDET_RC3", r15["1"][0]); GND(r15["2"][0])
r19 = place("Device:R", "R19", "10k", 149.86, 152.4, fp=R0402, lcsc="C25744")
label("VPORT", r19["1"][0]); label("VDET_RC3", r19["2"][0])
flag(r14["1"][0])
# Regulador de 3,3 V (1 A) desde VSRC, y jumper de 3 pines: 1 VSRC (5V), 2 VPORT, 3 3V3
u2 = place("Regulator_Linear:AMS1117-3.3", "U2", "AMS1117-3.3", 60.96, 190.5,
           fp="Package_TO_SOT_SMD:SOT-223-3_TabPin2", lcsc="C6186",
           props={"Footprint": "Package_TO_SOT_SMD:SOT-223-3_TabPin2"})
label("VSRC", u2["3"][0]); label("3V3", u2["2"][0]); GND(u2["1"][0])
c7 = place("Device:C", "C7", "22uF", 81.28, 193.04, fp="Capacitor_SMD:C_0805_2012Metric", lcsc="C45783")
label("3V3", c7["1"][0]); GND(c7["2"][0])
jp1 = place("Jumper:Jumper_3_Open", "JP1", "5V/3V3", 101.6, 190.5,
            fp="Connector_PinHeader_2.54mm:PinHeader_1x03_P2.54mm_Vertical")
label("VSRC", jp1["1"][0]); label("VPORT", jp1["2"][0]); label("3V3", jp1["3"][0])

# --- condensadores de la logica
c1 = place("Device:C", "C1", "100nF", 101.6, 116.84, fp=C0402, lcsc="C307331")
P5(c1["1"][0]); GND(c1["2"][0]); flag(c1["2"][0])
c2 = place("Device:C", "C2", "10uF", 111.76, 116.84, fp=C0603, lcsc="C19702")
P5(c2["1"][0]); GND(c2["2"][0])
c3 = place("Device:C", "C3", "1uF", 121.92, 116.84, fp=C0402, lcsc="C52923")
label("VUSB", c3["1"][0]); GND(c3["2"][0])

# --- PIC16F1459 (SSOP-20)
u1 = place("MCU_Microchip_PIC16:PIC16F1459-ISS", "U1", "PIC16F1459-I/SS", 167.64, 63.5,
           fp="Package_SO:SSOP-20_5.3x7.2mm_P0.65mm", lcsc="C152208",
           props={"Footprint": "Package_SO:SSOP-20_5.3x7.2mm_P0.65mm"}, refpos=(-30.48, -27.94), valpos=(-30.48, -25.4))
P5(u1["1"][0]); GND(u1["20"][0])
for pin, net in {"2": "P4_RA5", "3": "POT_RA4", "4": "BOOT", "5": "P1_RC5", "6": "LED_RC4", "7": "VDET_RC3",
                 "8": "P2_RC6", "9": "LED2_RC7", "10": "P6_RB7", "11": "SCL", "12": "P5_RB5", "13": "SDA",
                 "14": "P3_RC2", "15": "BTN_RC1", "16": "LEDN_RC0", "17": "VUSB", "18": "USB_DN", "19": "USB_DP"}.items():
    label(net, u1[pin][0])

# --- LED de estado (lo usan el bootloader y el firmware base)
r3 = place("Device:R", "R3", "100R", 215.9, 116.84, fp=R0402, lcsc="C25076")
label("LED_RC4", r3["1"][0]); label("LED_DIN", r3["2"][0])
d1 = place(PRJ + ":SK6812-EC20", "D1", "SK6812-EC20", 236.22, 116.84,
           fp=PRJ + ":LED_SK6812-EC20_2.0x2.0mm", lcsc="C2909058", refpos=(10.16, 6.35), valpos=(10.16, 8.89))
P5(d1["1"][0]); GND(d1["3"][0]); label("LED_DIN", d1["4"][0]); nc(d1["2"][0])
c4 = place("Device:C", "C4", "100nF", 190.5, 116.84, fp=C0402, lcsc="C307331")
P5(c4["1"][0]); GND(c4["2"][0])

# --- Bloque de pruebas: WS2812 propio, LED normal, pulsador y potenciometro
r16 = place("Device:R", "R16", "100R", 215.9, 142.24, fp=R0402, lcsc="C25076")
label("LED2_RC7", r16["1"][0]); label("LED2_DIN", r16["2"][0])
d2 = place(PRJ + ":SK6812-EC20", "D2", "SK6812-EC20", 236.22, 142.24,
           fp=PRJ + ":LED_SK6812-EC20_2.0x2.0mm", lcsc="C2909058", refpos=(10.16, 6.35), valpos=(10.16, 8.89))
P5(d2["1"][0]); GND(d2["3"][0]); label("LED2_DIN", d2["4"][0]); nc(d2["2"][0])
c6 = place("Device:C", "C6", "100nF", 190.5, 142.24, fp=C0402, lcsc="C307331")
P5(c6["1"][0]); GND(c6["2"][0])
# LED normal en RC0 (ICSPDAT): 1k, unos 3 mA
r17 = place("Device:R", "R17", "1k", 215.9, 167.64, fp=R0402, lcsc="C11702")
label("LEDN_RC0", r17["1"][0]); label("LEDN_A", r17["2"][0])
d3 = place("Device:LED", "D3", "Rojo", 236.22, 170.18, fp="LED_SMD:LED_0603_1608Metric", lcsc="C2286")
label("LEDN_A", d3["2"][0]); GND(d3["1"][0])
# Pulsador de pruebas en RC1 (ICSPCLK); el puerto C no tiene pull-up interno
sw2 = place("Switch:SW_Push", "SW2", "BTN", 162.56, 190.5, fp=PRJ + ":SW_TS-1224W", lcsc="C2846757")
label("BTN_RC1", sw2["1"][0]); GND(sw2["2"][0])
r18 = place("Device:R", "R18", "10k", 147.32, 190.5, fp=R0402, lcsc="C25744")
P5(r18["1"][0]); label("BTN_RC1", r18["2"][0])
# Potenciometro: extremos a GND (1) y +5V (3), cursor a RA4 (AN3)
rv1 = place("Device:R_Potentiometer_Trim", "RV1", "10k", 190.5, 172.72, fp=PRJ + ":POT_Bourns_3313J", lcsc="C124616")
GND(rv1["1"][0]); P5(rv1["3"][0]); label("POT_RA4", rv1["2"][0])

# --- Pulsador BOOT (RA3, tambien VPP)
sw = place("Switch:SW_Push", "SW1", "BOOT", 127.0, 190.5, fp=PRJ + ":SW_TS-1224W", lcsc="C2846757")
label("BOOT", sw["1"][0]); GND(sw["2"][0])

# --- Puertos P1-P6: tira macho 1x3 de 2,54 mm, 1 GND, 2 VPORT, 3 senal (orden de los servos).
# Cada senal pasa por 330 ohm: vale para servos, WS2812 y entradas, y protege si se enchufa mal.
PORTS = [("P1", "P1_RC5"), ("P2", "P2_RC6"), ("P3", "P3_RC2"), ("P4", "P4_RA5"), ("P5", "P5_RB5"), ("P6", "P6_RB7")]
for k, (port, pic) in enumerate(PORTS):
    y = 27.94 + k * 17.78
    r = place("Device:R", "R%d" % (4 + k), "330R", 299.72, y, fp=R0402, lcsc="C25104")
    label(pic, r["1"][0]); label(port, r["2"][0])
    # pull-up a VPORT: con salidas en drenador abierto (el firmware solo pone 0 o entrada), el nivel alto
    # es el del jumper (5 V o 3,3 V); ademas la senal no queda al aire sin nada enchufado
    rp = place("Device:R", "R%d" % (20 + k), "4k7", 320.04, y, fp=R0402, lcsc="C25900")
    label("VPORT", rp["1"][0]); label(port, rp["2"][0])
    j = place("Connector_Generic:Conn_01x03", "J%d" % (3 + k), port, 340.36, y + 2.54,
              fp="Connector_PinHeader_2.54mm:PinHeader_1x03_P2.54mm_Vertical")
    GND(j["1"][0], 270); label("VPORT", j["2"][0]); label(port, j["3"][0])

# --- I2C: tira hembra 1x4, GND, VPORT, SCL, SDA (orden de los OLED SSD1306), con pull-ups de 4k7 a VPORT:
# con el jumper en 3V3 valen los modulos de 3,3 V (el PIC lee el bus con niveles SMBus)
j9 = place("Connector_Generic:Conn_01x04", "J9", "I2C", 340.36, 139.7,
           fp="Connector_PinSocket_2.54mm:PinSocket_1x04_P2.54mm_Vertical")
GND(j9["1"][0], 270); label("VPORT", j9["2"][0]); label("SCL", j9["3"][0]); label("SDA", j9["4"][0])
r10 = place("Device:R", "R10", "4k7", 294.64, 162.56, fp=R0402, lcsc="C25900")
label("VPORT", r10["1"][0]); label("SCL", r10["2"][0])
r11 = place("Device:R", "R11", "4k7", 304.8, 162.56, fp=R0402, lcsc="C25900")
label("VPORT", r11["1"][0]); label("SDA", r11["2"][0])

# --- ICSP: 1 VPP (BOOT), 2 VCC, 3 GND, 4 DAT (RC0 = LED normal), 5 CLK (RC1 = pulsador de pruebas)
j2 = place("Connector_Generic:Conn_01x05", "J2", "ICSP", 340.36, 182.88, fp=PRJ + ":ICSP_Pads_1x05_P2.00mm")
label("BOOT", j2["1"][0]); P5(j2["2"][0], 90); GND(j2["3"][0], 270)
label("LEDN_RC0", j2["4"][0]); label("BTN_RC1", j2["5"][0])

text("USB Multitool v2.0 (PIC16F1459, firmware HID). Ver ESPECIFICACION.md", 20.32, 20.32, 2.0)
text("RA3 = BOOT y VPP (NOMCLR, NOLVP): programar sin pulsar BOOT", 20.32, 226.06)
text("RC0/RC1 = ICSP, LED normal y pulsador BTN: no pulsar BTN mientras se graba", 20.32, 229.87)
text("I2C en RB4 (SDA) y RB6 (SCL), aparte del ICSP. RC3 mide 0,2 VBUS2 + 0,4 VPORT", 20.32, 233.68)
text("P1 RC5 PWM1 | P2 RC6 PWM2, AN8 | P3 RC2 AN6, DAC | P4 RA5 T1CKI | P5 RB5 RX, AN11 | P6 RB7 TX", 20.32, 237.49)
text("VSRC = USB de alimentacion por D4 o, sin el, +5V del PC por Q1 (fusible de 500 mA)", 20.32, 241.3)
text("VPORT (fila + de P1-P6 e I2C) = VSRC o 3,3 V del AMS1117, segun JP1", 20.32, 245.11)
text("R20-R25: pull-ups de 4k7 a VPORT en P1-P6. En drenador abierto las salidas dan el nivel del jumper", 20.32, 248.92)

lib_symbols = "\t(lib_symbols\n" + "".join("\t\t" + blk.replace("\n", "\n\t") + "\n" for blk, _ in SYMS.values()) + "\t)\n"
sch = f'''(kicad_sch
	(version 20250114)
	(generator "claude")
	(generator_version "10.0")
	(uuid "{ROOT}")
	(paper "A3")
	(title_block (title "USB Multitool") (date "2026-12-15") (rev "2.0") (company "IDEAA Lab") (comment 1 "PIC16F1459 con USB nativo, 6 puertos, I2C, USB de alimentacion, 5V/3V3 por jumper y bloque de pruebas"))
{lib_symbols}{"".join(items)}	(sheet_instances (path "/" (page "1")))
	(embedded_fonts no)
)
'''
open(os.path.join(OUT, PRJ + ".kicad_sch"), "w", encoding="utf-8", newline="\n").write(sch)
print("componentes:", len(comps))
for c in comps:
    print("  ", c)
