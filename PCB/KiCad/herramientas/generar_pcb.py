"""Genera AnalizadorRF.kicad_pcb (USB Multitool v2.0, PIC16F1459): contorno, colocacion, enrutado y planos de GND.

Se ejecuta con el Python de KiCad:
  "C:\\Program Files\\KiCad\\10.0\\bin\\python.exe" herramientas\\generar_pcb.py net.net
donde net.net es la netlist exportada del esquema (kicad-cli sch export netlist).
El enrutado lo hace un enrutador de rejilla propio (A* en dos capas, 0,05 mm).
"""
import sys, os, re, math, heapq
import numpy as np
import pcbnew

HERE = os.path.dirname(os.path.abspath(__file__))
PRJDIR = os.path.dirname(HERE)
PRJ = "AnalizadorRF"
KFP = r"C:\Program Files\KiCad\10.0\share\kicad\footprints"
ARGS = [a for a in sys.argv[1:] if not a.startswith("--")]
NETFILE = ARGS[0] if ARGS else os.path.join(PRJDIR, "net.net")
RUTAR = "--sin-rutar" not in sys.argv   # --sin-rutar: solo contorno, piezas y serigrafia, para revisar la colocacion

# ------------------------------------------------------------------ reglas
BW, BH = 74.5, 26.0            # placa (mm)
OX, OY = 100.0, 100.0          # origen de la placa en la hoja
TRACK = 0.2
CLEAR = 0.15
EDGE_CLEAR = 0.3
VIA_D, VIA_DRILL = 0.6, 0.3
G = 0.05                       # rejilla del enrutador

# ------------------------------------------------------------------ colocacion
# ref: (biblioteca, huella, x, y, rotacion) en mm locales (0,0 = esquina superior izquierda)
# De izquierda a derecha: USB de datos | PIC con el ICSP en vertical delante, BOOT arriba, LED de estado,
# USB de alimentacion abajo y la conmutacion de VPORT | puertos arriba y, debajo, la fila de pruebas
# (LED, RGB, POT, BTN). Asi el arranque y la alimentacion quedan aparte de lo que es para probar.
JC = BH / 2                    # centro del USB de datos
DY = JC - 10.5                 # su salida trazada a mano es la de la v1.0 desplazada DY
PICY = 9.5                     # centro del PIC, por encima del USB de datos para dejar sitio al segundo USB
PLACE = {
    "J1": ("Connector_USB", "USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A", 3.5, JC, 270),
    "F1": ("Fuse", "Fuse_1206_3216Metric", 12.5, 2.5, 0),
    "R1": ("Resistor_SMD", "R_0402_1005Metric", 10.4, JC - 4.5, 90),
    "R2": ("Resistor_SMD", "R_0402_1005Metric", 10.4, JC + 4.5, 270),
    # PIC con D+ y D- en la misma x que en la v1.0 (14,7 y 15,35)
    "U1": ("Package_SO", "SSOP-20_5.3x7.2mm_P0.65mm", 16.975, PICY, 90),
    "C3": ("Capacitor_SMD", "C_0402_1005Metric", 16.0, 3.4, 90),
    "C1": ("Capacitor_SMD", "C_0402_1005Metric", 14.05, 15.3, 270),
    "C2": ("Capacitor_SMD", "C_0603_1608Metric", 12.5, 15.6, 270),
    # ICSP en vertical delante del PIC: VPP abajo (junto a RA3), CLK y DAT arriba (junto a RC1 y RC0)
    "J2": (PRJ, "ICSP_Pads_1x05_P2.00mm", 22.0, PICY, 90),
    "SW1": (PRJ, "SW_TS-1224W", 22.5, 1.8, 180),
    # LED de estado a la derecha del ICSP
    "C4": ("Capacitor_SMD", "C_0402_1005Metric", 26.5, 7.4, 0),
    # SK6812-EC20 girado 90: GND abajo izq., DIN abajo der., VDD arriba der. (como el 1615 de antes)
    "D1": (PRJ, "LED_SK6812-EC20_2.0x2.0mm", 26.5, 9.5, 90),
    "R3": ("Resistor_SMD", "R_0402_1005Metric", 26.5, 11.6, 0),
    # regulador de 3,3 V delante de los puertos (patas arriba, aleta de salida abajo) y su condensador de salida
    "U2": ("Package_TO_SOT_SMD", "SOT-223-3_TabPin2", 32.7, 6.8, 270),
    "C7": ("Capacitor_SMD", "C_0805_2012Metric", 35.1, 12.3, 0),
    # USB de alimentacion en el borde de abajo, debajo del PIC; a su derecha D4, Q1 y el regulador
    "J10": ("Connector_USB", "USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A", 20.0, BH - 3.5, 0),
    "R12": ("Resistor_SMD", "R_0402_1005Metric", 18.75, 16.6, 90),
    "R13": ("Resistor_SMD", "R_0402_1005Metric", 21.5, 16.6, 90),
    "D4": ("Diode_SMD", "D_SMA", 27.3, 16.4, 270),
    "Q1": ("Package_TO_SOT_SMD", "SOT-23", 31.3, 14.6, 180),
    "C5": ("Capacitor_SMD", "C_0805_2012Metric", 30.9, 18.5, 0),
    # medida de VBUS2 y VPORT en RC3: entre Q1/C5 y la bajada de 3V3, encima del jumper
    "R14": ("Resistor_SMD", "R_0402_1005Metric", 33.15, 17.2, 270),   # VBUS2 arriba, junto a la puerta de Q1
    "R15": ("Resistor_SMD", "R_0402_1005Metric", 33.15, 19.1, 270),  # GND abajo
    "R19": ("Resistor_SMD", "R_0402_1005Metric", 34.15, 19.1, 90),   # VPORT abajo, hacia JP1-2
    # jumper 5V / 3V3 de VPORT en horizontal, abajo y lejos de los puertos: 5V a la izquierda, 3V3 a la derecha
    "JP1": ("Connector_PinHeader_2.54mm", "PinHeader_1x03_P2.54mm_Vertical", 30.0, 22.6, 90),
}
# Puertos: columnas cada 5,08 mm (una tira de 3 pines y un hueco), filas G, V y S en la parte de
# arriba; el I2C (ultima columna) tiene una fila mas para SDA.
COL0, PITCH = 40.0, 5.08
ROW_G = 4.7
ROW_V = ROW_G + 2.54
ROW_S = ROW_V + 2.54
NPORT = 6
PORT_X = [round(COL0 + k * PITCH, 2) for k in range(NPORT + 1)]
for k in range(NPORT):
    PLACE["J%d" % (3 + k)] = ("Connector_PinHeader_2.54mm", "PinHeader_1x03_P2.54mm_Vertical", PORT_X[k], ROW_G, 0)
    PLACE["R%d" % (4 + k)] = ("Resistor_SMD", "R_0402_1005Metric", PORT_X[k], ROW_S + 3.1, 90)
    # pull-up a VPORT en el hueco a la derecha de cada tira, entre las filas V y S (VPORT arriba)
    PLACE["R%d" % (20 + k)] = ("Resistor_SMD", "R_0402_1005Metric", round(PORT_X[k] + 2.54, 2), ROW_V + 1.27, 270)
