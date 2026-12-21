"""Genera AnalizadorRF.kicad_pcb (USB Multitester): contorno, colocacion, enrutado y planos de GND.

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
NETFILE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(PRJDIR, "net.net")

# ------------------------------------------------------------------ reglas
BW, BH = 55.0, 21.0            # placa (mm)
OX, OY = 100.0, 100.0          # origen de la placa en la hoja
TRACK = 0.2
CLEAR = 0.15
EDGE_CLEAR = 0.3
VIA_D, VIA_DRILL = 0.6, 0.3
G = 0.05                       # rejilla del enrutador

# ------------------------------------------------------------------ colocacion
# ref: (biblioteca, huella, x, y, rotacion) en mm locales (0,0 = esquina superior izquierda)
PLACE = {
    "J1": ("Connector_USB", "USB_C_Receptacle_HCTL_HC-TYPE-C-16P-01A", 3.5, 10.5, 270),
    "F1": ("Fuse", "Fuse_1206_3216Metric", 12.5, 2.0, 0),
    "R1": ("Resistor_SMD", "R_0402_1005Metric", 10.4, 6.0, 90),
    "R2": ("Resistor_SMD", "R_0402_1005Metric", 10.4, 15.0, 270),
    "U1": ("Package_SO", "TSSOP-14_4.4x5mm_P0.65mm", 16.0, 10.5, 90),
    "C3": ("Capacitor_SMD", "C_0402_1005Metric", 16.0, 4.9, 90),
    "C1": ("Capacitor_SMD", "C_0402_1005Metric", 14.05, 16.0, 270),
    "C2": ("Capacitor_SMD", "C_0603_1608Metric", 12.3, 16.3, 270),
    # LED de estado debajo del PIC, ICSP a su derecha y pulsador SYNC en el borde de arriba
    "R3": ("Resistor_SMD", "R_0402_1005Metric", 16.65, 15.6, 270),
    "D1": (PRJ, "LED_XL-1615RGBC-WS2812B", 18.6, 17.6, 0),
    "C4": ("Capacitor_SMD", "C_0402_1005Metric", 21.0, 17.6, 90),
    "J2": (PRJ, "ICSP_Pads_1x05_P2.00mm", 20.5, 10.5, 90),
    "SW1": (PRJ, "SW_TS-1224W", 22.5, 1.8, 180),
    # pull-ups del I2C
    "R9": ("Resistor_SMD", "R_0402_1005Metric", 48.1, 17.0, 0),
    "R10": ("Resistor_SMD", "R_0402_1005Metric", 48.1, 18.5, 0),
}
# Puertos: columnas cada 5,08 mm (una tira de 3 pines y un hueco). Filas G, V, S con la V en el
# centro de la placa; el I2C (ultima columna) tiene una fila mas para SDA.
COL0, PITCH, ROW_G = 25.5, 5.08, 10.5 - 2.54
PORT_X = [round(COL0 + k * PITCH, 2) for k in range(6)]
for k in range(5):
    PLACE["J%d" % (3 + k)] = ("Connector_PinHeader_2.54mm", "PinHeader_1x03_P2.54mm_Vertical", PORT_X[k], ROW_G, 0)
    PLACE["R%d" % (4 + k)] = ("Resistor_SMD", "R_0402_1005Metric", PORT_X[k], 17.0, 90)
PLACE["J8"] = ("Connector_PinSocket_2.54mm", "PinSocket_1x04_P2.54mm_Vertical", PORT_X[5], ROW_G, 0)
# Orden de enrutado (GND va por planos y vias)
ROUTE_ORDER = ["/USB_DP", "/USB_DN", "/CC1", "/CC2", "/VUSB", "/VBUS", "/SYNC", "/SCL", "/SDA",
               "/P2_RC2", "/P1_RC3", "/P5_RC4", "/P3_RA4", "/P4_RA5", "/LED_RC5", "/LED_DIN",
               "/P1", "/P2", "/P3", "/P4", "/P5", "+5V"]
# Zonas donde no puede ir cobre en la capa superior (cuerpo metalico del USB-C)
TOP_KEEPOUT = [(0.0, 4.9, 6.4, 16.1)]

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
    if ref == "J1":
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
TOOLING = [("TH1", 2.0, 2.0), ("TH2", 2.0, 19.0), ("TH3", 53.0, 2.0)]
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

# ------------------------------------------------------------------ enrutador
NX, NY = int(round(BW / G)) + 1, int(round(BH / G)) + 1
xs = np.arange(NX) * G
ys = np.arange(NY) * G
FREE, BLOCK = -1, -2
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
        sub[mask] = np.where(cur == FREE, nid, np.where(cur == nid, nid, BLOCK))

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
    sub[mask] = np.where(cur == FREE, nid, np.where(cur == nid, nid, BLOCK))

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
    return True

def cell(x, y):
    return int(round(y / G)), int(round(x / G))

def pad_cells(ref, num):
    out = set()
    for layers, (x1, y1, x2, y2), n in PADS[(ref, num)]:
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

def astar(src, dst, nid, bottom_cost=BOTTOM_COST):
    """src, dst: conjuntos de (layer, i, j). Devuelve la lista de celdas."""
    tgt = np.array([(i, j) for _, i, j in dst])
    ti, tj = tgt[:, 0].mean(), tgt[:, 1].mean()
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
    t.SetLayer(LAYER[L]); t.SetNet(netinfo[n]); board.Add(t)
    paint_seg(L, x1, y1, x2, y2, width / 2 + RPAD, netid[n])

VIAS = []
def add_via(x, y, n):
    VIAS.append((x, y))
    v = pcbnew.PCB_VIA(board)
    v.SetPosition(V(x, y)); v.SetWidth(mm(VIA_D)); v.SetDrill(mm(VIA_DRILL)); v.SetNet(netinfo[n])
    board.Add(v)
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

# --- Salida del USB-C trazada a mano (filas A y B intercaladas a 0,5 mm)
# Pads de J1 en x = 7,245; y: GND 7,3 | VBUS 8,1 | CC1 9,25 | D- 9,75 | D+ 10,25 | D- 10,75
#                             | D+ 11,25 | CC2 12,25 | VBUS 12,9 | GND 13,7
F, B = 0, 1
PRE_TRACKS = [
    # GND de las filas A/B a las patas del blindaje (que son GND)
    ("GND", F, [(7.245, 7.3), (7.245, 6.5)], 0.3),
    ("GND", F, [(7.245, 13.7), (7.245, 14.6)], 0.3),
    # VBUS: las dos patas bajan a la cara inferior y suben junto a F1
    ("/VBUS", F, [(7.245, 8.1), (8.1, 8.1), (8.55, 7.6)], 0.3),
    ("/VBUS", F, [(7.245, 12.9), (8.1, 12.9), (8.6, 13.25)], 0.3),
    ("/VBUS", B, [(8.6, 13.25), (7.8, 12.45), (4.6, 12.45), (4.6, 8.55), (7.6, 8.55), (8.55, 7.6)], 0.3),
    ("/VBUS", B, [(8.55, 7.6), (8.55, 3.05), (9.6, 2.0)], 0.3),
    ("/VBUS", F, [(9.6, 2.0), (11.1, 2.0)], 0.3),
    # CC1 y CC2 a sus resistencias de 5k1
    ("/CC1", F, [(7.245, 9.25), (8.1, 9.25), (8.6, 8.75), (9.6, 8.75), (9.6, 7.3), (10.4, 6.5)], TRACK),
    ("/CC2", F, [(7.245, 12.25), (8.1, 12.25), (8.45, 12.6), (9.6, 12.6), (9.6, 13.7), (10.4, 14.5)], TRACK),
    # D-: B7 (9,75) baja en diagonal y se une a A7 (10,75); sigue a U1.12 por debajo del cuerpo
    ("/USB_DN", F, [(7.245, 9.75), (8.3, 9.75), (8.6, 9.45), (9.4, 9.45), (10.95, 11.0)], TRACK),
    ("/USB_DN", F, [(7.245, 10.75), (8.1, 10.75), (8.35, 11.0), (15.35, 11.0), (15.35, 7.625)], TRACK),
    # D+: A6 (10,25) y B6 (11,25) bajan a la cara inferior y suben bajo U1 hasta U1.13
    ("/USB_DP", F, [(7.245, 10.25), (8.75, 10.25)], TRACK),
    ("/USB_DP", F, [(7.245, 11.25), (8.05, 11.25), (8.6, 11.8), (9.0, 11.8)], TRACK),
    ("/USB_DP", B, [(9.0, 11.8), (8.75, 10.25)], TRACK),
    ("/USB_DP", B, [(8.75, 10.25), (14.7, 10.25), (14.7, 9.6)], TRACK),
    ("/USB_DP", F, [(14.7, 9.6), (14.7, 7.625)], TRACK),
]
# +5V de los puertos: bus de 0,5 mm por la cara inferior a lo largo de la fila V, alimentado
# desde la salida del fusible
f1p2 = fps["F1"].FindPadByNumber("2").GetPosition()
F1X, F1Y = pcbnew.ToMM(f1p2.x) - OX, pcbnew.ToMM(f1p2.y) - OY
PRE_TRACKS += [
    ("+5V", F, [(F1X, F1Y), (15.2, F1Y)], 0.5),
    ("+5V", B, [(15.2, F1Y), (15.2, 4.6), (23.0, 4.6), (23.0, 10.5), (PORT_X[5], 10.5)], 0.5),
    # fila G unida por debajo: ningun pad de GND de los puertos queda en una isla del plano
    ("GND", B, [(PORT_X[0], ROW_G), (PORT_X[5], ROW_G)], 0.5),
    # el GND del ICSP queda encerrado entre el PIC y el bus de +5V: se une a la fila G por arriba
    ("GND", F, [(20.5, 10.5), (21.9, 10.5), (23.3, 9.1), (23.3, ROW_G), (PORT_X[0], ROW_G)], 0.4),
]
PRE_VIAS = [("/VBUS", 8.55, 7.6), ("/VBUS", 8.6, 13.25), ("/VBUS", 9.6, 2.0),
            ("/USB_DP", 8.75, 10.25), ("/USB_DP", 9.0, 11.8), ("/USB_DP", 14.7, 9.6),
            ("+5V", 15.2, F1Y)]
for n, L, pts, w in PRE_TRACKS:
    for (x1, y1), (x2, y2) in zip(pts, pts[1:]):
        add_track(L, x1, y1, x2, y2, n, w)
for n, x, y in PRE_VIAS:
    add_via(x, y, n)
PREROUTED = {"/USB_DP", "/USB_DN", "/VBUS", "/CC1", "/CC2"}
NO_GND_VIA = {"J1"}       # sus GND van al blindaje

def route_pair(n, a, b, tree):
    nid = netid[n]
    src = pad_cells(*a) | tree
    dst = pad_cells(*b)
    path = astar(src, dst, nid)
    if path is None:
        failed.append((n, a, b))
        return tree
    segs, vias = simplify(path)
    ax, ay, _ = pad_center(*a); bx, by, _ = pad_center(*b)
    for L, poly in segs:
        for (x1, y1), (x2, y2) in zip(poly, poly[1:]):
            add_track(L, x1, y1, x2, y2, n)
    for (x, y) in vias:
        add_via(x, y, n)
    first, last = path[0], path[-1]
    if (first[1], first[2]) != cell(ax, ay) and first in pad_cells(*a):
        add_track(first[0], ax, ay, first[2] * G, first[1] * G, n)
    if (last[1], last[2]) != cell(bx, by):
        add_track(last[0], last[2] * G, last[1] * G, bx, by, n)
    return tree | set(path) | dst | pad_cells(*a)

for n in ROUTE_ORDER:
    if n in PREROUTED:
        continue
    pins = [p for p in nets[n] if (p[0], p[1]) in PADS]
    tree = set()
    for a, b in mst_pairs(pins):
        tree = route_pair(n, a, b, tree)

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
    for r in range(4, 40):
        for di in range(-r, r + 1):
            for dj in range(-r, r + 1):
                if max(abs(di), abs(dj)) != r:
                    continue
                i, j = ci + di, cj + dj
                if 0 <= i < NY and 0 <= j < NX and via_ok(i, j, gid):
                    path = astar(pad_cells(ref, num), {(0, i, j)}, gid)
                    if path and len(path) < 60:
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

# texto en serigrafia
def silk(textstr, x, y, size=0.8, layer=pcbnew.F_SilkS, rot=0):
    t = pcbnew.PCB_TEXT(board)
    t.SetText(textstr); t.SetPosition(V(x, y)); t.SetLayer(layer)
    t.SetTextSize(pcbnew.VECTOR2I(mm(size), mm(size))); t.SetTextThickness(mm(size * 0.15))
    t.SetTextAngleDegrees(rot)
    if layer == pcbnew.B_SilkS:
        t.SetMirrored(True)
    board.Add(t)
# Cara de las piezas: nombre de cada puerto, letra de cada fila y pines del I2C
B_ = pcbnew.B_SilkS
for k, name in enumerate(["P1", "P2", "P3", "P4", "P5", "I2C"]):
    silk(name, PORT_X[k], 5.3, 1.0)
for row, letter in enumerate("GVS"):
    silk(letter, round((PORT_X[4] + PORT_X[5]) / 2, 2), ROW_G + 2.54 * row, 0.8)
silk("SCL", 53.5, ROW_G + 5.08, 0.8)
silk("SDA", 53.5, ROW_G + 7.62, 0.8)
silk("USB Multitester", 38.0, 2.4, 1.2)
# Cara de abajo: nombre, version y que pata del PIC va a cada puerto
silk("USB Multitester v1.0", 37.0, 2.2, 1.0, B_)
silk("IDEAA Lab", 37.0, 4.2, 0.8, B_)
for k, (pin, func) in enumerate([("RC3", "PWM"), ("RC2", "SDO"), ("RA4", "T1G"), ("RA5", "T1CK"),
                                 ("RC4", "TX"), ("RC0", "RC1")]):
    silk(pin, PORT_X[k], 18.4, 0.8, B_)
    silk(func, PORT_X[k], 19.8, 0.8, B_)

out = os.path.join(PRJDIR, PRJ + ".kicad_pcb")
board.Save(out)
# Rellenar los planos sobre la placa ya guardada: el relleno en memoria puede quedar vacio
board = pcbnew.LoadBoard(out)
board.BuildConnectivity()
ok = pcbnew.ZONE_FILLER(board).Fill(board.Zones())
board.Save(out)
print("guardado", out, "| planos rellenos:", ok)
print("vias GND:", len(gnd_vias), "cosido:", stitch)
print("fallos:", failed if failed else "ninguno")
