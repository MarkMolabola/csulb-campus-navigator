"""
Builds the Campus Navigator data set from two sources:

  * OpenStreetMap (c) OpenStreetMap contributors, ODbL  -> tools/osm_cache/*.json
      - real footways / sidewalks / service roads  (the walking network)
      - building footprints, lawns, parking, fields, water (the map background)
  * The official CSULB campus map (tools/reference/csulb-campus-map.pdf)
      - official building codes + label positions
      - the map image itself, warped so it lines up with real GPS coordinates

Outputs (all in DynamicNetworkProj.Shared/):
  Data/campus.json             nodes (places + sidewalk junctions) + edges (sidewalk segments, each with
                               its real geometry and length in metres)
  Data/campus-map.json         background layers as SVG path data (local metres)
  wwwroot/maps/csulb-official.jpg   the official map, georeferenced

How the network is built
------------------------
1. Walk graph W: every OSM footway/path/steps/service road/street inside campus, split at shared
   coordinates and densified to <= 12 m. Only its largest connected component is kept.
2. Every point of interest (POI) is snapped to its nearest sidewalk vertex and joined to it by a short
   "door" edge.
3. Dead-end stubs that lead to no POI are trimmed, and chains of degree-2 vertices are contracted, so the
   remaining vertices are real intersections (hidden "junction" nodes in the app).
4. Each edge is one physical sidewalk segment between two junctions, with its real geometry and length.
   Closing an edge in the app therefore closes that actual stretch of sidewalk.

Nodes = places (shown) + intersections (hidden). Dijkstra on this graph gives the true shortest walk.

Usage:
  python tools/build_campus_data.py            # use cached OSM data
  python tools/build_campus_data.py --fetch    # refresh OSM data from the Overpass API first
"""
import heapq
import json
import math
import os
import sys
import urllib.parse
import urllib.request
from collections import defaultdict

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, ".."))
CACHE = os.path.join(HERE, "osm_cache")
PDF = os.path.join(HERE, "reference", "csulb-campus-map.pdf")
SHARED = os.path.join(ROOT, "DynamicNetworkProj.Shared")

ORIGIN = (33.7820, -118.1150)            # projection centre (lat, lon)
M_PER_DEG_LAT = 110_574.0
M_PER_DEG_LON = math.cos(math.radians(ORIGIN[0])) * 111_320.0


def xy(lat, lon):
    """Local equirectangular projection in metres (x = east, y = south). Same formula as CampusGraph.cs."""
    return ((lon - ORIGIN[1]) * M_PER_DEG_LON, (ORIGIN[0] - lat) * M_PER_DEG_LAT)


def latlon(x, y):
    return (ORIGIN[0] - y / M_PER_DEG_LAT, ORIGIN[1] + x / M_PER_DEG_LON)