PLACE["J9"] = ("Connector_PinSocket_2.54mm", "PinSocket_1x04_P2.54mm_Vertical", PORT_X[NPORT], ROW_G, 0)
GAPX = round((PORT_X[NPORT - 1] + PORT_X[NPORT]) / 2, 2)
PLACE["R10"] = ("Resistor_SMD", "R_0402_1005Metric", GAPX, ROW_S + 3.1, 90)
PLACE["R11"] = ("Resistor_SMD", "R_0402_1005Metric", GAPX, ROW_S + 5.1, 90)
# Fila de pruebas debajo de los puertos, en este orden: LED, RGB, POT, BTN
TEST_X = [43.0, 52.0, 61.0, 69.5]
TEST_Y = 22.0                  # centro de la fila
TEST_LBL_Y = 18.4              # nombre de cada pieza, encima
tx = TEST_X
PLACE.update({
    "D3": ("LED_SMD", "LED_0603_1608Metric", tx[0], TEST_Y - 0.9, 0),
    "R17": ("Resistor_SMD", "R_0402_1005Metric", tx[0], TEST_Y + 0.9, 0),
    "D2": (PRJ, "LED_SK6812-EC20_2.0x2.0mm", tx[1] - 0.8, TEST_Y - 0.9, 90),
    "C6": ("Capacitor_SMD", "C_0402_1005Metric", tx[1] + 1.6, TEST_Y - 0.9, 90),
    "R16": ("Resistor_SMD", "R_0402_1005Metric", tx[1] - 0.8, TEST_Y + 1.2, 0),
    "RV1": (PRJ, "POT_Bourns_3313J", tx[2], TEST_Y, 0),
    "SW2": (PRJ, "SW_TS-1224W", tx[3], BH - 1.8, 0),
    "R18": ("Resistor_SMD", "R_0402_1005Metric", tx[3] - 3.6, TEST_Y + 0.5, 90),
})
# Orden de enrutado (GND va por planos y vias); las redes que no esten aqui van despues
ROUTE_ORDER = ["/VBUS2", "/LED2_RC7", "/P2_RC6", "/P5_RB5", "/SDA", "/P3_RC2", "/LED_RC4", "/LEDN_RC0", "/SCL",
               "/LED_DIN", "/P1", "/P6_RB7", "/BTN_RC1", "/VUSB", "/CC1B", "/CC2B", "/VDET_RC3", "/P1_RC5",
               "/POT_RA4", "/BOOT", "/P4_RA5", "+5V", "/LED2_DIN", "/LEDN_A", "/VSRC", "/3V3", "/VPORT",
               "/P2", "/P3", "/P4", "/P5", "/P6"]   # orden hallado por los reintentos
AVOID_TOP = {}
# Zonas donde no puede ir cobre en la capa superior (cuerpo metalico de los USB-C)
TOP_KEEPOUT = [(0.0, JC - 5.6, 6.4, JC + 5.6), (16.2, 19.6, 23.8, BH)]

mm = pcbnew.FromMM
def V(x, y):
    return pcbnew.VECTOR2I(mm(OX + x), mm(OY + y))

# ------------------------------------------------------------------ netlist
txt = open(NETFILE, encoding="utf-8").read()
comps = {}
for m in re.finditer(r'\(comp\s+\(ref "([^"]+)"\)(.*?)\(tstamps "([0-9a-f-]{36})"\)', txt, re.S):
    val = re.search(r'\(value "([^"]*)"\)', m.group(2)).group(1)
    flds = dict(re.findall(r'\(field\s+\(name "([^"]+)"\)\s*"([^"]*)"\)', m.group(2)))
    comps[m.group(1)] = (val, m.group(3), flds)
nets = {}
for blk in re.split(r'\n\s*\(net\b', txt[txt.index("(nets"):])[1:]:
    name = re.search(r'\(name "([^"]*)"', blk).group(1)
    nodes = re.findall(r'\(node\s+\(ref "([^"]+)"\)\s+\(pin "([^"]+)"\)', blk)
    nets[name] = nodes
padnet = {(r, p): n for n, nodes in nets.items() for r, p in nodes}

# ------------------------------------------------------------------ placa
board = pcbnew.BOARD()
board.SetCopperLayerCount(2)
ds = board.GetDesignSettings()
ds.m_MinClearance = mm(0.15)   # las reglas que valen son las de AnalizadorRF.kicad_pro
ds.m_CopperEdgeClearance = mm(EDGE_CLEAR)
ds.SetBoardThickness(mm(1.6))

netinfo = {}
for n in nets:
    ni = pcbnew.NETINFO_ITEM(board, n)
    board.Add(ni)
    netinfo[n] = ni

# contorno con esquinas redondeadas
R = 1.0
def edge_line(x1, y1, x2, y2):
    s = pcbnew.PCB_SHAPE(board); s.SetShape(pcbnew.SHAPE_T_SEGMENT)
    s.SetStart(V(x1, y1)); s.SetEnd(V(x2, y2)); s.SetLayer(pcbnew.Edge_Cuts); s.SetWidth(mm(0.1)); board.Add(s)
def edge_arc(cx, cy, a0):
    s = pcbnew.PCB_SHAPE(board); s.SetShape(pcbnew.SHAPE_T_ARC)
    pt = lambda a: V(cx + R * math.cos(math.radians(a)), cy + R * math.sin(math.radians(a)))
    s.SetArcGeometry(pt(a0), pt(a0 + 45), pt(a0 + 90))
    s.SetLayer(pcbnew.Edge_Cuts); s.SetWidth(mm(0.1)); board.Add(s)
edge_line(R, 0, BW - R, 0); edge_line(BW, R, BW, BH - R); edge_line(BW - R, BH, R, BH); edge_line(0, BH - R, 0, R)
edge_arc(BW - R, R, 270); edge_arc(BW - R, BH - R, 0); edge_arc(R, BH - R, 90); edge_arc(R, R, 180)

