"""Genera el proyecto KiCad del USB Multitester (PIC16F1455): librerias propias y esquema.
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

# ---------------------------------------------------------------- simbolo propio WS2812B-1615
ws_blk, ws_pins = flat_symbol("LED", "WS2812B", newname="WS2812B-1615",
                              renumber={"1": "3", "2": "4", "3": "1", "4": "2"},
                              props={"Value": "WS2812B-1615",
                                     "Footprint": PRJ + ":LED_XL-1615RGBC-WS2812B",
                                     "Description": "LED RGB direccionable WS2812B, encapsulado 1615 (XINGLIGHT XL-1615RGBC-2812B). Pines: 1 GND, 2 DIN, 3 VDD, 4 DOUT"})
with open(os.path.join(OUT, PRJ + ".kicad_sym"), "w", encoding="utf-8", newline="\n") as f:
    f.write('(kicad_symbol_lib\n\t(version 20241209)\n\t(generator "claude")\n\t(generator_version "10.0")\n\t' + ws_blk + "\n)\n")
use(PRJ + ":WS2812B-1615", _custom=(ws_blk, ws_pins))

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

# LED 1615: medidas de la huella EasyEDA de LCSC C5349954 (pads 0,8 x 0,65 mm)
b = ""
for n, x, y in [("1", -0.75, 0.45), ("2", 0.75, 0.45), ("3", 0.75, -0.45), ("4", -0.75, -0.45)]:
    b += smd(n, x, y, 0.8, 0.65)
b += rect(-0.8, -0.75, 0.8, 0.75, "F.Fab", 0.1)
b += ln(-0.2, -0.95, 0.2, -0.95) + ln(-0.2, 0.95, 0.2, 0.95)
b += f'\t(fp_circle (center -1.45 0.75) (end -1.35 0.75) (stroke (width 0.2) (type solid)) (fill yes) (layer "F.SilkS"))\n'
b += rect(-1.4, -1.0, 1.4, 1.0, "F.CrtYd")
open(os.path.join(FP, "LED_XL-1615RGBC-WS2812B.kicad_mod"), "w", newline="\n").write(
    fp_text("LED_XL-1615RGBC-WS2812B", "WS2812B 1615 (XINGLIGHT XL-1615RGBC-2812B, LCSC C5349954). Pads segun la huella EasyEDA de LCSC. 1 GND, 2 DIN, 3 VDD, 4 DOUT", b, ref_y=-1.7, val_y=1.7))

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

# --- USB-C y alimentacion
j1 = place("Connector:USB_C_Receptacle_USB2.0_16P", "J1", "USB-C", 40.64, 66.04,
           fp="Connector_USB:USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A", lcsc="C2894897", refpos=(-7.62, -25.4), valpos=(-7.62, -22.86))
label("VBUS", j1["A4"][0])
label("CC1", j1["A5"][0]); label("CC2", j1["B5"][0])
label("USB_DP", j1["A6"][0]); label("USB_DP", j1["B6"][0])
label("USB_DN", j1["A7"][0]); label("USB_DN", j1["B7"][0])
nc(j1["A8"][0]); nc(j1["B8"][0])
GND(j1["A1"][0]); GND(j1["SH"][0])

r1 = place("Device:R", "R1", "5k1", 68.58, 86.36, fp=R0402, lcsc="C25905")
label("CC1", r1["1"][0]); GND(r1["2"][0])
r2 = place("Device:R", "R2", "5k1", 76.2, 86.36, fp=R0402, lcsc="C25905")
label("CC2", r2["1"][0]); GND(r2["2"][0])

f1 = place("Device:Polyfuse", "F1", "500mA", 81.28, 45.72, fp="Fuse:Fuse_1206_3216Metric", lcsc="C170165")
label("VBUS", f1["1"][0]); flag(f1["1"][0])
P5(f1["2"][0], 180); flag(f1["2"][0])

# --- condensadores
c1 = place("Device:C", "C1", "100nF", 101.6, 116.84, fp=C0402, lcsc="C307331")
P5(c1["1"][0]); GND(c1["2"][0]); flag(c1["2"][0])
c2 = place("Device:C", "C2", "10uF", 111.76, 116.84, fp=C0603, lcsc="C19702")
P5(c2["1"][0]); GND(c2["2"][0])
c3 = place("Device:C", "C3", "1uF", 121.92, 116.84, fp=C0402, lcsc="C52923")
label("VUSB", c3["1"][0]); GND(c3["2"][0])
c4 = place("Device:C", "C4", "100nF", 190.5, 116.84, fp=C0402, lcsc="C307331")
P5(c4["1"][0]); GND(c4["2"][0])

# --- PIC16F1455
u1 = place("MCU_Microchip_PIC16:PIC16F1455-IST", "U1", "PIC16F1455-I/ST", 152.4, 66.04,
           fp="Package_SO:TSSOP-14_4.4x5mm_P0.65mm", lcsc="C637213",
           props={"Footprint": "Package_SO:TSSOP-14_4.4x5mm_P0.65mm"}, refpos=(-45.72, -22.86), valpos=(-45.72, -20.32))
P5(u1["1"][0]); GND(u1["14"][0])
label("P4_RA5", u1["2"][0])
label("P3_RA4", u1["3"][0])
label("SYNC", u1["4"][0])
label("LED_RC5", u1["5"][0])
label("P5_RC4", u1["6"][0])
label("P1_RC3", u1["7"][0])
label("P2_RC2", u1["8"][0])
label("SDA", u1["9"][0])
label("SCL", u1["10"][0])
label("VUSB", u1["11"][0])
label("USB_DN", u1["12"][0])
label("USB_DP", u1["13"][0])

# --- LED de estado
r3 = place("Device:R", "R3", "100R", 215.9, 116.84, fp=R0402, lcsc="C25076")
label("LED_RC5", r3["1"][0]); label("LED_DIN", r3["2"][0])
d1 = place(PRJ + ":WS2812B-1615", "D1", "WS2812B-1615", 236.22, 116.84,
           fp=PRJ + ":LED_XL-1615RGBC-WS2812B", lcsc="C5349954", refpos=(10.16, 6.35), valpos=(10.16, 8.89))
P5(d1["3"][0]); GND(d1["1"][0]); label("LED_DIN", d1["2"][0]); nc(d1["4"][0])

# --- Pulsador SYNC (RA3, tambien VPP)
sw = place("Switch:SW_Push", "SW1", "SYNC", 60.96, 127.0, fp=PRJ + ":SW_TS-1224W", lcsc="C2846757")
label("SYNC", sw["1"][0]); GND(sw["2"][0])

# --- Puertos P1-P5: tira macho 1x3 de 2,54 mm, 1 GND, 2 +5V, 3 senal (orden de los servos).
# Cada senal pasa por 330 ohm: vale para servos, WS2812 y entradas, y protege si se enchufa mal.
PORTS = [("P1", "P1_RC3"), ("P2", "P2_RC2"), ("P3", "P3_RA4"), ("P4", "P4_RA5"), ("P5", "P5_RC4")]
for k, (port, pic) in enumerate(PORTS):
    y = 27.94 + k * 17.78
    r = place("Device:R", "R%d" % (4 + k), "330R", 218.44, y, fp=R0402, lcsc="C25104")
    label(pic, r["1"][0]); label(port, r["2"][0])
    j = place("Connector_Generic:Conn_01x03", "J%d" % (3 + k), port, 254.0, y + 2.54,
              fp="Connector_PinHeader_2.54mm:PinHeader_1x03_P2.54mm_Vertical")
    GND(j["1"][0], 270); P5(j["2"][0], 90); label(port, j["3"][0])

# --- I2C: tira hembra 1x4, GND, +5V, SCL, SDA (orden de los OLED SSD1306), con pull-ups de 4k7
j8 = place("Connector_Generic:Conn_01x04", "J8", "I2C", 254.0, 124.46,
           fp="Connector_PinSocket_2.54mm:PinSocket_1x04_P2.54mm_Vertical")
GND(j8["1"][0], 270); P5(j8["2"][0], 90); label("SCL", j8["3"][0]); label("SDA", j8["4"][0])
r9 = place("Device:R", "R9", "4k7", 213.36, 147.32, fp=R0402, lcsc="C25900")
P5(r9["1"][0]); label("SCL", r9["2"][0])
r10 = place("Device:R", "R10", "4k7", 223.52, 147.32, fp=R0402, lcsc="C25900")
P5(r10["1"][0]); label("SDA", r10["2"][0])

# --- ICSP: 1 VPP, 2 VCC, 3 GND, 4 DAT (RC0 = SCL), 5 CLK (RC1 = SDA)
j2 = place("Connector_Generic:Conn_01x05", "J2", "ICSP", 254.0, 165.1, fp=PRJ + ":ICSP_Pads_1x05_P2.00mm")
label("SYNC", j2["1"][0]); P5(j2["2"][0], 90); GND(j2["3"][0], 270)
label("SCL", j2["4"][0]); label("SDA", j2["5"][0])

text("USB Multitester (PIC16F1455, firmware HID). Ver ESPECIFICACION.md", 20.32, 20.32, 2.0)
text("RA3 = SYNC y VPP (NOMCLR, NOLVP): programar sin pulsar SYNC", 20.32, 152.4)
text("RC0/RC1 = I2C (SCL/SDA) e ICSP: quitar lo que haya en el I2C para grabar", 20.32, 156.21)
text("P1 RC3 PWM2 | P2 RC2 SDO, AN6 | P3 RA4 T1G, AN3 | P4 RA5 T1CKI | P5 RC4 TX", 20.32, 160.02)

lib_symbols = "\t(lib_symbols\n" + "".join("\t\t" + blk.replace("\n", "\n\t") + "\n" for blk, _ in SYMS.values()) + "\t)\n"
sch = f'''(kicad_sch
	(version 20250114)
	(generator "claude")
	(generator_version "10.0")
	(uuid "{ROOT}")
	(paper "A4")
	(title_block (title "USB Multitester") (date "2026-12-14") (rev "1.0") (company "IDEAA Lab") (comment 1 "PIC16F1455 con USB nativo, 5 puertos G/V/S, I2C y LED WS2812B"))
{lib_symbols}{"".join(items)}	(sheet_instances (path "/" (page "1")))
	(embedded_fonts no)
)
'''
open(os.path.join(OUT, PRJ + ".kicad_sch"), "w", encoding="utf-8", newline="\n").write(sch)
print("componentes:", len(comps))
for c in comps:
    print("  ", c)