# --------------------------------------------------------------------------------------------- POIs
# Official building index (page 2 of the campus map). code: (name, type)
OFFICIAL = {
    "ANAC": ("Anna W. Ngai Alumni Center", "services"),
    "AS": ("Academic Services", "services"),
    "BAC": ("Barrett Athletic Administration Center", "athletics"),
    "BKS": ("Bookstore", "services"),
    "BH": ("Brotman Hall", "services"),
    "COB": ("College of Business", "academic"),
    "CC": ("Coastal Coffee", "food"),
    "CAFE": ("Cafeteria", "food"),
    "CDC": ("Child Development Center", "services"),
    "CLA": ("College of Liberal Arts Administration", "academic"),
    "CINE": ("Cinematic Arts", "academic"),
    "CPAC": ("Carpenter Performing Arts Center", "landmark"),
    "CPCE": ("College of Professional & Continuing Education", "academic"),
    "DC": ("Dance Center", "academic"),
    "DESN": ("Design", "academic"),
    "ED2": ("Education 2", "academic"),
    "EED": ("Bob and Barbara Ellis Education Building", "academic"),
    "EN2": ("Engineering 2", "academic"),
    "EN3": ("Engineering 3", "academic"),
    "EN4": ("Engineering 4", "academic"),
    "ECS": ("Engineering and Computer Science", "academic"),
    "ET": ("Engineering Technology", "academic"),
    "FO2": ("Faculty Office 2", "academic"),
    "FO3": ("Faculty Office 3", "academic"),
    "FO4": ("Faculty Office 4", "academic"),
    "FO5": ("Faculty Office 5", "academic"),
    "FCS": ("Family and Consumer Sciences", "academic"),
    "FA1": ("Fine Arts 1", "academic"),
    "FA2": ("Fine Arts 2", "academic"),
    "FA3": ("Fine Arts 3", "academic"),
    "FA4": ("Fine Arts 4", "academic"),
    "FND": ("Foundation", "services"),
    "HSCI": ("Hall of Science", "academic"),
    "HHS1": ("Health & Human Services 1", "academic"),
    "HHS2": ("Health & Human Services 2", "academic"),
    "HG": ("Hillside Gateway", "housing"),
    "HC": ("Horn Center", "academic"),
    "HSD": ("Human Services & Design", "academic"),
    "IH": ("International House", "housing"),
    "JG": ("Japanese Garden", "landmark"),
    "KCAM": ("Kleefeld Contemporary Art Museum", "landmark"),
    "KIN": ("Kinesiology", "academic"),
    "LAB": ("Language Arts", "academic"),
    "LH": ("Lecture Halls 150-151", "academic"),
    "LA1": ("Liberal Arts 1", "academic"),
    "LA2": ("Liberal Arts 2", "academic"),
    "LA3": ("Liberal Arts 3", "academic"),
    "LA4": ("Liberal Arts 4", "academic"),
    "LA5": ("Liberal Arts 5", "academic"),
    "LIB": ("University Library", "academic"),
    "LAH": ("Los Alamitos Hall", "housing"),
    "LCH": ("Los Cerritos Hall", "housing"),
    "LPT": ("La Playa Tides", "housing"),
    "LPP": ("La Playa Palms", "housing"),
    "LPS": ("La Playa Shores", "housing"),
    "MHB": ("McIntosh Humanities Building", "academic"),
    "MIC": ("Microbiology", "academic"),
    "MLSC": ("Molecular & Life Sciences Center", "academic"),
    "MMC": ("Multimedia Center", "academic"),
    "NUR": ("Nursing", "academic"),
    "OP": ("The Outpost", "food"),
    "PN": ("Parkside North", "housing"),
    "PH1": ("Peterson Hall 1", "academic"),
    "PSY": ("Psychology", "academic"),
    "PYR": ("Walter Pyramid", "athletics"),
    "PTS": ("Parking & Transportation Services", "services"),
    "SSPA": ("Social Science / Public Affairs", "academic"),
    "SHS": ("Student Health Services", "services"),
    "SRWC": ("Student Recreation & Wellness Center", "athletics"),
    "SSCH": ("Soccer and Softball Clubhouse", "athletics"),
    "SSSC": ("Shakarian Student Success Center", "services"),
    "TA": ("Theatre Arts", "academic"),
    "UMC": ("Bob Cole Conservatory of Music", "academic"),
    "UP": ("University Police", "services"),
    "USU": ("University Student Union", "services"),
    "UT": ("University Theatre", "academic"),
    "VIC": ("Visitor Information Center", "services"),
    "VEC": ("Vivian Engineering Center", "academic"),
}
LABEL_ALIAS = {"SSPA": "SS/PA"}          # how the code is spelled on the map

# Extra POIs located by a word on the official map: id: (name, type, label word, occurrence index)
EXTRA_LABELS = {
    "MAIN": ("Main Entrance (Beach Dr)", "landmark", "MAIN", 0),
    "PSC": ("Parkside College & Dining", "housing", "Parkside", 0),
    "HSC": ("Hillside College & Dining", "housing", "Hillside", 0),
    "TRK": ("Jack Rose Track & Field", "athletics", "Track", 0),
    "BSB": ("Blair Field Baseball", "athletics", "Baseball", 0),
    "GAF": ("George Allen Field", "athletics", "Allen", 0),
}

# POIs taken directly from OpenStreetMap coordinates
OSM_POIS = {
    "PSTR": ("Pyramid Parking Structure", "parking", 33.78582, -118.11572),
    "PVS": ("Palo Verde South Parking Structure", "parking", 33.78612, -118.10943),
    "PVN": ("Palo Verde North Parking Structure", "parking", 33.78740, -118.10936),
    "NUG": ("The Nugget", "food", 33.78034, -118.11431),
    "HUT": ("Beach Hut", "food", 33.77723, -118.11402),
    "LLF": ("Lyman Lough Fountain", "landmark", 33.78243, -118.11476),
    "CT": ("Carillon Tower", "landmark", 33.78033, -118.11310),
}

PARKING_LOTS = ["G1", "G2", "G3", "G4", "G5", "G6", "G7", "G8", "G9", "G10", "G11", "G12", "G13", "G14",
                "E1", "E2", "E3", "E5", "E6", "E7", "E8", "E9", "E10", "E11", "S1", "R1", "R2"]