fps = {}
for ref, (lib, name, x, y, rot) in PLACE.items():
    path = os.path.join(PRJDIR, PRJ + ".pretty") if lib == PRJ else os.path.join(KFP, lib + ".pretty")
    fp = pcbnew.FootprintLoad(path, name)
    fp.SetFPID(pcbnew.LIB_ID(lib, name))
    fp.SetReference(ref)
    val, uid, flds = comps[ref]
    fp.SetValue(val)
    fp.SetPath(pcbnew.KIID_PATH("/" + uid))
    board.Add(fp)
    fp.SetPosition(V(x, y))
    fp.SetOrientationDegrees(rot)
    fp.Reference().SetTextSize(pcbnew.VECTOR2I(mm(0.6), mm(0.6)))
    fp.Reference().SetTextThickness(mm(0.1))
    fp.Reference().SetVisible(False)
    for pad in fp.Pads():
        n = padnet.get((ref, pad.GetNumber()))
        if n:
            pad.SetNet(netinfo[n])
    fps[ref] = fp
    # pads de GND en conexion maciza: los vecinos solo dejan sitio a un radio de alivio
    if (ref, "2") in {("C4", "2")} or ref in ("J2", "D1"):
        for pad in fp.Pads():
            if (ref == "C4" and pad.GetNumber() == "2") or (ref == "J2" and pad.GetNumber() == "3") or (ref == "D1" and pad.GetNumber() == "3"):
                pad.SetLocalZoneConnection(pcbnew.ZONE_CONNECTION_FULL)
    if ref in ("J1", "J10"):
        fp.SetLocalZoneConnection(pcbnew.ZONE_CONNECTION_FULL)
    for fld in ("LCSC", "Nota"):
        if fld in flds:
            f = pcbnew.PCB_FIELD(fp, fp.GetNextFieldOrdinal() if hasattr(fp, "GetNextFieldOrdinal") else len(fp.GetFields()), fld)
            f.SetText(flds[fld]); f.SetVisible(False); f.SetLayer(pcbnew.F_Fab)
            f.SetPosition(fp.GetPosition())
            fp.Add(f)
    # textos de serigrafia de la huella a 0,8 mm como minimo
    for it in fp.GraphicalItems():
        if isinstance(it, pcbnew.PCB_TEXT) and it.GetTextHeight() < mm(0.8):
            it.SetTextSize(pcbnew.VECTOR2I(mm(0.8), mm(0.8))); it.SetTextThickness(mm(0.12))

# ------------------------------------------------------------------ taladros de utillaje (JLCPCB Economic)
# 1,152 mm sin metalizar, con 0,148 mm de apertura de mascara, en esquinas opuestas y lejos de las piezas
TOOLING = [("TH1", 2.0, 2.0), ("TH2", 2.0, BH - 2.0), ("TH3", BW - 2.0, 2.0)]
for ref, x, y in TOOLING:
    fp = pcbnew.FOOTPRINT(board)
    fp.SetReference(ref); fp.SetValue("Tooling 1.152")
    fp.Reference().SetVisible(False); fp.Value().SetVisible(False)
    fp.Reference().SetLayer(pcbnew.F_Fab); fp.Value().SetLayer(pcbnew.F_Fab)
    pad = pcbnew.PAD(fp)
    pad.SetAttribute(pcbnew.PAD_ATTRIB_NPTH)
    pad.SetShape(pcbnew.PAD_SHAPE_CIRCLE)
    pad.SetSize(pcbnew.VECTOR2I(mm(1.152), mm(1.152)))
    pad.SetDrillSize(pcbnew.VECTOR2I(mm(1.152), mm(1.152)))
    pad.SetLayerSet(pad.UnplatedHoleMask())
    pad.SetLocalSolderMaskMargin(mm(0.148))
    fp.Add(pad)
    fp.SetBoardOnly(True); fp.SetExcludedFromBOM(True); fp.SetExcludedFromPosFiles(True)
    board.Add(fp)
    fp.SetPosition(V(x, y))
    fps[ref] = fp

# ------------------------------------------------------------------ serigrafia
def silk(textstr, x, y, size=0.8, layer=pcbnew.F_SilkS, rot=0):
    t = pcbnew.PCB_TEXT(board)
    t.SetText(textstr); t.SetPosition(V(x, y)); t.SetLayer(layer)
    t.SetTextSize(pcbnew.VECTOR2I(mm(size), mm(size))); t.SetTextThickness(mm(size * 0.15))
    t.SetTextAngleDegrees(rot)
    if layer == pcbnew.B_SilkS:
        t.SetMirrored(True)
    board.Add(t)
B_ = pcbnew.B_SilkS
# Cara de las piezas: nombre de cada puerto, letra de cada fila, pines del I2C y nombre de cada pieza
for k, name in enumerate(["P%d" % (i + 1) for i in range(NPORT)] + ["I2C"]):
    silk(name, PORT_X[k], ROW_G - 2.9, 1.0)
# polaridad de los puertos en vertical junto a P1, y del I2C a su derecha
for row, letter in enumerate("-+D"):
    silk(letter, COL0 - 2.5, ROW_G + 2.54 * row, 1.3)
silk("-", BW - 1.2, ROW_G, 1.3)
silk("+", BW - 1.2, ROW_V, 1.3)
silk("SCL", BW - 1.2, ROW_G + 5.08, 0.8, rot=90)
silk("SDA", BW - 1.2, ROW_G + 7.62, 0.8, rot=90)
# jumper de VPORT
JPX, JPY = PLACE["JP1"][2], PLACE["JP1"][3]
silk("5V", JPX - 2.6, JPY, 0.8)
silk("3V3", JPX + 5.08 + 2.5, JPY, 0.8)
silk("BOOT", 27.6, 1.8, 1.0)
for x, name in zip(TEST_X, ["LED", "RGB", "POT", "BTN"]):
    silk(name, x, TEST_LBL_Y, 1.0)
silk("EXT PWR", 13.5, BH - 4.6, 0.8, rot=90)
# Cara de abajo: nombre, version, que pata del PIC va a cada puerto y a cada pieza
silk("USB Multitool v2.0", 56.0, 23.4, 1.0, B_)
silk("IDEAA Lab", 56.0, 25.0, 0.8, B_)
for k, (pin, func) in enumerate([("RC5", "PWM1"), ("RC6", "PWM2"), ("RC2", "AN6"), ("RA5", "T1CK"),
                                 ("RB5", "RX"), ("RB7", "TX"), ("RB6", "RB4")]):
    yl = ROW_S + 3.0 + (2.0 if k == NPORT else 0.0)     # el I2C tiene un pin mas
    silk(pin, PORT_X[k], yl, 0.8, B_)
    silk(func, PORT_X[k], yl + 1.4, 0.8, B_)
for x, (name, pin) in zip(TEST_X, [("LED", "RC0"), ("RGB", "RC7"), ("POT", "RA4"), ("BTN", "RC1")]):
    silk(name, x, TEST_LBL_Y + 1.8, 0.8, B_)
    silk(pin, x, TEST_LBL_Y + 3.2, 0.8, B_)
for txt, x, y in [("BOOT RA3", 28.4, 1.8), ("EXT PWR", 20.0, JPY + 2.1), ("5V/3V3", JPX + 2.54, JPY + 2.1)]:
    silk(txt, x, y, 0.8, B_)

if not RUTAR:
    out = os.path.join(PRJDIR, PRJ + ".kicad_pcb")
    board.Save(out)
    print("guardado sin rutar:", out)
    sys.exit(0)

