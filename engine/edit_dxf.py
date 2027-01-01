"""Applies the changes of the line editor to a DXF from photo2vector.py. Reads one JSON job from stdin.

{"source": "...", "target": "...", "height": 1664, "widths": {"OUTLINE": 1.5},
 "layers": {"INNER_LINES": [0, 2, {"points": [[x, y], ...]}]}}
A number keeps that line of the layer, points (SVG coordinates) replace a line that was cut. Anything else is removed.
"""
import json
import sys

import ezdxf

LINEWEIGHTS = (5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211)


def add_spline(ms, layer, points, height):
    """Joined cubic Beziers, given as 3n + 1 control points in SVG coordinates."""
    n = (len(points) - 1) // 3
    s = ms.add_spline(dxfattribs={"layer": layer})
    s.dxf.degree = 3
    s.control_points = [(x, height - y, 0) for x, y in points]
    s.knots = [0] * 4 + [i for i in range(1, n) for _ in range(3)] + [n] * 4


def edit(job):
    doc = ezdxf.readfile(job["source"])
    ms = doc.modelspace()
    for layer, lines in job["layers"].items():
        old = list(ms.query(f'SPLINE[layer=="{layer}"]'))
        keep = {k for k in lines if isinstance(k, int)}
        if keep and max(keep) >= len(old):
            raise ValueError("The DXF does not belong to this SVG")
        for i, s in enumerate(old):
            if i not in keep:
                ms.delete_entity(s)
        for k in lines:
            if not isinstance(k, int):
                add_spline(ms, layer, k["points"], job["height"])
    for layer, factor in job["widths"].items():
        if layer in doc.layers:
            a = doc.layers.get(layer).dxf
            a.lineweight = min(LINEWEIGHTS, key=lambda w: abs(w - a.lineweight * factor))
    doc.saveas(job["target"])


if __name__ == "__main__":
    try:
        edit(json.loads(sys.stdin.buffer.read()))
    except Exception as e:
        sys.exit(str(e) or type(e).__name__)