# Georeferencing control points: label on the official map -> real centroid (OSM)
CONTROL = {
    "LIB": (33.77709, -118.11473), "BH": (33.78266, -118.11525), "CPAC": (33.78820, -118.11253),
    "ECS": (33.78354, -118.11032), "HC": (33.78334, -118.11424), "JG": (33.78520, -118.11983),
    "MHB": (33.77685, -118.11323), "PYR": (33.78743, -118.11441), "LCH": (33.78246, -118.11910),
    "TA": (33.77658, -118.11248), "USU": (33.78128, -118.11350), "SRWC": (33.78514, -118.10910),
    "PSY": (33.77943, -118.11421), "HSCI": (33.77984, -118.11254), "MLSC": (33.78021, -118.11226),
    "MIC": (33.77929, -118.11177), "VEC": (33.78282, -118.11052), "ET": (33.78286, -118.10933),
    "HSD": (33.78271, -118.10955), "SHS": (33.78244, -118.11783), "LAH": (33.78332, -118.11876),
    "DESN": (33.78202, -118.10931), "SS/PA": (33.78201, -118.11059), "UMC": (33.78771, -118.11221),
    "EN2": (33.78319, -118.11074), "EN3": (33.78367, -118.11109), "EN4": (33.78367, -118.11068),
    "FA1": (33.77719, -118.11249), "FA2": (33.77754, -118.11222), "FA3": (33.77791, -118.11225),
    "FA4": (33.77825, -118.11263), "LA1": (33.77766, -118.11472), "LA2": (33.77799, -118.11458),
    "LA3": (33.77829, -118.11447), "LA4": (33.77859, -118.11438), "LA5": (33.77893, -118.11427),
    "AS": (33.77693, -118.11406), "ED2": (33.77575, -118.11433), "EED": (33.77607, -118.11415),
    "BKS": (33.78001, -118.11428), "CPCE": (33.78198, -118.11138), "FCS": (33.78168, -118.11608),
    "ANAC": (33.78175, -118.11689), "PH1": (33.77888, -118.11268), "SSSC": (33.77933, -118.11253),
    "UP": (33.78434, -118.10918), "FO5": (33.77906, -118.11237), "FO3": (33.77913, -118.11372),
    "FO2": (33.77851, -118.11392), "CLA": (33.77777, -118.11417), "LH": (33.77817, -118.11397),
    "DC": (33.78827, -118.11352), "SSCH": (33.78678, -118.11204), "CDC": (33.78823, -118.12049),
    "PN": (33.78818, -118.11953),
    # parking lot centroids
    "G1": (33.78169, -118.11925), "G2": (33.78390, -118.12077), "G3": (33.78293, -118.11731),
    "G4": (33.78432, -118.11836), "G5": (33.78483, -118.11649), "G6": (33.78528, -118.11761),
    "G7": (33.78658, -118.11766), "G8": (33.78737, -118.11766), "G9": (33.78810, -118.11714),
    "G10": (33.78799, -118.12005), "G11": (33.78772, -118.11572), "G12": (33.78774, -118.11064),
    "G13": (33.78748, -118.10900), "G14": (33.78612, -118.10858), "E1": (33.78359, -118.11659),
    "E2": (33.78273, -118.11453), "E5": (33.78452, -118.10898), "E6": (33.78245, -118.10846),
    "E7": (33.77859, -118.11184), "E8": (33.77592, -118.11249), "E9": (33.77641, -118.11469),
    "E10": (33.77957, -118.11490), "E11": (33.78094, -118.11485), "R2": (33.78585, -118.11929),
}

# walkway types -> routing cost multiplier (lower = preferred). Lengths stored in the data are real metres.
WALKABLE = {
    "footway": 1.0, "path": 1.0, "pedestrian": 1.0, "steps": 1.05, "cycleway": 1.05, "living_street": 1.1,
    "service": 1.15, "residential": 1.25, "unclassified": 1.25, "tertiary": 1.6,
    "secondary": 1.8, "secondary_link": 1.8, "primary": 2.2,
}
SNAPPABLE = {"footway", "path", "pedestrian", "steps", "cycleway", "living_street", "service", "residential", "unclassified"}


# ------------------------------------------------------------------------------------------- utils
def overpass(query, path):
    url = "https://maps.mail.ru/osm/tools/overpass/api/interpreter"
    data = urllib.parse.urlencode({"data": query}).encode()
    req = urllib.request.Request(url, data=data, headers={"User-Agent": "campus-navigator-student-project"})
    with urllib.request.urlopen(req, timeout=240) as r, open(path, "wb") as f:
        f.write(r.read())