# ------------------------------------------------------------------ enrutador
NX, NY = int(round(BW / G)) + 1, int(round(BH / G)) + 1
xs = np.arange(NX) * G
ys = np.arange(NY) * G
FREE, BLOCK, AVOID = -1, -2, -3   # AVOID: libre, pero vedado a la red que se esta trazando
occ = [np.full((NY, NX), FREE, dtype=np.int32) for _ in range(2)]   # 0 = F.Cu, 1 = B.Cu
netid = {n: i for i, n in enumerate(netinfo)}
RPAD = CLEAR + 0.04 + TRACK / 2   # 0,04 mm de margen por la rejilla

def paint_rect(layer, x1, y1, x2, y2, extra, nid):
    """Marca las celdas a distancia <= extra del rectangulo."""
    i1, i2 = max(0, int((y1 - extra) / G) - 1), min(NY, int((y2 + extra) / G) + 2)
    j1, j2 = max(0, int((x1 - extra) / G) - 1), min(NX, int((x2 + extra) / G) + 2)
    if i1 >= i2 or j1 >= j2:
        return
    yy, xx = np.meshgrid(ys[i1:i2], xs[j1:j2], indexing="ij")
    dx = np.maximum(np.maximum(x1 - xx, 0), xx - x2)
    dy = np.maximum(np.maximum(y1 - yy, 0), yy - y2)
    mask = dx * dx + dy * dy <= extra * extra + 1e-9
    sub = occ[layer][i1:i2, j1:j2]
    if nid == BLOCK:
        sub[mask] = BLOCK
    else:
        cur = sub[mask]
        sub[mask] = np.where((cur == FREE) | (cur == AVOID), nid, np.where(cur == nid, nid, BLOCK))

def paint_seg(layer, x1, y1, x2, y2, extra, nid):
    lo_x, hi_x, lo_y, hi_y = min(x1, x2), max(x1, x2), min(y1, y2), max(y1, y2)
    i1, i2 = max(0, int((lo_y - extra) / G) - 1), min(NY, int((hi_y + extra) / G) + 2)
    j1, j2 = max(0, int((lo_x - extra) / G) - 1), min(NX, int((hi_x + extra) / G) + 2)
    yy, xx = np.meshgrid(ys[i1:i2], xs[j1:j2], indexing="ij")
    vx, vy = x2 - x1, y2 - y1
    L2 = vx * vx + vy * vy
    t = np.clip(((xx - x1) * vx + (yy - y1) * vy) / L2, 0, 1) if L2 > 0 else 0
    d2 = (xx - (x1 + t * vx)) ** 2 + (yy - (y1 + t * vy)) ** 2
    mask = d2 <= extra * extra + 1e-9
    sub = occ[layer][i1:i2, j1:j2]
    cur = sub[mask]
    sub[mask] = np.where((cur == FREE) | (cur == AVOID), nid, np.where(cur == nid, nid, BLOCK))

def bbox_local(item):
    bb = item.GetBoundingBox()
    return (pcbnew.ToMM(bb.GetLeft()) - OX, pcbnew.ToMM(bb.GetTop()) - OY,
            pcbnew.ToMM(bb.GetRight()) - OX, pcbnew.ToMM(bb.GetBottom()) - OY)

PADS = {}   # (ref, num) -> lista de (layer, rect, net)
for ref, fp in fps.items():
    for pad in fp.Pads():
        x1, y1, x2, y2 = bbox_local(pad)
        n = pad.GetNetname()
        nid = netid.get(n, BLOCK) if n else BLOCK
        layers = [0, 1] if pad.GetAttribute() in (pcbnew.PAD_ATTRIB_PTH, pcbnew.PAD_ATTRIB_NPTH) else [0]
        if pad.GetAttribute() == pcbnew.PAD_ATTRIB_NPTH:
            nid = BLOCK
        for L in layers:
            paint_rect(L, x1, y1, x2, y2, RPAD, nid)
        if n:
            PADS.setdefault((ref, pad.GetNumber()), []).append((layers, (x1, y1, x2, y2), n))

# borde de placa y zonas prohibidas
for L in (0, 1):
    e = EDGE_CLEAR + TRACK / 2
    for (a, b, c, d) in [(-1, -1, BW + 1, e), (-1, BH - e, BW + 1, BH + 1), (-1, -1, e, BH + 1), (BW - e, -1, BW + 1, BH + 1)]:
        paint_rect(L, a, b, c, d, 0, BLOCK)
for (a, b, c, d) in TOP_KEEPOUT:
    paint_rect(0, a, b, c, d, TRACK / 2, BLOCK)
# esquinas redondeadas: bloquear lo que cae fuera del arco
for (cx, cy) in [(R, R), (BW - R, R), (R, BH - R), (BW - R, BH - R)]:
    for L in (0, 1):
        i1, i2 = max(0, int((cy - R - 0.1) / G)), min(NY, int((cy + R + 0.1) / G) + 1)
        j1, j2 = max(0, int((cx - R - 0.1) / G)), min(NX, int((cx + R + 0.1) / G) + 1)
        yy, xx = np.meshgrid(ys[i1:i2], xs[j1:j2], indexing="ij")
        corner = ((xx < R) | (xx > BW - R)) & ((yy < R) | (yy > BH - R))
        far = np.hypot(xx - cx, yy - cy) > R - EDGE_CLEAR - TRACK / 2
        occ[L][i1:i2, j1:j2][corner & far] = BLOCK

VIA_R_CELLS = int(math.ceil((VIA_D / 2 - TRACK / 2) / G))
VIA_DISK = [(di, dj) for di in range(-VIA_R_CELLS, VIA_R_CELLS + 1) for dj in range(-VIA_R_CELLS, VIA_R_CELLS + 1)
            if (di * G) ** 2 + (dj * G) ** 2 <= (VIA_D / 2 - TRACK / 2) ** 2 + 1e-9]

def via_ok(i, j, nid):
    for L in (0, 1):
        o = occ[L]
        for di, dj in VIA_DISK:
            ii, jj = i + di, j + dj
            if not (0 <= ii < NY and 0 <= jj < NX):
                return False
            v = o[ii, jj]
            if v != FREE and v != nid:
                return False
    # taladros: ni encima ni pegados a otra via (aunque sea de la misma red)
    x, y = j * G, i * G
    return all(math.dist((x, y), v) >= 0.65 or math.dist((x, y), v) < 0.01 for v in VIAS)

def cell(x, y):
    return int(round(y / G)), int(round(x / G))

def pad_cells(ref, num):
    out = set()
    for layers, (x1, y1, x2, y2), n in PADS[(ref, num)]:
        k = 0.15 * min(x2 - x1, y2 - y1)
        x1, y1, x2, y2 = x1 + k, y1 + k, x2 - k, y2 - k
        for L in layers:
            for i in range(int(math.ceil(y1 / G)), int(math.floor(y2 / G)) + 1):
                for j in range(int(math.ceil(x1 / G)), int(math.floor(x2 / G)) + 1):
                    out.add((L, i, j))
    return out

