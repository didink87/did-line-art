"""Photo without a background (transparent PNG/WebP) -> vector line art as SVG + DXF.

python photo2vector.py photo.png|folder ... [-o folder] [--style outline|simple|detail|faces] [--text] [--vram 2]
"""
import argparse
import re
import subprocess
import tempfile
import threading
from itertools import count
from pathlib import Path

import cv2
import ezdxf
import numpy as np
from scipy.ndimage import maximum, mean
from scipy.spatial import cKDTree
from skimage.filters import apply_hysteresis_threshold
from skimage.morphology import remove_small_objects, skeletonize
from skimage.segmentation import watershed

from edit_dxf import add_spline

ROOT = Path(__file__).parent
MODELS = ROOT / "models"
CANVAS = 1600  # longest side of the working canvas (px)
# AI styles: longest side of the FLUX image (px); widths of outline, inner lines, folds (canvas px)
AI_STYLES = {
    "simple": (1280, (4.6, 2.6, 2.2)),
    "detail": (1536, (3.8, 2.1, 2.1)),
    "faces": (1536, (3.8, 2.1, 2.1)),
}
MIN_MATCH = .85  # share of the photo's outline that must have a line in the FLUX image, else another seed is tried
OUTLINE_WIDTHS = (6, 0, 0)
GPU = threading.Lock()  # there is VRAM for one FLUX process only
STOPPING = threading.Event()
RUNNING = []
OWNERS = {}  # SVG path -> photo that uses it