def fetch():
    bb = "33.7740,-118.1245,33.7895,-118.1070"
    os.makedirs(CACHE, exist_ok=True)
    overpass('[out:json][timeout:90];way["amenity"="university"]["name"~"Long Beach"];out geom tags;',
             os.path.join(CACHE, "boundary.json"))
    overpass(f'[out:json][timeout:120];way["highway"]({bb});out geom tags;', os.path.join(CACHE, "ways.json"))
    overpass(f'[out:json][timeout:120];(way["building"]({bb});relation["building"]({bb});'
             f'way["amenity"="parking"]({bb});way["landuse"]({bb});way["leisure"]({bb});relation["leisure"]({bb});'
             f'way["natural"]({bb});way["amenity"="fountain"]({bb}););out geom tags;', os.path.join(CACHE, "areas.json"))


def load(name):
    with open(os.path.join(CACHE, name), encoding="utf-8") as f:
        return json.load(f)["elements"]


def geom_xy(g):
    return [xy(p["lat"], p["lon"]) for p in g if p]


def point_in_poly(p, poly):
    x, y = p
    inside = False
    for i in range(len(poly)):
        (x1, y1), (x2, y2) = poly[i], poly[(i + 1) % len(poly)]
        if (y1 > y) != (y2 > y) and x < (x2 - x1) * (y - y1) / (y2 - y1) + x1:
            inside = not inside
    return inside


def seg_dist(p, a, b):
    dx, dy = b[0] - a[0], b[1] - a[1]
    L = dx * dx + dy * dy
    t = 0 if L == 0 else max(0, min(1, ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy) / L))
    return math.hypot(p[0] - a[0] - t * dx, p[1] - a[1] - t * dy)


def dist_to_poly(p, poly):
    if point_in_poly(p, poly):
        return 0.0
    return min(seg_dist(p, poly[i], poly[(i + 1) % len(poly)]) for i in range(len(poly)))


def centroid(poly):
    a = cx = cy = 0.0
    for i in range(len(poly)):
        (x1, y1), (x2, y2) = poly[i], poly[(i + 1) % len(poly)]
        c = x1 * y2 - x2 * y1
        a += c; cx += (x1 + x2) * c; cy += (y1 + y2) * c
    if abs(a) < 1e-9:
        return (sum(p[0] for p in poly) / len(poly), sum(p[1] for p in poly) / len(poly))
    return (cx / (3 * a), cy / (3 * a))


def area(poly):
    return abs(sum(poly[i][0] * poly[(i + 1) % len(poly)][1] - poly[(i + 1) % len(poly)][0] * poly[i][1]
                   for i in range(len(poly)))) / 2


def simplify(pts, tol):
    """Douglas-Peucker."""
    if len(pts) < 3:
        return pts
    keep = [False] * len(pts)
    keep[0] = keep[-1] = True
    stack = [(0, len(pts) - 1)]
    while stack:
        i, j = stack.pop()
        best, idx = 0, None
        for k in range(i + 1, j):
            d = seg_dist(pts[k], pts[i], pts[j])
            if d > best:
                best, idx = d, k
        if idx is not None and best > tol:
            keep[idx] = True
            stack += [(i, idx), (idx, j)]
    return [p for p, k in zip(pts, keep) if k]


def path_len(pts):
    return sum(math.dist(pts[i], pts[i + 1]) for i in range(len(pts) - 1))


def f1(v):
    s = f"{v:.1f}"
    return "0" if s in ("0.0", "-0.0") else s.rstrip("0").rstrip(".") if "." in s else s


def svg_d(rings, closed=True, tol=0.4):
    out = []
    for r in rings:
        r = simplify(r, tol)
        if len(r) < (3 if closed else 2):
            continue
        out.append("M" + " ".join(f"{f1(x)},{f1(y)}" for x, y in r) + ("Z" if closed else ""))
    return "".join(out)