def pad_center(ref, num):
    layers, (x1, y1, x2, y2), n = PADS[(ref, num)][0]
    return (x1 + x2) / 2, (y1 + y2) / 2, layers

SQ2 = math.sqrt(2)
MOVES = [(0, 1, 1), (1, 0, 1), (0, -1, 1), (-1, 0, 1), (1, 1, SQ2), (1, -1, SQ2), (-1, 1, SQ2), (-1, -1, SQ2)]
VIA_COST = 18.0
BOTTOM_COST = 1.6

def astar(src, dst, nid, bottom_cost=BOTTOM_COST, goal=None):
    """src, dst: conjuntos de (layer, i, j). Devuelve la lista de celdas."""
    if goal is None:
        tgt = np.array([(i, j) for _, i, j in dst])
        ti, tj = tgt[:, 0].mean(), tgt[:, 1].mean()
    else:
        ti, tj = goal
    def h(i, j):
        di, dj = abs(i - ti), abs(j - tj)
        return (max(di, dj) - min(di, dj)) + SQ2 * min(di, dj)
    openh, came, gbest = [], {}, {}
    for s in src:
        gbest[s] = 0.0
        heapq.heappush(openh, (h(s[1], s[2]), 0.0, s, None))
    best_dir = {}
    while openh:
        f, g, cur, prev = heapq.heappop(openh)
        if g > gbest.get(cur, 1e18) + 1e-9:
            continue
        if cur in came:
            continue
        came[cur] = prev
        if cur in dst:
            path = []
            while cur is not None:
                path.append(cur); cur = came[cur]
            return path[::-1]
        L, i, j = cur
        o = occ[L]
        lc = bottom_cost if L == 1 else 1.0
        pdir = None
        if prev is not None and prev[0] == L:
            pdir = (i - prev[1], j - prev[2])
        for di, dj, c in MOVES:
            ii, jj = i + di, j + dj
            if not (0 <= ii < NY and 0 <= jj < NX):
                continue
            v = o[ii, jj]
            if v != FREE and v != nid:
                continue
            if di and dj:
                v1, v2 = o[i + di, j], o[i, j + dj]
                if (v1 != FREE and v1 != nid) or (v2 != FREE and v2 != nid):
                    continue
            nxt = (L, ii, jj)
            cost = c * lc
            if pdir is not None and pdir != (di, dj):
                cost += 0.6          # penalizar giros: pistas mas limpias
            ng = g + cost
            if ng < gbest.get(nxt, 1e18):
                gbest[nxt] = ng
                heapq.heappush(openh, (ng + h(ii, jj), ng, nxt, cur))
        # via
        if via_ok(i, j, nid):
            nxt = (1 - L, i, j)
            ng = g + VIA_COST
            if ng < gbest.get(nxt, 1e18):
                gbest[nxt] = ng
                heapq.heappush(openh, (ng + h(i, j), ng, nxt, cur))
    return None

def simplify(path):
    """Agrupa celdas en tramos rectos y vias."""
    segs, vias = [], []
    run = [path[0]]
    for a, b in zip(path, path[1:]):
        if a[0] != b[0]:
            if len(run) > 1:
                segs.append((run[0][0], run))
            vias.append((a[1], a[2]))
            run = [b]
            continue
        run.append(b)
    if len(run) > 1:
        segs.append((run[0][0], run))
    out = []
    for L, pts in segs:
        poly = [pts[0]]
        for k in range(1, len(pts) - 1):
            d1 = (pts[k][1] - pts[k - 1][1], pts[k][2] - pts[k - 1][2])
            d2 = (pts[k + 1][1] - pts[k][1], pts[k + 1][2] - pts[k][2])
            if d1 != d2:
                poly.append(pts[k])
        poly.append(pts[-1])
        out.append((L, [(p[2] * G, p[1] * G) for p in poly]))
    return out, [(j * G, i * G) for i, j in vias]

LAYER = {0: pcbnew.F_Cu, 1: pcbnew.B_Cu}
def add_track(L, x1, y1, x2, y2, n, width=None):
    width = width or TRACK
    if abs(x1 - x2) < 1e-6 and abs(y1 - y2) < 1e-6:
        return
    t = pcbnew.PCB_TRACK(board)
    t.SetStart(V(x1, y1)); t.SetEnd(V(x2, y2)); t.SetWidth(mm(width))
    t.SetLayer(LAYER[L]); t.SetNet(netinfo[n]); board.Add(t); ADDED.append(t)
    paint_seg(L, x1, y1, x2, y2, width / 2 + RPAD, netid[n])

VIAS = []
ADDED = []                        # pistas y vias puestas, para poder deshacer un intento de ruteado
def add_via(x, y, n):
    VIAS.append((x, y))
    v = pcbnew.PCB_VIA(board)
    v.SetPosition(V(x, y)); v.SetWidth(mm(VIA_D)); v.SetDrill(mm(VIA_DRILL)); v.SetNet(netinfo[n])
    board.Add(v); ADDED.append(v)
    for L in (0, 1):
        paint_rect(L, x, y, x, y, VIA_D / 2 + RPAD, netid[n])

def mst_pairs(pins):
    """Orden de conexion por arbol de expansion minima entre los pines."""
    pts = [pad_center(*p)[:2] for p in pins]
    inside, pairs = {0}, []
    while len(inside) < len(pins):
        best = None
        for a in inside:
            for b in range(len(pins)):
                if b in inside:
                    continue
                d = math.dist(pts[a], pts[b])
                if best is None or d < best[0]:
                    best = (d, a, b)
        pairs.append((pins[best[1]], pins[best[2]])); inside.add(best[2])
    return pairs

failed = []

# --- Salida del USB-C de datos trazada a mano (filas A y B intercaladas a 0,5 mm), igual que en la
# v1.0 pero 1 mm mas abajo. Pads de J1 en x = 7,245; y (+DY): GND 7,3 | VBUS 8,1 | CC1 9,25 | D- 9,75
# | D+ 10,25 | D- 10,75 | D+ 11,25 | CC2 12,25 | VBUS 12,9 | GND 13,7
F, B = 0, 1
def padxy(ref, num):
    q = fps[ref].FindPadByNumber(num).GetPosition()
    return round(pcbnew.ToMM(q.x) - OX, 4), round(pcbnew.ToMM(q.y) - OY, 4)