def load(path):
    im = cv2.imdecode(np.fromfile(str(path), np.uint8), cv2.IMREAD_UNCHANGED)
    if im is None:
        raise ValueError("This file is not a readable image")
    if im.ndim != 3 or im.shape[2] != 4 or im[..., 3].min() > 250:
        raise ValueError("The background is not transparent. Remove it first, then save as PNG")
    if im.dtype == np.uint16:
        im = (im // 257).astype(np.uint8)
    ys, xs = np.where(im[..., 3] > 127)
    if not len(ys):
        raise ValueError("The whole image is transparent, there is no subject")
    im = im[ys.min():ys.max() + 1, xs.min():xs.max() + 1]
    s = CANVAS / max(im.shape[:2])
    a = im[..., 3:].astype(np.float32) / 255
    rgb = im[..., :3] * a + 255 * (1 - a)
    method = cv2.INTER_AREA if s < 1 else cv2.INTER_CUBIC
    size = (round(im.shape[1] * s), round(im.shape[0] * s))
    rgb = cv2.resize(rgb, size, interpolation=method)
    a = cv2.resize(a, size, interpolation=method)
    p = 32
    rgb = cv2.copyMakeBorder(rgb, p, p, p, p, cv2.BORDER_CONSTANT, value=(255, 255, 255))
    a = cv2.copyMakeBorder(a, p, p, p, p, cv2.BORDER_CONSTANT, value=0)
    return np.clip(rgb, 0, 255).astype(np.uint8), a


def silent(fraction, stage):
    pass


def follow(p, report):
    """Turn the sd-cli log into progress 0..1. Returns the last error message."""
    step, error, line = 0, "", b""
    while chunk := p.stdout.read1(4096):
        *complete, line = re.split(rb"[\r\n]", line + chunk)
        for b in complete:
            if m := re.search(rb"flux executing segment (\d+)/(\d+)", b):
                k, n = map(int, m.groups())
                step += k == 1
                report(.08 + .84 * (step - 1 + k / n) / 4, "Redrawing")
            elif b.startswith(b"[E]"):
                error = b[4:300].decode("utf8", "replace")
    return error


def redraw(bgr, style="detail", seed=1, vram=2.0, report=silent):
    """FLUX redraws the photo as line art. Returns an ink map 0..1 at photo size."""
    exe, dit, vae = MODELS / "sd/sd-cli.exe", MODELS / "flux-2-klein-4b-Q4_0.gguf", MODELS / "full_encoder_small_decoder.safetensors"
    if not (exe.exists() and dit.exists() and vae.exists()):
        raise RuntimeError("The AI model is not installed. Run the installer again, or use Outline")
    h, w = bgr.shape[:2]
    area = max(500_000 * vram - 180_000, 65_536)  # px that fit the VRAM budget, measured from 1 to 2 GB
    s = min(AI_STYLES[style][0] / max(h, w), (area / (h * w)) ** .5)
    W, H = int(w * s / 16) * 16, int(h * s / 16) * 16
    with tempfile.TemporaryDirectory() as d:
        source, target = Path(d, "photo.png"), Path(d, "lines.png")
        small = cv2.resize(bgr, (W, H), interpolation=cv2.INTER_AREA)
        source.write_bytes(cv2.imencode(".png", small)[1].tobytes())
        args = {"model_path": dit, "vae_path": vae, "emb_path": ROOT / f"styles/{style}.npy",
                "target": target, "width": W, "height": H, "seed": seed}
        command = [str(exe), "-M", "dgl", "--script", str(ROOT / "line_art.dgl"),
                   "--dgl-input", f"photo=@{source}", "--max-vram", str(vram), "--log-level", "debug",
                   *(x for k, v in args.items() for x in ("--dgl-arg", f"{k}={v}"))]
        with GPU:
            if STOPPING.is_set():
                raise RuntimeError("Stopped")
            with subprocess.Popen(command, cwd=d, stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as p:
                RUNNING[:] = [p]
                report(.02, "Redrawing")
                error = follow(p, report)
        if p.returncode or not target.exists():
            raise RuntimeError("FLUX failed: " + (error or f"exit code {p.returncode}"))
        g = cv2.imdecode(np.fromfile(str(target), np.uint8), cv2.IMREAD_GRAYSCALE)
    return np.clip(1 - cv2.resize(g, (w, h), interpolation=cv2.INTER_CUBIC).astype(np.float32) / 255, 0, 1)


def stop():
    """Kill FLUX and block the next run. Returns once the GPU is really free."""
    STOPPING.set()
    while not GPU.acquire(timeout=.05):
        for p in RUNNING:
            p.kill()


def walk(sk):
    """Skeleton pixels -> polylines between junctions."""
    pixels = {(int(x), int(y)) for y, x in np.argwhere(sk)}

    def neighbours(p):
        x, y = p
        straight = [q for q in ((x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1)) if q in pixels]
        found = list(straight)
        for dx, dy in ((1, 1), (1, -1), (-1, 1), (-1, -1)):
            q = (x + dx, y + dy)
            if q in pixels and (x + dx, y) not in pixels and (x, y + dy) not in pixels:
                found.append(q)
        return found

    nb = {p: neighbours(p) for p in pixels}
    nodes = [p for p in pixels if len(nb[p]) != 2]
    used, lines = set(), []

    def go(a, b):
        path = [a, b]
        used.update({(a, b), (b, a)})
        while len(nb[path[-1]]) == 2:
            q = next(n for n in nb[path[-1]] if n != path[-2])
            if (path[-1], q) in used:
                break
            used.update({(path[-1], q), (q, path[-1])})
            path.append(q)
        return path

    for a in nodes:
        for b in nb[a]:
            if (a, b) not in used:
                lines.append(go(a, b))
    for a in pixels:  # closed loops without a junction
        if len(nb[a]) == 2 and (a, nb[a][0]) not in used and (a, nb[a][1]) not in used:
            lines.append(go(a, nb[a][0]))
    return [np.array(g, float) for g in lines]


def length(p):
    return np.linalg.norm(np.diff(p, axis=0), axis=1).sum()


def heading(p, k=12):
    v = p[0] - p[min(k, len(p) - 1)]
    return v / (np.linalg.norm(v) + 1e-9)


def join(lines, gap=7, angle=35):
    """Merge ends that are close together and point the same way into one stroke."""
    lines = [g for g in lines if len(g) > 1]
    limit = -np.cos(np.radians(angle))
    while True:
        if len(lines) < 2:
            return lines
        ends = np.array([e for g in lines for e in (g[0], g[-1])])
        dirs = np.array([v for g in lines for v in (heading(g), heading(g[::-1]))])
        i, j = cKDTree(ends).query_pairs(gap, output_type="ndarray").T
        d, c = np.linalg.norm(ends[i] - ends[j], axis=1), (dirs[i] * dirs[j]).sum(1)
        ok = (c < limit) & (i // 2 != j // 2)
        pairs = sorted(zip((c + d / 50)[ok], i[ok], j[ok]))
        if not pairs:
            return lines
        taken, merged = set(), []
        for _, i, j in pairs:
            a, b = i // 2, j // 2
            if a in taken or b in taken:
                continue
            taken |= {a, b}
            A = lines[a] if i % 2 else lines[a][::-1]
            B = lines[b] if j % 2 == 0 else lines[b][::-1]
            merged.append(np.vstack([A, B]))
        lines = [g for k, g in enumerate(lines) if k not in taken] + merged


def smooth(p, sigma, closed=False):
    if len(p) < 5:
        return p
    r = int(3 * sigma)
    k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * sigma ** 2))
    k /= k.sum()
    if closed:
        q = np.pad(p, ((r, r), (0, 0)), mode="wrap")
    else:  # point reflection keeps the ends from shrinking
        r = min(r, len(p) - 1)
        k = k[len(k) // 2 - r:len(k) // 2 + r + 1]
        k /= k.sum()
        q = np.vstack([2 * p[0] - p[r:0:-1], p, 2 * p[-1] - p[-2:-r - 2:-1]])
    return np.stack([np.convolve(q[:, i], k, "valid") for i in (0, 1)], 1)


def bezier(c, t):
    t = np.asarray(t)[:, None]
    return (1 - t) ** 3 * c[0] + 3 * (1 - t) ** 2 * t * c[1] + 3 * (1 - t) * t ** 2 * c[2] + t ** 3 * c[3]


def unit(v):
    return v / (np.linalg.norm(v) + 1e-9)


def fit(p, tol, t1=None, t2=None):
    """Schneider's algorithm: polyline -> cubic Beziers within tol."""
    n = len(p)
    k = min(5, n - 1)
    t1 = unit(p[k] - p[0]) if t1 is None else t1
    t2 = unit(p[-1 - k] - p[-1]) if t2 is None else t2
    L = np.linalg.norm(p[-1] - p[0])
    if n < 4:
        return [np.array([p[0], p[0] + t1 * L / 3, p[-1] + t2 * L / 3, p[-1]])]
    u = np.r_[0, np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]
    u /= u[-1] + 1e-9
    for _ in range(5):
        b0, b1, b2, b3 = (1 - u) ** 3, 3 * u * (1 - u) ** 2, 3 * u ** 2 * (1 - u), u ** 3
        A1, A2 = b1[:, None] * t1, b2[:, None] * t2
        rest = p - (b0 + b1)[:, None] * p[0] - (b2 + b3)[:, None] * p[-1]
        M = np.array([[(A1 * A1).sum(), (A1 * A2).sum()], [(A1 * A2).sum(), (A2 * A2).sum()]])
        x1, x2 = (A1 * rest).sum(), (A2 * rest).sum()
        det = M[0, 0] * M[1, 1] - M[0, 1] ** 2
        a = (0, 0)
        if det > 1e-9 * M[0, 0] * M[1, 1]:
            a = ((x1 * M[1, 1] - x2 * M[0, 1]) / det, (x2 * M[0, 0] - x1 * M[0, 1]) / det)
        if min(a) < 1e-3 * L or max(a) > 3 * L:
            a = (L / 3, L / 3)
        c = np.array([p[0], p[0] + t1 * a[0], p[-1] + t2 * a[1], p[-1]])
        q = bezier(c, u)
        e = np.linalg.norm(q - p, axis=1)
        if e.max() < tol:
            return [c]
        d1 = 3 * ((1 - u) ** 2)[:, None] * (c[1] - c[0]) + 6 * ((1 - u) * u)[:, None] * (c[2] - c[1]) + 3 * (u ** 2)[:, None] * (c[3] - c[2])
        u = np.clip(u - ((q - p) * d1).sum(1) / ((d1 * d1).sum(1) + 1e-9), 0, 1)
        u = np.maximum.accumulate(u)
    m = int(np.clip(e.argmax(), 2, n - 3)) if n > 5 else n // 2
    k = min(5, m, n - 1 - m)
    tm = unit(p[m - k] - p[m + k])
    return fit(p[:m + 1], tol, t1, tm) + fit(p[m:], tol, -tm, t2)


def corners(p, k=9, limit=55):
    """Indices of sharp turns on a closed contour, so corners are not rounded off."""
    n = len(p)
    v1, v2 = p - np.roll(p, k, 0), np.roll(p, -k, 0) - p
    cos = (v1 * v2).sum(1) / (np.linalg.norm(v1, axis=1) * np.linalg.norm(v2, axis=1) + 1e-9)
    turn = np.degrees(np.arccos(np.clip(cos, -1, 1)))
    out = []
    for i in np.argsort(-turn):
        if turn[i] < limit:
            break
        if all(min(abs(i - j), n - abs(i - j)) > k for j in out):
            out.append(int(i))
    return sorted(out)


def split_open(p, k=8, limit=50):
    """Cut an open stroke at its sharp turns."""
    if len(p) < 3 * k:
        return [p]
    v1, v2 = p[k:-k] - p[:-2 * k], p[2 * k:] - p[k:-k]
    cos = (v1 * v2).sum(1) / (np.linalg.norm(v1, axis=1) * np.linalg.norm(v2, axis=1) + 1e-9)
    turn = np.degrees(np.arccos(np.clip(cos, -1, 1)))
    cuts = []
    for i in np.argsort(-turn):
        if turn[i] < limit:
            break
        if all(abs(i - j) > k for j in cuts):
            cuts.append(int(i))
    b = [0] + [i + k for i in sorted(cuts)] + [len(p) - 1]
    return [p[i:j + 1] for i, j in zip(b, b[1:])]


def fit_closed(p, tol):
    s = corners(p) or [0]
    p = np.roll(p, -s[0], 0)
    s = [i - s[0] for i in s] + [len(p)]
    p = np.vstack([p, p[:1]])
    return [c for a, b in zip(s, s[1:]) if b - a > 1 for c in fit(p[a:b + 1], tol)]


def fit_loop(p, tol):
    """Small closed stroke (button, eyelet) without a corner where it closes."""
    p = smooth(p[:-1], min(3, len(p) / 16), True)
    p = np.vstack([p, p[:1]])
    t = unit(p[1] - p[-2])
    return fit(p, tol, t, -t)


def snap(p, tree, reach):
    """Extend stroke ends to the nearest outline point."""
    for end in (0, -1):
        d, k = tree.query(p[end])
        if d < reach:
            q = tree.data[k]
            p = np.vstack([q, p]) if end == 0 else np.vstack([p, q])
    return p


def areas(labels, n, values, where=None):
    """Mean of values per label; labels without a pixel in where get nan."""
    with np.errstate(invalid="ignore"):
        return mean(values, labels if where is None else np.where(where, labels, -1), range(n))


def repair(ink, a):
    """Subject mask from the photo's alpha, corrected with the drawing, and the area enclosed by ink.

    Background removers often leave holes and half transparent patches inside the subject, and keep floor shadows.
    """
    def grow(m, k):
        return cv2.dilate(m.astype(np.uint8), np.ones((k, k), np.uint8))

    solid = a > .5
    line = grow(ink > .25, 5)
    free = line == 0
    n, lab, stats, _ = cv2.connectedComponentsWithStats(1 - line, connectivity=4)
    lab[~free] = 0
    outside = np.zeros(n, bool)
    outside[np.r_[0, lab[0], lab[-1], lab[:, 0], lab[:, -1]]] = True
    enclosed = ~outside[lab] & free

    # A real gap has the subject behind its ink. Without it, the remover erased a pale surface.
    thick = cv2.morphologyEx(solid.astype(np.uint8), cv2.MORPH_OPEN, np.ones((11, 11), np.uint8))
    held = np.nan_to_num(areas(lab, n, grow(thick, 33), (grow(line, 3) > 0) & free), nan=1)
    full = ~outside & ((areas(lab, n, a) > .25) | ((held < .6) & (stats[:, cv2.CC_STAT_AREA] > 400)))
    _, near = cv2.distanceTransformWithLabels(line, cv2.DIST_L2, 5, labelType=cv2.DIST_LABEL_PIXEL)
    cell = np.zeros(near.max() + 1, int)
    cell[near[free]] = lab[free]
    mask = np.where(enclosed, full[lab], solid | (~free & full[cell[near]]))

    # Small parts in the open whose edge has no ink are shadows or leftovers of the background.
    piece = (mask & free & ~enclosed).astype(np.uint8)
    k, parts, stats, _ = cv2.connectedComponentsWithStats(piece, connectivity=4)
    edge = (piece > 0) & (cv2.erode(piece, np.ones((3, 3), np.uint8)) == 0)
    bare = np.nan_to_num(areas(parts, k, grow(~mask & free, 3), edge))
    drop = (bare > .3) & (stats[:, cv2.CC_STAT_AREA] < .05 * mask.sum())
    drop[0] = False
    return mask & ~drop[parts], enclosed


def find_text(bgr):
    """Quads around lines of text, as corner points in reading order. FLUX redraws letters as nonsense, so they are handled apart."""
    net = cv2.dnn.TextDetectionModel_DB(cv2.dnn.readNet(str(ROOT / "text_detection.onnx")))
    net.setBinaryThreshold(.3).setPolygonThreshold(.6).setMaxCandidates(500).setUnclipRatio(1.6)
    h, w = bgr.shape[:2]
    net.setInputParams(scale=1 / 255 / .226, size=(-(-w // 32) * 32, -(-h // 32) * 32), mean=(123.675, 116.28, 103.53))
    quads, scores = net.detect(bgr)
    return [np.float32(q)[[1, 2, 3, 0]] for q, score in zip(quads, scores) if score > .9]


def trace_text(bgr, quad):
    """Letters of one line of text, traced from the photo: closed curves, a letter with its holes together."""
    w = np.linalg.norm(quad[1] - quad[0])
    h = np.linalg.norm(quad[3] - quad[0])
    if h < 14:  # too small to stay readable
        return []
    k = 128 / h
    W, H = round(w * k), 128
    flat = cv2.getPerspectiveTransform(quad, np.float32([[0, 0], [W, 0], [W, H], [0, H]]))
    lab = cv2.cvtColor(cv2.warpPerspective(bgr, flat, (W, H), flags=cv2.INTER_CUBIC, borderMode=cv2.BORDER_REPLICATE), cv2.COLOR_BGR2LAB)
    lab = cv2.GaussianBlur(lab, (0, 0), 1.5).reshape(-1, 3).astype(np.float32)
    cv2.setRNGSeed(1)
    _, group, _ = cv2.kmeans(lab, 2, None, (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 30, .5), 3, cv2.KMEANS_PP_CENTERS)
    group = group.reshape(H, W)
    paper = np.r_[group[:4].ravel(), group[-4:].ravel(), group[:, :4].ravel(), group[:, -4:].ravel()].mean() > .5
    letters = (group != paper).astype(np.uint8)
    n, parts, stats, _ = cv2.connectedComponentsWithStats(letters)
    speck = stats[:, cv2.CC_STAT_AREA] < 90
    rule = stats[:, cv2.CC_STAT_WIDTH] > 12 * stats[:, cv2.CC_STAT_HEIGHT]  # underline or border of a sign
    letters[(speck | rule)[parts]] = 0
    contours, tree = cv2.findContours(letters, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    back, glyphs = np.linalg.inv(flat), {}
    for i, c in enumerate(contours):
        if cv2.contourArea(c) < 40:
            continue
        p = cv2.perspectiveTransform(smooth(c[:, 0].astype(float), 2, True)[None], back)[0]
        outer = tree[0][i][3]
        glyphs.setdefault(i if outer < 0 else outer, []).append(fit_closed(p, .25))
    return list(glyphs.values())


def find_body(ink, alpha):
    """The body edge follows the ink; the repaired alpha holds it where the ink has gaps."""
    def seeds(m):
        d = cv2.distanceTransform(m.astype(np.uint8), cv2.DIST_L2, 5)
        return d, d > .6 * cv2.dilate(d, np.ones((61, 61), np.uint8))

    (di, inside), (do, outside) = seeds(alpha), seeds(~alpha)
    ridge = ink + .12 * np.exp(-((di + do) / 10) ** 2)
    band = cv2.dilate((~(inside | outside)).astype(np.uint8), np.ones((3, 3), np.uint8)) > 0
    body = (inside | (watershed(ridge, (inside * 1 + outside * 2) * band, mask=band) == 1)).astype(np.uint8)
    # Parts as thin as one stroke (twigs, straps) are not body; their ink is traced as lines.
    body = cv2.morphologyEx(body, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (13, 13)))
    body = remove_small_objects(body > 0, max_size=700).astype(np.uint8)
    # A gap that FLUX drew as a single line is not a hole.
    white = cv2.distanceTransform(((body == 0) & (ink < .35)).astype(np.uint8), cv2.DIST_L2, 5)
    n, lab = cv2.connectedComponents(1 - body, connectivity=4)
    width = maximum(white, lab, range(n))
    body[((width < 9) | (np.bincount(lab.ravel()) < 700))[lab]] = 1
    return body


def valleys(ink):
    """Narrow gaps between two close lines, so they do not merge into one stroke."""
    g = cv2.GaussianBlur(ink, (0, 0), 1.8)
    xx, yy, xy = (cv2.Sobel(g, cv2.CV_32F, *o, ksize=3) / 4 for o in ((2, 0), (0, 2), (1, 1)))
    return (xx + yy) / 2 + np.sqrt(((xx - yy) / 2) ** 2 + xy ** 2) > .012


def trace(ink, a, report=silent, text=()):
    """FLUX line art -> outline, inner lines, folds, relative fold widths, share of the outline that has ink.

    Lines inside the text quads are left out.
    """
    x = 2  # trace on a 2x canvas so fingers and ears do not fuse
    size = (a.shape[1] * x, a.shape[0] * x)
    ink = np.clip(cv2.resize(ink, size, interpolation=cv2.INTER_CUBIC), 0, 1)
    soft = cv2.GaussianBlur(ink, (0, 0), 1.5)
    alpha, enclosed = repair(soft, cv2.resize(a.astype(np.float32), size, interpolation=cv2.INTER_CUBIC))
    report(.05, "Tracing lines")
    body = find_body(soft, alpha)
    report(.35, "Tracing lines")
    contours, _ = cv2.findContours(body, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    contours = [k[:, 0].astype(float) for k in contours if cv2.contourArea(k) > 600]
    outline = [fit_closed(smooth(k, 2.5, True), 1.2) for k in contours]
    if not contours:
        raise RuntimeError("The drawing has no shape that can be traced")
    edge = np.vstack(contours)
    ex, ey = edge.astype(int).T
    match = (cv2.dilate(soft, np.ones((7, 7), np.uint8))[ey, ex] > .25).mean()

    # The outline already covers edge ink. Ink outside the body counts only on the alpha (thin twigs) or around an enclosed area.
    dist = cv2.distanceTransform(body, cv2.DIST_L2, 5) + cv2.distanceTransform(1 - body, cv2.DIST_L2, 5)
    near = cv2.dilate(alpha.astype(np.uint8), np.ones((9, 9), np.uint8)) | cv2.dilate(enclosed.astype(np.uint8), np.ones((15, 15), np.uint8)) | body
    soft[(dist < 9) | (near == 0)] = 0
    binary = apply_hysteresis_threshold(soft, .1, .25) & ~valleys(ink)
    binary = remove_small_objects(binary, max_size=30)
    weight = cv2.blur(ink, (17, 17)) * 17
    tree = cKDTree(edge)
    lettering = np.zeros(soft.shape, np.uint8)
    for q in text:
        cv2.fillConvexPoly(lettering, np.int32(q * x), 1)
    lettering = cv2.dilate(lettering, np.ones((13, 13), np.uint8))
    inner, folds, widths = [], [], []
    strokes = join([p for p in walk(skeletonize(binary)) if length(p) > 6], 9)
    for i, p in enumerate(strokes):
        if i % 50 == 0:
            report(.6 + .4 * i / len(strokes), "Tracing lines")
        if length(p) < 14 or lettering[p[:, 1].astype(int), p[:, 0].astype(int)].mean() > .7:
            continue
        strength = np.median(weight[p[:, 1].astype(int), p[:, 0].astype(int)])
        if np.array_equal(p[0], p[-1]):
            cs = fit_loop(p, 1.0)
        else:
            cs = [c for b in split_open(snap(p, tree, 18)) for c in fit(smooth(b, 2.5), 1.0)]
        if strength > 5:
            inner.append(cs)
        else:
            folds.append(cs)
            widths.append(max(strength / 5, .35))
    scaled = [[[c / x for c in cs] for cs in g] for g in (outline, inner, folds)]
    return *scaled, widths, match


def stroke_widths(style, n):
    """Dense drawings such as trees (n strokes) get a thinner outline, down to the inner line width."""
    outer, inner, fold = AI_STYLES[style][1]
    return max(inner, outer * min(1, (600 / max(n, 1)) ** .5)), inner, fold


def vectorize(path, style="detail", vram=2.0, report=silent, text=False):
    """Returns the arguments of write_svg after the file name, and the match with the photo's outline."""
    bgr, a = load(path)
    if style == "outline":
        report(.3, "Tracing lines")
        contours, _ = cv2.findContours((cv2.GaussianBlur(a, (0, 0), 1.5) > .5).astype(np.uint8), cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
        outline = [fit_closed(smooth(k[:, 0].astype(float), 2.5, True), 1.0) for k in contours if cv2.contourArea(k) > 150]
        return (outline, [], [], [], a.shape, OUTLINE_WIDTHS, []), 1
    quads = find_text(bgr)
    best, match = None, -1
    for seed in (1, 2, 3):
        ink = redraw(bgr, style, seed, vram, lambda f, t: report(.8 * f, t))
        *lines, score = trace(ink, a, lambda f, t: report(.8 + .18 * f, t), quads)
        if score > match:
            best, match = lines, score
        if match > MIN_MATCH:
            break
    outline, inner, folds, widths = best
    letters = [g for q in quads for g in trace_text(bgr, q)] if text else []
    return (outline, inner, folds, letters, a.shape, stroke_widths(style, len(inner) + len(folds)), widths), match


def path_data(cs, closed=False):
    f = lambda q: f"{q[0]:.1f},{q[1]:.1f}"
    return f"M{f(cs[0][0])}" + "".join(f"C{f(c[1])} {f(c[2])} {f(c[3])}" for c in cs) + ("Z" if closed else "")


def tapered(cs, w):
    """Stroke that thins out at both ends, as a closed shape."""
    p = np.vstack([bezier(c, np.linspace(0, 1, 9))[(i > 0):] for i, c in enumerate(cs)])
    t = np.gradient(p, axis=0)
    n = np.stack([-t[:, 1], t[:, 0]], 1) / (np.linalg.norm(t, axis=1)[:, None] + 1e-9)
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]
    h = (w / 2 * np.clip(np.sin(np.pi * s / s[-1]), 0, 1) ** .6)[:, None]
    return path_data(fit(p + n * h, .3) + fit((p - n * h)[::-1], .3), True)


def write_svg(f, outline, inner, folds, letters, shape, sizes, widths):
    h, w = shape
    b = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}">',
         f'<g id="outline"><path fill="#fff" fill-rule="evenodd" stroke="#000" stroke-width="{sizes[0]:g}" stroke-linejoin="round" d="{"".join(path_data(c, True) for c in outline)}"/></g>']
    if inner:
        b += [f'<g id="inner-lines" fill="none" stroke="#000" stroke-width="{sizes[1]:g}" stroke-linecap="round" stroke-linejoin="round">']
        b += [f'<path d="{path_data(c)}"/>' for c in inner] + ['</g>']
    if folds:
        b += ['<g id="folds" fill="#000">'] + [f'<path d="{tapered(c, sizes[2] * m)}"/>' for c, m in zip(folds, widths)] + ['</g>']
    if letters:
        b += ['<g id="text" fill="#000" fill-rule="evenodd">'] + [f'<path d="{"".join(path_data(c, True) for c in g)}"/>' for g in letters] + ['</g>']
    b += ['</svg>']
    f.write_text("\n".join(b), encoding="utf8")


def write_dxf(f, outline, inner, folds, letters, shape):
    doc = ezdxf.new("R2010")
    ms = doc.modelspace()
    text = [c for g in letters for c in g]
    for name, group, lw in (("OUTLINE", outline, 50), ("INNER_LINES", inner, 25), ("FOLDS", folds, 13), ("TEXT", text, 13)):
        if not group:
            continue
        doc.layers.add(name, lineweight=lw)
        for cs in group:
            add_spline(ms, name, [cs[0][0]] + [q for c in cs for q in c[1:]], shape[0])
    doc.saveas(f)


def target_path(photo, output, style):
    """SVG path. Another photo with the same name in one queue gets a number instead of overwriting."""
    for n in count(1):
        svg = output / f"{photo.stem}{f' ({n})' if n > 1 else ''}_{style}.svg"
        if OWNERS.setdefault(svg, photo) == photo:
            return svg


def process(photo, output=None, style="detail", vram=2.0, report=silent, text=False):
    """One photo -> SVG + DXF. Returns the SVG path, the number of lines and the match with the photo (0..1)."""
    output = output or photo.parent / "vector"
    svg = target_path(photo, output, style)
    result, match = vectorize(photo, style, vram, report, text)
    output.mkdir(parents=True, exist_ok=True)
    write_svg(svg, *result)
    write_dxf(svg.with_suffix(".dxf"), *result[:5])
    return svg, sum(map(len, result[:4])), match


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("photo", nargs="+", type=Path, help="file or folder")
    ap.add_argument("-o", "--output", type=Path, help="default: a 'vector' subfolder next to the photo")
    ap.add_argument("--style", choices=("outline", *AI_STYLES), default="detail")
    ap.add_argument("--text", action="store_true", help="keep text, traced from the photo (not for outline)")
    ap.add_argument("--vram", type=float, default=2.0, help="VRAM budget in GB, at least 1")
    o = ap.parse_args()
    for photo in [f for p in o.photo for f in (sorted(q for q in p.iterdir() if q.suffix.lower() in (".png", ".webp")) if p.is_dir() else [p])]:
        try:
            svg, n, match = process(photo, o.output, o.style, o.vram, text=o.text)
            print(f"{'OK     ' if match > MIN_MATCH else 'CHECK  '} {svg}: {n} lines, {match:.0%} match")
        except (ValueError, OSError, RuntimeError) as e:
            print(f"SKIPPED {photo.name}: {e}")