def join_rings(ways):
    """Joins OSM multipolygon member ways into closed rings."""
    ways = [w[:] for w in ways if len(w) > 1]
    rings = []
    while ways:
        ring = ways.pop()
        changed = True
        while changed and math.dist(ring[0], ring[-1]) > 0.01:
            changed = False
            for i, w in enumerate(ways):
                if math.dist(ring[-1], w[0]) < 0.01:
                    ring += w[1:]
                elif math.dist(ring[-1], w[-1]) < 0.01:
                    ring += w[::-1][1:]
                elif math.dist(ring[0], w[-1]) < 0.01:
                    ring = w[:-1] + ring
                elif math.dist(ring[0], w[0]) < 0.01:
                    ring = w[::-1][:-1] + ring
                else:
                    continue
                ways.pop(i)
                changed = True
                break
        rings.append(ring)
    return rings


def element_rings(e):
    """Outer rings of a way or multipolygon relation, in local metres."""
    if e["type"] == "way":
        return [geom_xy(e.get("geometry", []))]
    outer = [geom_xy(m.get("geometry", [])) for m in e.get("members", []) if m.get("role") in ("outer", "")]
    return join_rings(outer)


# ------------------------------------------------------------------------------- official map
def official_labels():
    import pymupdf
    page = pymupdf.open(PDF)[0]
    labels = defaultdict(list)
    for w in page.get_text("words"):
        labels[w[4]].append(((w[0] + w[2]) / 2, (w[1] + w[3]) / 2))
    return labels


def fit_warp(labels):
    """Smoothed thin-plate spline between official-map points (PDF pt) and real positions (metres), both ways."""
    from scipy.interpolate import RBFInterpolator
    src, dst = [], []
    for code, (lat, lon) in CONTROL.items():
        if code in labels:
            src.append(labels[code][0]); dst.append(xy(lat, lon))
    src, dst = np.array(src), np.array(dst)
    # drop gross outliers against an affine fit first
    A = np.c_[src, np.ones(len(src))]
    coef, *_ = np.linalg.lstsq(A, dst, rcond=None)
    res = np.hypot(*(A @ coef - dst).T)
    ok = res < max(45, 3 * np.median(res))
    src, dst = src[ok], dst[ok]
    pdf_to_m = RBFInterpolator(src, dst, kernel="thin_plate_spline", smoothing=5000.0, degree=1)
    m_to_pdf = RBFInterpolator(dst, src, kernel="thin_plate_spline", smoothing=700.0, degree=1)   # same stiffness in PDF units (1 pt ~ 2.74 m)
    res2 = np.hypot(*(pdf_to_m(src) - dst).T)
    print(f"  georeference: {ok.sum()} control points, affine median err {np.median(res):.1f} m, "
          f"warped median err {np.median(res2):.1f} m, max {res2.max():.1f} m")
    return pdf_to_m, m_to_pdf