DPX, DPY = padxy("U1", "19")      # D+
DNX, DNY = padxy("U1", "18")      # D-
F1X1, F1Y = padxy("F1", "1")
USB_TRACKS = [
    ("GND", F, [(7.245, 7.3), (7.245, 6.5)], 0.3),
    ("GND", F, [(7.245, 13.7), (7.245, 14.6)], 0.3),
    ("/VBUS", F, [(7.245, 8.1), (8.1, 8.1), (8.55, 7.6)], 0.3),
    ("/VBUS", F, [(7.245, 12.9), (8.1, 12.9), (8.6, 13.25)], 0.3),
    ("/VBUS", B, [(8.6, 13.25), (7.8, 12.45), (4.6, 12.45), (4.6, 8.55), (7.6, 8.55), (8.55, 7.6)], 0.3),
    ("/CC1", F, [(7.245, 9.25), (8.1, 9.25), (8.6, 8.75), (9.6, 8.75), (9.6, 7.3), (10.4, 6.5)], TRACK),
    ("/CC2", F, [(7.245, 12.25), (8.1, 12.25), (8.45, 12.6), (9.6, 12.6), (9.6, 13.7), (10.4, 14.5)], TRACK),
    ("/USB_DN", F, [(7.245, 9.75), (8.3, 9.75), (8.6, 9.45), (9.4, 9.45), (10.95, 11.0)], TRACK),
    ("/USB_DN", F, [(7.245, 10.75), (8.1, 10.75), (8.35, 11.0), (12.3, 11.0)], TRACK),
    ("/USB_DP", F, [(7.245, 10.25), (8.75, 10.25)], TRACK),
    ("/USB_DP", F, [(7.245, 11.25), (8.05, 11.25), (8.6, 11.8), (9.0, 11.8)], TRACK),
    ("/USB_DP", B, [(9.0, 11.8), (8.75, 10.25)], TRACK),
    ("/USB_DP", B, [(8.75, 10.25), (DPX, 10.25)], TRACK),
]
PRE_TRACKS = [(n, L, [(x, y + DY) for x, y in pts], w) for n, L, pts, w in USB_TRACKS]
PRE_TRACKS += [
    # VBUS sube por debajo hasta el fusible
    ("/VBUS", B, [(8.55, 7.6 + DY), (8.55, F1Y + 1.05), (9.6, F1Y)], 0.3),
    ("/VBUS", F, [(9.6, F1Y), (F1X1, F1Y)], 0.3),
    # D- y D+ suben al PIC por debajo de su cuerpo
    ("/USB_DN", F, [(12.3, 11.0 + DY), (12.3, PICY), (DNX, PICY), (DNX, DNY)], TRACK),
    ("/USB_DP", B, [(DPX, 10.25 + DY), (DPX, PICY - 0.9)], TRACK),
    ("/USB_DP", F, [(DPX, PICY - 0.9), (DPX, DPY)], TRACK),
]
PRE_VIAS = [("/VBUS", 8.55, 7.6 + DY), ("/VBUS", 8.6, 13.25 + DY), ("/VBUS", 9.6, F1Y),
            ("/USB_DP", 8.75, 10.25 + DY), ("/USB_DP", 9.0, 11.8 + DY), ("/USB_DP", DPX, PICY - 0.9)]

# --- +5V de la logica hasta la fuente de Q1 (0,5 mm): por debajo, bajando entre el PIC y el ICSP y
# siguiendo bajo la fila inferior del PIC; las senales del ICSP salen libres hacia la derecha por debajo
F1X, F1Y = padxy("F1", "2")
QSX, QSY = padxy("Q1", "2")       # fuente
XV5 = 31.0                        # bajada por la cara inferior
PRE_TRACKS += [
    ("+5V", F, [(F1X, F1Y), (15.2, F1Y)], 0.5),
    ("+5V", B, [(15.2, F1Y), (20.55, F1Y), (20.55, 12.45), (XV5 - 0.45, 12.45), (XV5, QSY - 0.75)], 0.5),
    ("+5V", F, [(XV5, QSY - 0.75), (XV5 + 0.75, QSY), (QSX, QSY)], 0.5),
]
PRE_VIAS += [("+5V", 15.2, F1Y), ("+5V", XV5, QSY - 0.75)]

# --- USB de alimentacion: VBUS2 de los dos pads de J10 al anodo de D4
VA = padxy("J10", "A4"); VB = padxy("J10", "B4")      # x 17,6 y 22,4
DAX, DAY = padxy("D4", "2")                           # anodo
DKX, DKY = padxy("D4", "1")                           # catodo
QDX, QDY = padxy("Q1", "3")                           # drenador
YB = 17.4
PRE_TRACKS += [
    ("/VBUS2", F, [VB, (VB[0], VB[1] - 1.3)], 0.3),   # el pad de GND vecino queda a 0,8 mm
    ("/VBUS2", F, [(VB[0], VB[1] - 1.3), (VB[0] + 0.4, 17.1), (DAX - 0.4, 17.1), (DAX, DAY - 0.9)], 0.8),
    ("/VBUS2", F, [VA, (VA[0], YB)], 0.6),
    ("/VBUS2", B, [(VA[0], YB), (VB[0], YB)], 0.6),
]
PRE_VIAS += [("/VBUS2", VA[0], YB), ("/VBUS2", VB[0], YB)]
# GND de R13 unido por arriba al de R12 (que lleva su via): entre ambos pasan muchas senales por debajo
R13G = padxy("R13", "2"); R12G = padxy("R12", "2")
PRE_TRACKS += [("GND", F, [(R13G[0], R13G[1] + 0.2), (R12G[0], R12G[1] + 0.2)], 0.3)]
# y la del LED de estado (D1), entre el ICSP y R3
D1G = padxy("D1", "3")
PRE_TRACKS += [("GND", F, [D1G, (25.0, 10.75)], 0.3)]
PRE_VIAS += [("GND", 25.0, 10.75)]

# --- VSRC (catodo de D4 y drenador de Q1): baja a JP1-1 pasando por C5, y sube a la entrada del regulador
UIX, UIY = padxy("U2", "3")                           # entrada del AMS1117
JP = {k: padxy("JP1", k) for k in "123"}
XVS = 29.2
PRE_TRACKS += [
    ("/VSRC", F, [(DKX, DKY), (XVS, DKY), (XVS + 0.2, QDY), (QDX, QDY)], 0.8),
    ("/VSRC", F, [(XVS, DKY), (XVS, JP["1"][1] - 1.2), (JP["1"][0], JP["1"][1] - 0.4)], 0.8),
    ("/VSRC", F, [(XVS, DKY), (XVS + 0.3, DKY - 0.3), (XVS + 0.3, UIY + 0.75), (UIX, UIY)], 0.5),
]
# --- 3V3: aleta del regulador, C7 y JP1-3
C7X, C7Y = padxy("C7", "1")
TABY = PLACE["U2"][3] + 3.15                          # aleta (salida) del AMS1117, girado 270: abajo
PRE_TRACKS += [
    ("/3V3", F, [(C7X - 0.35, TABY + 0.95), (C7X, TABY + 1.3), (C7X, C7Y)], 0.5),
    ("/3V3", F, [(C7X, C7Y), (C7X, C7Y + 1.0), (JP["3"][0], C7Y + 1.0 + (JP["3"][0] - C7X)), JP["3"]], 0.5),
]
# --- VPORT: de JP1-2 por debajo del jumper y subiendo delante de P1 a su pin V; despues bus de 1 mm por
# debajo a lo largo de la fila V (con el I2C)
XVP = PORT_X[0] - 1.7
PRE_TRACKS += [
    # por debajo, rodeando el jumper: la cara de arriba queda libre para las senales que van a los puertos
    ("/VPORT", B, [JP["2"], (JP["2"][0], JP["2"][1] + 1.9), (XVP - 0.7, JP["2"][1] + 1.9), (XVP, JP["2"][1] + 1.2),
                   (XVP, ROW_V + 0.76), (XVP + 0.76, ROW_V), (PORT_X[0], ROW_V)], 0.8),
    ("/VPORT", F, [padxy("R19", "1"), (34.15, 20.05), (33.4, 20.8), (JP["2"][0] + 0.4, 21.75)], 0.3),
    ("/VPORT", B, [(PORT_X[0], ROW_V), (PORT_X[NPORT], ROW_V)], 1.0),
    # fila G unida por debajo, hasta el I2C: ningun pad de GND de los puertos queda en una isla
    ("GND", B, [(PORT_X[0], ROW_G), (PORT_X[NPORT], ROW_G)], 0.5),
]
# pull-ups de las senales (R20-R25): via al bus de VPORT justo encima de cada una
for k in range(NPORT):
    xr = PLACE["R%d" % (20 + k)][2]
    PRE_TRACKS.append(("/VPORT", F, [(xr, ROW_V), padxy("R%d" % (20 + k), "1")], 0.4))
    PRE_VIAS.append(("/VPORT", xr, ROW_V))