def render_official(m_to_pdf, bounds, out_path, m_per_px=0.6, zoom=5.0):
    import pymupdf
    from PIL import Image
    from scipy.ndimage import map_coordinates, zoom as ndzoom
    page = pymupdf.open(PDF)[0]
    pix = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
    src = np.frombuffer(pix.samples, dtype=np.uint8).reshape(pix.height, pix.width, pix.n)[:, :, :3]

    minx, miny, maxx, maxy = bounds
    W, H = int((maxx - minx) / m_per_px), int((maxy - miny) / m_per_px)
    step = 8
    gx = np.linspace(minx, maxx, W // step + 1)
    gy = np.linspace(miny, maxy, H // step + 1)
    GX, GY = np.meshgrid(gx, gy)
    pts = m_to_pdf(np.c_[GX.ravel(), GY.ravel()]).reshape(GY.shape + (2,))
    px = ndzoom(pts[:, :, 0], (H / pts.shape[0], W / pts.shape[1]), order=1) * zoom
    py = ndzoom(pts[:, :, 1], (H / pts.shape[0], W / pts.shape[1]), order=1) * zoom
    out = np.empty((px.shape[0], px.shape[1], 3), dtype=np.uint8)
    for c in range(3):
        out[:, :, c] = map_coordinates(src[:, :, c], [py, px], order=1, mode="constant", cval=255)
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    Image.fromarray(out).save(out_path, quality=80, optimize=True, progressive=True)
    print(f"  official map: {out.shape[1]}x{out.shape[0]} px -> {os.path.relpath(out_path, ROOT)} "
          f"({os.path.getsize(out_path) // 1024} KB)")


# ---------------------------------------------------------------------------------- walk graph
class WalkGraph:
    def __init__(self):
        self.pos = []          # vertex -> (x, y)
        self.index = {}        # rounded coord -> vertex
        self.adj = defaultdict(list)   # v -> [(u, length, cost)]
        self.kind = {}         # v -> set of highway kinds touching it
        self.ekind = {}        # (min v, max v) -> highway kind

    def vertex(self, p):
        key = (round(p[0], 2), round(p[1], 2))
        v = self.index.get(key)
        if v is None:
            v = self.index[key] = len(self.pos)
            self.pos.append(p)
            self.kind[v] = set()
        return v

    def add(self, a, b, mult, kind):
        L = math.dist(self.pos[a], self.pos[b])
        if a == b or L < 1e-6:
            return
        self.adj[a].append((b, L, L * mult))
        self.adj[b].append((a, L, L * mult))
        self.kind[a].add(kind); self.kind[b].add(kind)
        self.ekind[(min(a, b), max(a, b))] = kind


def build_walk_graph(ways, boundary):
    g = WalkGraph()
    for e in ways:
        t = e["tags"]
        kind = t.get("highway")
        if kind not in WALKABLE:
            continue
        if t.get("foot") == "no" or (t.get("access") in ("private", "no") and t.get("foot") not in ("yes", "designated")):
            continue
        pts = geom_xy(e.get("geometry", []))
        if not pts or min(dist_to_poly(p, boundary) for p in pts[:: max(1, len(pts) // 4)] + [pts[-1]]) > 40:
            continue
        mult = WALKABLE[kind]
        prev = g.vertex(pts[0])
        for a, b in zip(pts, pts[1:]):
            n = max(1, math.ceil(math.dist(a, b) / 12))
            for k in range(1, n + 1):
                p = (a[0] + (b[0] - a[0]) * k / n, a[1] + (b[1] - a[1]) * k / n)
                v = g.vertex(p)
                g.add(prev, v, mult, kind)
                prev = v
    # keep the largest connected component
    comp, best = {}, None
    for s in range(len(g.pos)):
        if s in comp:
            continue
        stack, members = [s], [s]
        comp[s] = s
        while stack:
            u = stack.pop()
            for v, _, _ in g.adj[u]:
                if v not in comp:
                    comp[v] = s; stack.append(v); members.append(v)
        if best is None or len(members) > len(best):
            best = members
    g.main = set(best)
    print(f"  walk graph: {len(g.pos)} vertices, largest component {len(g.main)}")
    return g


def build_network(g, pois):
    """
    Turns the dense walkway graph into the app's network:
      * every POI is a node, joined to its nearest sidewalk by a short "door" edge
      * every sidewalk intersection is a (hidden) junction node
      * every sidewalk segment between two junctions is one edge carrying its real geometry
    Dead-end stubs that lead nowhere useful are trimmed.
    """
    # 1. snap each POI to its nearest walkway vertex (prefer footways/service lanes over big roads)
    cand = [v for v in g.main if g.kind[v] & SNAPPABLE]
    cpos = np.array([g.pos[v] for v in cand])
    snap = {}
    for pid, p in pois.items():
        d = np.hypot(cpos[:, 0] - p[0], cpos[:, 1] - p[1])
        snap[pid] = cand[int(np.argmin(d))]
        if d.min() > 80:
            print(f"  ! {pid} is {d.min():.0f} m from the nearest walkway")
    anchors = set(snap.values())

    # 2. trim dead-end stubs that don't lead to a POI
    alive = set(g.main)
    deg = {v: sum(1 for u, _, _ in g.adj[v] if u in alive) for v in alive}
    stack = [v for v in alive if deg[v] <= 1 and v not in anchors]
    while stack:
        v = stack.pop()
        if v not in alive or v in anchors or deg[v] > 1:
            continue
        alive.discard(v)
        for u, _, _ in g.adj[v]:
            if u in alive:
                deg[u] -= 1
                if deg[u] <= 1 and u not in anchors:
                    stack.append(u)

    def nbrs(v):
        return [u for u, _, _ in g.adj[v] if u in alive]

    junction = {v for v in alive if deg[v] != 2} | anchors

    # 3. trace chains of degree-2 vertices between junctions
    chains, used = [], set()
    for j in junction:
        for n in nbrs(j):
            if (j, n) in used:
                continue
            chain, prev, cur = [j], j, n
            used.add((j, n)); used.add((n, j))
            while cur not in junction:
                chain.append(cur)
                nxt = [u for u in nbrs(cur) if u != prev]
                if not nxt:
                    break
                prev, cur = cur, nxt[0]
                used.add((prev, cur)); used.add((cur, prev))
            chain.append(cur)
            chains.append(chain)

    # 4. no self-loops / parallel edges: split such chains at their middle vertex
    seen, final = set(), []
    work = chains[:]
    while work:
        c = work.pop()
        a, b = c[0], c[-1]
        key = (min(a, b), max(a, b))
        if (a == b or key in seen) and len(c) > 2:
            mid = len(c) // 2
            junction.add(c[mid])
            work += [c[:mid + 1], c[mid:]]
            continue
        if a == b or key in seen:
            continue            # duplicate straight 2-vertex segment: drop it
        seen.add(key)
        final.append(c)

    ends = {c[0] for c in final} | {c[-1] for c in final} | anchors
    ids = {v: f"j{i}" for i, v in enumerate(sorted(ends))}
    segments = []
    for c in final:
        pts = simplify([g.pos[v] for v in c], 0.8)
        kinds = [g.ekind.get((min(c[i], c[i + 1]), max(c[i], c[i + 1]))) for i in range(len(c) - 1)]
        kinds = [k for k in kinds if k]
        kind = max(set(kinds), key=kinds.count) if kinds else "footway"
        segments.append({"from": ids[c[0]], "to": ids[c[-1]], "pts": pts, "len": path_len(pts), "kind": kind})
    for pid, v in snap.items():
        pts = [pois[pid], g.pos[v]]
        segments.append({"from": pid, "to": ids[v], "pts": pts, "len": max(0.5, path_len(pts)), "kind": "door"})
    junctions = {ids[v]: g.pos[v] for v in ids}
    print(f"  network: {len(pois)} places + {len(junctions)} junctions, {len(segments)} sidewalk segments "
          f"({len(g.main) - len(alive)} stub vertices trimmed)")
    return junctions, segments


# ------------------------------------------------------------------------------------- layers
def build_layers(areas, ways, boundary):
    keep = lambda poly: poly and len(poly) > 2 and dist_to_poly(centroid(poly), boundary) < 25
    L = defaultdict(list)
    for e in areas:
        t = e.get("tags", {})
        for ring in element_rings(e):
            if not keep(ring):
                continue
            if "building" in t:
                if t.get("building") in ("roof", "bridge"):
                    L["roofs"].append(ring)
                else:
                    L["buildings"].append(ring)
            elif t.get("amenity") == "parking":
                L["parking"].append(ring)
            elif t.get("leisure") in ("swimming_pool",) or t.get("natural") == "water" or t.get("amenity") == "fountain":
                L["water"].append(ring)
            elif t.get("leisure") == "track":
                L["track"].append(ring)
            elif t.get("leisure") in ("pitch", "stadium"):
                L["pitch"].append(ring)
            elif t.get("landuse") in ("forest",) or t.get("natural") in ("wood", "scrub"):
                L["wood"].append(ring)
            elif t.get("landuse") in ("grass", "meadow", "recreation_ground") or t.get("leisure") in ("park", "garden", "playground"):
                L["grass"].append(ring)
    # large shapes first so small ones draw on top
    for k in L:
        L[k].sort(key=area, reverse=True)
    lines = defaultdict(list)
    for e in ways:
        kind = e["tags"].get("highway")
        pts = geom_xy(e.get("geometry", []))
        if len(pts) < 2:
            continue
        if kind in ("footway", "path", "pedestrian", "steps", "cycleway", "living_street"):
            lines["footways"].append(pts)
        elif kind in ("service",):
            lines["service"].append(pts)
        elif kind in ("residential", "unclassified", "tertiary", "secondary", "secondary_link", "primary", "trunk", "trunk_link"):
            lines["roads"].append(pts)
    out = {k: svg_d(v, True) for k, v in L.items()}
    out.update({k: svg_d(v, False, 0.6) for k, v in lines.items()})
    out["boundary"] = svg_d([boundary], True, 0.3)
    return out


# --------------------------------------------------------------------------------------- main
def main():
    if "--fetch" in sys.argv:
        print("fetching OSM data ...")
        fetch()

    boundary = geom_xy(load("boundary.json")[0]["geometry"])
    ways, areas = load("ways.json"), load("areas.json")

    print("official map ...")
    labels = official_labels()
    pdf_to_m, m_to_pdf = fit_warp(labels)
    warp = lambda p: tuple(pdf_to_m(np.array([p]))[0])

    # building polygons for snapping label positions onto real footprints
    bpolys = [r for e in areas if "building" in e.get("tags", {}) and e["tags"].get("building") not in ("roof", "bridge")
              for r in element_rings(e) if len(r) > 2]

    def on_building(p, max_d=18):
        best = None
        for poly in bpolys:
            if point_in_poly(p, poly):
                return centroid(poly)
            d = dist_to_poly(p, poly)
            if d < max_d and (best is None or d < best[0]):
                best = (d, poly)
        return centroid(best[1]) if best else p

    nodes, pois = [], {}

    def add(pid, name, typ, p):
        pois[pid] = p
        lat, lon = latlon(*p)
        nodes.append({"id": pid, "name": name, "type": typ, "lat": round(lat, 6), "lon": round(lon, 6)})

    for code, (name, typ) in OFFICIAL.items():
        word = LABEL_ALIAS.get(code, code)
        if word not in labels:
            print(f"  ! label {word} not found on the map"); continue
        p = warp(labels[word][0])
        add(code, name, typ, on_building(p) if typ not in ("landmark",) or code in ("CPAC", "KCAM") else p)
    for pid, (name, typ, word, idx) in EXTRA_LABELS.items():
        add(pid, name, typ, warp(labels[word][idx]))
    for pid, (name, typ, lat, lon) in OSM_POIS.items():
        add(pid, name, typ, xy(lat, lon))
    for lot in PARKING_LOTS:
        if lot in labels:
            p = xy(*CONTROL[lot]) if lot in CONTROL else warp(labels[lot][0])
            add(lot, f"Parking Lot {lot}", "parking", p)
    print(f"  {len(nodes)} points of interest")

    print("walking network ...")
    g = build_walk_graph(ways, boundary)
    junctions, segments = build_network(g, pois)

    # connectivity check: every place must be reachable from every other
    adj = defaultdict(set)
    for e in segments:
        adj[e["from"]].add(e["to"]); adj[e["to"]].add(e["from"])
    seen, stack = {nodes[0]["id"]}, [nodes[0]["id"]]
    while stack:
        for v in adj[stack.pop()]:
            if v not in seen:
                seen.add(v); stack.append(v)
    missing = set(pois) - seen
    if missing:
        raise SystemExit(f"graph is disconnected: {sorted(missing)}")
    lens = sorted(e["len"] for e in segments)
    print(f"  segment length min/median/max = {lens[0]:.1f}/{lens[len(lens)//2]:.0f}/{lens[-1]:.0f} m")

    for jid, p in junctions.items():
        lat, lon = latlon(*p)
        nodes.append({"id": jid, "type": "junction", "lat": round(lat, 6), "lon": round(lon, 6)})

    campus = {
        "name": "California State University, Long Beach",
        "source": "Places: official CSULB campus map (rev. 8.18.26) + OpenStreetMap. Walkways: OpenStreetMap "
                  "(c) OpenStreetMap contributors, ODbL. Generated by tools/build_campus_data.py.",
        "origin": {"lat": ORIGIN[0], "lon": ORIGIN[1]},
        "walkingSpeedMetersPerMinute": 80,
        "nodes": nodes,
        "edges": [{"from": e["from"], "to": e["to"], "kind": e["kind"], "distance": round(e["len"], 1),
                   "path": [[round(v, 6) for v in latlon(*p)] for p in e["pts"]]}
                  for e in segments],
    }
    with open(os.path.join(SHARED, "Data", "campus.json"), "w", encoding="utf-8") as f:
        json.dump(campus, f, separators=(",", ":"))

    print("map layers ...")
    bx = [p[0] for p in boundary]; by = [p[1] for p in boundary]
    margin = 70
    bounds = (min(bx) - margin, min(by) - margin, max(bx) + margin, max(by) + margin)
    layers = build_layers(areas, ways, boundary)
    render_official(m_to_pdf, bounds, os.path.join(SHARED, "wwwroot", "maps", "csulb-official.jpg"))
    mapdata = {
        "origin": {"lat": ORIGIN[0], "lon": ORIGIN[1]},
        "bounds": {"minX": round(bounds[0], 1), "minY": round(bounds[1], 1), "maxX": round(bounds[2], 1), "maxY": round(bounds[3], 1)},
        "layers": layers,
        "official": {"href": "_content/DynamicNetworkProj.Shared/maps/csulb-official.jpg",
                     "x": round(bounds[0], 1), "y": round(bounds[1], 1),
                     "width": round(bounds[2] - bounds[0], 1), "height": round(bounds[3] - bounds[1], 1)},
    }
    with open(os.path.join(SHARED, "Data", "campus-map.json"), "w", encoding="utf-8") as f:
        json.dump(mapdata, f, separators=(",", ":"))
    sizes = {k: len(v) // 1024 for k, v in layers.items()}
    print(f"  layers (KB): {sizes}")
    print("done.")


if __name__ == "__main__":
    main()