PRE_CELLS = {}
def seg_cells(L, x1, y1, x2, y2):
    n = max(1, int(math.ceil(math.hypot(x2 - x1, y2 - y1) / (G / 2))))
    out = set()
    for k in range(n + 1):
        t = k / n
        i, j = cell(x1 + t * (x2 - x1), y1 + t * (y2 - y1))
        out.add((L, i, j))
    return out
for n, L, pts, w in PRE_TRACKS:
    for (x1, y1), (x2, y2) in zip(pts, pts[1:]):
        add_track(L, x1, y1, x2, y2, n, w)
        PRE_CELLS.setdefault(n, set()).update(seg_cells(L, x1, y1, x2, y2))
for n, x, y in PRE_VIAS:
    add_via(x, y, n)
    i, j = cell(x, y)
    PRE_CELLS.setdefault(n, set()).update({(0, i, j), (1, i, j)})
PREROUTED = {"/USB_DP", "/USB_DN", "/VBUS", "/CC1", "/CC2"}
NO_GND_VIA = {"J1", "J10", "R13", "D1"}   # J1/J10: al blindaje y a los planos; R13 y D1: via fija

def add_path(n, path, a):
    segs, vias = simplify(path)
    for L, poly in segs:
        for (x1, y1), (x2, y2) in zip(poly, poly[1:]):
            add_track(L, x1, y1, x2, y2, n)
    for (x, y) in vias:
        add_via(x, y, n)
    first = path[0]
    # el pad (de los que llevan ese numero) donde empieza el camino: el AMS1117 tiene el 2 dos veces
    fx, fy = first[2] * G, first[1] * G
    rects = [r for _, r, _ in PADS[a]]
    x1, y1, x2, y2 = min(rects, key=lambda r: math.dist(((r[0] + r[2]) / 2, (r[1] + r[3]) / 2), (fx, fy)))
    ax, ay = (x1 + x2) / 2, (y1 + y2) / 2
    if (first[1], first[2]) != cell(ax, ay):
        add_track(first[0], ax, ay, first[2] * G, first[1] * G, n)

def route_net(n):
    """Prim: une cada pin al arbol ya trazado (pistas previas incluidas), del mas cercano al mas lejano."""
    nid = netid[n]
    saved = []
    for (x1, y1, x2, y2) in AVOID_TOP.get(n, []):
        i1, i2, j1, j2 = int(y1 / G), int(y2 / G) + 1, int(x1 / G), int(x2 / G) + 1
        sub = occ[0][i1:i2, j1:j2]
        saved.append((i1, i2, j1, j2, sub.copy()))
        sub[sub == FREE] = AVOID
    try:
        route_net_core(n, nid)
    finally:
        for i1, i2, j1, j2, old in saved:
            sub = occ[0][i1:i2, j1:j2]
            sub[sub == AVOID] = FREE

def route_net_core(n, nid):
    pins = [p for p in nets[n] if (p[0], p[1]) in PADS]
    tree = set(PRE_CELLS.get(n, set()))
    todo = []
    for p in pins:
        pc = pad_cells(*p)
        if tree & pc:
            tree |= pc
        else:
            todo.append(p)
    if not tree:
        tree = set(pad_cells(*todo[0])); todo = todo[1:]
    while todo:
        tarr = np.array([(i, j) for _, i, j in tree], dtype=float)
        best = None
        for p in todo:
            cx, cy, _ = pad_center(*p)
            ci, cj = cy / G, cx / G
            d2 = (tarr[:, 0] - ci) ** 2 + (tarr[:, 1] - cj) ** 2
            k = int(np.argmin(d2))
            if best is None or d2[k] < best[0]:
                best = (d2[k], p, tuple(tarr[k]))
        _, p, goal = best
        todo.remove(p)
        path = astar(pad_cells(*p), tree, nid, goal=goal)
        if path is None:
            failed.append((n, p))
            continue
        add_path(n, path, p)
        tree |= set(path) | pad_cells(*p)

ROUTE_ORDER += [n for n in nets if n not in ROUTE_ORDER and n != "GND" and not n.startswith("unconnected")]
# los dos pads 2 del AMS1117 (pata y aleta) estan unidos dentro del componente
fps["U2"].SetDuplicatePadNumbersAreJumpers(True)
# Rutado con reintentos: si alguna red falla, se deshace todo, esa red pasa al principio y se repite
SNAP = ([o.copy() for o in occ], len(ADDED), len(VIAS))
order = [n for n in ROUTE_ORDER if n not in PREROUTED]
for intento in range(12):
    for n in order:
        route_net(n)
    if not failed:
        break
    malas = list(dict.fromkeys(f[0] for f in failed))
    print("intento", intento + 1, "falla:", malas, flush=True)
    if intento == 11:
        break
    for k in range(2):
        occ[k][:] = SNAP[0][k]
    for it in ADDED[SNAP[1]:]:
        board.Remove(it)
    del ADDED[SNAP[1]:]; del VIAS[SNAP[2]:]; failed.clear()
    order = malas + [n for n in order if n not in malas]
print("orden final:", order)

# ------------------------------------------------------------------ GND: vias junto a cada pad de GND en la cara superior
GNDN = "GND"
gid = netid[GNDN]
gnd_vias = []
for (ref, num), lst in PADS.items():
    layers, (x1, y1, x2, y2), n = lst[0]
    if n != GNDN or layers != [0] or ref in NO_GND_VIA:
        continue
    cx, cy = (x1 + x2) / 2, (y1 + y2) / 2
    ci, cj = cell(cx, cy)
    best = None
    for r in range(4, 60):
        for di in range(-r, r + 1):
            for dj in range(-r, r + 1):
                if max(abs(di), abs(dj)) != r:
                    continue
                i, j = ci + di, cj + dj
                if 0 <= i < NY and 0 <= j < NX and via_ok(i, j, gid):
                    path = astar(pad_cells(ref, num), {(0, i, j)}, gid)
                    if path and len(path) < 110:
                        best = (i, j, path)
                        break
            if best:
                break
        if best:
            break
    if not best:
        failed.append((GNDN, (ref, num), "via"))
        continue
    i, j, path = best
    segs, _ = simplify(path)
    for L, poly in segs:
        for (x1_, y1_), (x2_, y2_) in zip(poly, poly[1:]):
            add_track(L, x1_, y1_, x2_, y2_, GNDN)
    add_track(0, cx, cy, path[0][2] * G, path[0][1] * G, GNDN)
    add_via(j * G, i * G, GNDN)
    gnd_vias.append((ref, num))

# ------------------------------------------------------------------ planos de GND en las dos caras
for layer in (pcbnew.F_Cu, pcbnew.B_Cu):
    z = pcbnew.ZONE(board)
    z.SetLayer(layer)
    z.SetNet(netinfo[GNDN])
    z.SetLocalClearance(mm(0.25))
    z.SetMinThickness(mm(0.2))
    z.SetPadConnection(pcbnew.ZONE_CONNECTION_THERMAL)
    z.SetThermalReliefGap(mm(0.25))
    z.SetThermalReliefSpokeWidth(mm(0.3))
    ol = z.Outline()
    ol.NewOutline()
    for (x, y) in [(0, 0), (BW, 0), (BW, BH), (0, BH)]:
        ol.Append(mm(OX + x), mm(OY + y))
    board.Add(z)

# vias de cosido de GND en una rejilla, donde quepan
stitch = 0
for y in np.arange(1.5, BH - 1.0, 2.5):
    for x in np.arange(1.5, BW - 1.0, 2.5):
        i, j = cell(x, y)
        ok = via_ok(i, j, gid) and all(math.dist((j * G, i * G), v) >= 1.0 for v in VIAS)
        # no poner vias de cosido pegadas a otras redes: margen extra
        if ok:
            add_via(j * G, i * G, GNDN); stitch += 1

filler = pcbnew.ZONE_FILLER(board)
filler.Fill(board.Zones())

out = os.path.join(PRJDIR, PRJ + ".kicad_pcb")
board.Save(out)
# Rellenar los planos sobre la placa ya guardada: el relleno en memoria puede quedar vacio
board = pcbnew.LoadBoard(out)
board.BuildConnectivity()
ok = pcbnew.ZONE_FILLER(board).Fill(board.Zones())

# Trozos de plano de GND que no quedan unidos al plano principal por vias o patas pasantes:
# la rejilla de cosido puede no caber en ellos si las pistas los encierran. A cada grupo
# aislado se le pone una via donde su cobre coincide con el plano principal de la otra
# cara, lo mas cerca posible de su centro. Si solo se une por pads SMD, el DRC lo dira.
def grupos_gnd():
    gn = board.GetNetcodeFromNetname("GND")
    isl = []
    for z in board.Zones():
        if z.GetNetCode() != gn:
            continue
        L = z.GetLayer()
        fpl = z.GetFilledPolysList(L)
        for k in range(fpl.OutlineCount()):
            isl.append((L, fpl, k, abs(fpl.Outline(k).Area())))
    par = list(range(len(isl)))
    def raiz(a):
        while par[a] != a:
            par[a] = par[par[a]]; a = par[a]
        return a
    pts = [t.GetPosition() for t in board.GetTracks() if t.Type() == pcbnew.PCB_VIA_T and t.GetNetCode() == gn]
    pts += [p.GetPosition() for f in board.GetFootprints() for p in f.Pads()
            if p.GetNetCode() == gn and p.GetAttribute() == pcbnew.PAD_ATTRIB_PTH]
    for q in pts:
        hit = [n for n, (L, fpl, k, a) in enumerate(isl) if fpl.Contains(q, k)]
        for n in hit[1:]:
            par[raiz(n)] = raiz(hit[0])
    grupos = {}
    for n in range(len(isl)):
        grupos.setdefault(raiz(n), []).append(isl[n])
    return sorted(grupos.values(), key=lambda g: -sum(a for *_, a in g))
def dentro(fpl, k, xg, yg, r):
    return all(fpl.Contains(V(xg + dx, yg + dy), k) for dx, dy in ((0, 0), (r, 0), (-r, 0), (0, r), (0, -r)))
isla_vias = 0
gr = grupos_gnd()
principal = gr[0] if gr else []
r = VIA_D / 2 + 0.25
for g in gr[1:]:
    best = None
    for L, fpl, k, a in g:
        otra = [(f2, k2) for L2, f2, k2, a2 in principal if L2 != L]
        bb = fpl.Outline(k).BBox()
        x0, x1 = pcbnew.ToMM(bb.GetX()) - OX, pcbnew.ToMM(bb.GetRight()) - OX
        y0, y1 = pcbnew.ToMM(bb.GetY()) - OY, pcbnew.ToMM(bb.GetBottom()) - OY
        cx0, cy0 = (x0 + x1) / 2, (y0 + y1) / 2
        for y in np.arange(y0, y1, G):
            for x in np.arange(x0, x1, G):
                i, j = cell(x, y)
                if not (0 <= i < NY and 0 <= j < NX):
                    continue
                xg, yg = j * G, i * G
                if not dentro(fpl, k, xg, yg, r) or not any(dentro(f2, k2, xg, yg, r) for f2, k2 in otra):
                    continue
                if not via_ok(i, j, gid) or any(math.dist((xg, yg), v) < 1.0 for v in VIAS):
                    continue
                d = math.dist((xg, yg), (cx0, cy0))
                if best is None or d < best[0]:
                    best = (d, xg, yg)
    if best:
        add_via(best[1], best[2], GNDN); isla_vias += 1
    else:
        L, fpl, k, a = g[0]
        bb = fpl.Outline(k).BBox()
        print("trozo de GND sin hueco para via: %s x %.1f-%.1f y %.1f-%.1f" % (board.GetLayerName(L),
              pcbnew.ToMM(bb.GetX()) - OX, pcbnew.ToMM(bb.GetRight()) - OX, pcbnew.ToMM(bb.GetY()) - OY, pcbnew.ToMM(bb.GetBottom()) - OY))
board.Save(out)
if isla_vias:
    board = pcbnew.LoadBoard(out)
    board.BuildConnectivity()
    ok = pcbnew.ZONE_FILLER(board).Fill(board.Zones())
    board.Save(out)
stitch += isla_vias
print("guardado", out, "| planos rellenos:", ok, "| vias en islas:", isla_vias)
print("vias GND:", len(gnd_vias), "cosido:", stitch)
print("fallos:", failed if failed else "ninguno")
