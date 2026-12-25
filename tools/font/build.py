# Draws the interface's typeface: square letters with rounded outer corners, sharp inner ones and slanted ends.
# pip install fonttools skia-pathops, then python3 tools/font/build.py data/fonts/FullThrust.ttf
import math
import sys

import pathops
from fontTools.agl import AGL2UV
from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen

NAME = "Full Thrust"
VERSION = "0.100"

# Heights and strokes go with JetBrains Mono SemiBold, which writes the numbers.
CAP, X, ASC, DESC = 730, 550, 770, -190
V, H, D = 110, 94, 102

# Outer corners of capitals and of small letters, the least an inner one is eased by, how square a corner is, and the rise of a slanted end.
RC, RX = 128, 116
EASE = 10
SQUARE = 0.60
CUT = 34


class Shape:

    def __init__(self):
        self.path = pathops.Path()

    def contour(self, corners):
        # Corners are (x, y, radius).
        pen = self.path.getPen()
        n = len(corners)
        parts = []

        for i, (x, y, r) in enumerate(corners):
            if r <= 0:
                parts.append(((x, y), None))
                continue

            (ax, ay, _), (bx, by, _) = corners[i - 1], corners[(i + 1) % n]
            la, lb = math.hypot(ax - x, ay - y), math.hypot(bx - x, by - y)
            ua, ub = ((ax - x) / la, (ay - y) / la), ((bx - x) / lb, (by - y) / lb)
            k = 1 - SQUARE
            parts.append(((x + ua[0] * r, y + ua[1] * r), ((x + ua[0] * r * k, y + ua[1] * r * k), (x + ub[0] * r * k, y + ub[1] * r * k), (x + ub[0] * r, y + ub[1] * r))))

        pen.moveTo(parts[0][1][2] if parts[0][1] else parts[0][0])

        for start, curve in parts[1:] + parts[:1]:
            pen.lineTo(start)
            if curve:
                pen.curveTo(*curve)

        pen.closePath()
        return self

    def add(self, other):
        self.path = pathops.op(self.path, other.path, pathops.PathOp.UNION, fix_winding=True)
        return self

    def cut(self, other):
        self.path = pathops.op(self.path, other.path, pathops.PathOp.DIFFERENCE, fix_winding=True)
        return self


def poly(*points):
    return Shape().contour([(x, y, 0) for x, y in points])


def box(x0, y0, x1, y1, r=0):
    return Shape().contour([(x0, y0, r), (x1, y0, r), (x1, y1, r), (x0, y1, r)])


def join(*shapes):
    whole = Shape()
    for shape in shapes:
        whole.add(shape)
    return whole


# A stroke along level and upright lines through the middle of it. A cut lengthens its left and right side at an end.
def track(points, r, first=(0, 0), last=(0, 0), radii=None, pen=(V, H)):
    n = len(points)
    steps = []

    for (ax, ay), (bx, by) in zip(points, points[1:]):
        length = math.hypot(bx - ax, by - ay)
        steps.append(((bx - ax) / length, (by - ay) / length))

    def half(d):
        return pen[1] / 2 if abs(d[0]) > 0.5 else pen[0] / 2

    sides = {1: [], -1: []}

    for s in (1, -1):
        for i, (x, y) in enumerate(points):
            if i in (0, n - 1):
                d = steps[0] if i == 0 else steps[-1]
                w = half(d) * s
                along = (-first[0 if s > 0 else 1]) if i == 0 else last[0 if s > 0 else 1]
                sides[s].append((x - d[1] * w + d[0] * along, y + d[0] * w + d[1] * along, 0))
                continue

            a, b = steps[i - 1], steps[i]
            wa, wb = half(a) * s, half(b) * s
            left = a[0] * b[1] - a[1] * b[0] > 0
            outer = radii[i - 1] if radii else r
            radius = max(outer - pen[0], EASE) if left == (s > 0) else outer
            sides[s].append((x - a[1] * wa - b[1] * wb, y + a[0] * wa + b[0] * wb, radius if outer > 0 else 0))

    return Shape().contour(sides[1] + sides[-1][::-1])


# A slanted stroke with level ends, by the left of its foot and of its head. `w` is measured across it.
def slab(x0, y0, x1, y1, w=None):
    wide = (w or D) * math.hypot(x1 - x0, y1 - y0) / abs(y1 - y0)
    return poly((x0, y0), (x0 + wide, y0), (x1 + wide, y1), (x1, y1))


# The same, by where its left edge starts and its right edge ends.
def span(left, y0, right, y1, w=None):
    wide = w or D
    for _ in range(30):
        wide = (w or D) * math.hypot(right - wide - left, y1 - y0) / abs(y1 - y0)
    return slab(left, y0, right - wide, y1, w)


def mirror(shape, w):
    other = Shape()
    shape.path.draw(TransformPen(other.path.getPen(), (-1, 0, 0, 1, w, 0)))
    other.path.simplify(fix_winding=True)
    return other


# Two slanted strokes that meet in a flat tip `t` to either side of `c`.
def wedge(x0, x1, y0, c, y1, t, w=None):
    left, right = slab(x0, y0, c - t, y1, w), mirror(slab(-x1, y0, -c - t, y1, w), 0)
    both = join(left, right)
    both.path = pathops.op(both.path, poly((x0, y0), (x1, y0), (c + t, y1), (c - t, y1)).path, pathops.PathOp.INTERSECTION, fix_winding=True)
    return both


# Level strokes at the head and the foot with a slanted one between them, cut off along it.
def zed(w, y1, d, foot=True):
    wide = d
    for _ in range(30):
        wide = d * math.hypot(w - wide, y1) / y1
    lean = (w - wide) / y1
    shape = join(slab(0, 0, w - wide, y1, d), poly((0, y1), (w, y1), (w - lean * H, y1 - H), (0, y1 - H)))
    return shape.add(poly((0, 0), (w, 0), (w, H), (lean * H, H))) if foot else shape


# Two strokes that open to the right from a point on an upright.
def crow(w, y0, m, y1, x):
    arm, leg = span(x, m, w - 8, y1, D), span(x, m, w, y0, D)
    return join(arm, leg)


def stem(x, y0, y1):
    return box(x, y0, x + V, y1)


def bar(x0, x1, y):
    # By its foot.
    return box(x0, y, x1, y + H)


def ring(w, y0, y1, r, x=0, pen=(V, H)):
    return box(x, y0, x + w, y1, r).cut(box(x + pen[0], y0 + pen[1], x + w - pen[0], y1 - pen[1], max(r - pen[0], EASE)))


def dot(x, y):
    return box(x, y, x + V + 6, y + V + 2)


GLYPHS = {}


def glyph(name, left=0, right=0):
    def keep(draw):
        GLYPHS[name] = (draw(), left, right)
        return draw
    return keep


# Room beside an upright, a rounded side, a slanted one and an open one.
I, O, A, E = 74, 62, 20, 44

v, h = V / 2, H / 2


@glyph("A", A, A)
def _():
    w = 680
    hull = poly((0, 0), (w, 0), (w / 2 + 54, CAP), (w / 2 - 54, CAP))
    cross = bar(0, w, 168)
    cross.path = pathops.op(cross.path, hull.path, pathops.PathOp.INTERSECTION, fix_winding=True)
    return wedge(0, w, 0, w / 2, CAP, 54).add(cross)



@glyph("B", I, O - 4)
def _():
    m = 382
    top = track([(v, CAP - h), (580 - v, CAP - h), (580 - v, m), (v, m)], 0, radii=[112, 142])
    low = track([(v, m), (605 - v, m), (605 - v, h), (v, h)], 0, radii=[142, 120])
    return join(stem(0, 0, CAP), top, low)



@glyph("C", O, E + 4)
def _():
    w, a = 600, 240
    return track([(w - v, CAP - a), (w - v, CAP - h), (v, CAP - h), (v, h), (w - v, h), (w - v, a)], RC, first=(0, CUT), last=(CUT, 0))


@glyph("D", I, O)
def _():
    return join(stem(0, 0, CAP), track([(v, CAP - h), (625 - v, CAP - h), (625 - v, h), (v, h)], 235))


@glyph("E", I, E)
def _():
    return join(stem(0, 0, CAP), bar(0, 520, CAP - H), bar(0, 430, 328), bar(0, 520, 0))


@glyph("F", I, E - 14)
def _():
    return join(stem(0, 0, CAP), bar(0, 510, CAP - H), bar(0, 420, 310))


@glyph("G", O, I - 6)
def _():
    w = 630
    return track([(w - v, CAP - 226), (w - v, CAP - h), (v, CAP - h), (v, h), (w - v, h), (w - v, 336), (w - 300, 336)], RC, first=(0, CUT), radii=[RC, RC, RC, RC, 0])


@glyph("H", I, I)
def _():
    return join(stem(0, 0, CAP), stem(610 - V, 0, CAP), bar(0, 610, 330))


@glyph("I", I, I)
def _():
    return stem(0, 0, CAP)


@glyph("J", E - 8, I)
def _():
    w = 520
    return track([(v, 240), (v, h), (w - v, h), (w - v, CAP)], RC, first=(CUT, 0))


@glyph("K", I, A)
def _():
    return join(stem(0, 0, CAP), crow(620, 0, 372, CAP, V - 46))



@glyph("L", I, E - 14)
def _():
    return join(stem(0, 0, CAP), bar(0, 500, 0))


@glyph("M", I, I)
def _():
    w = 760
    return join(stem(0, 0, CAP), stem(w - V, 0, CAP), wedge(0, w, CAP, w / 2, 130, 54))



@glyph("N", I, I)
def _():
    return join(stem(0, 0, CAP), stem(630 - V, 0, CAP), span(0, CAP, 630, 0))


@glyph("O", O, O)
def _():
    return ring(640, 0, CAP, RC)


@glyph("P", I, O - 14)
def _():
    return join(stem(0, 0, CAP), track([(v, CAP - h), (590 - v, CAP - h), (590 - v, 300), (v, 300)], 118))


@glyph("Q", O, O)
def _():
    return ring(640, 0, CAP, RC).add(slab(536, -104, 400, 196))



@glyph("R", I, A + 10)
def _():
    return join(stem(0, 0, CAP), track([(v, CAP - h), (590 - v, CAP - h), (590 - v, 322), (v, 322)], 118), span(262, 300, 612, 0))


@glyph("S", E, O - 10)
def _():
    w, m = 580, 368
    return track([(w - v, CAP - 214), (w - v, CAP - h), (v, CAP - h), (v, m), (w - v, m), (w - v, h), (v, h), (v, 214)], 118, first=(0, CUT), last=(0, CUT))


@glyph("T", E - 20, E - 20)
def _():
    return join(bar(0, 580, CAP - H), stem(290 - v, 0, CAP))


@glyph("U", I - 2, I - 2)
def _():
    return track([(v, CAP), (v, h), (615 - v, h), (615 - v, CAP)], RC)


@glyph("V", A - 4, A - 4)
def _():
    return wedge(0, 670, CAP, 335, 0, 54)



@glyph("W", A, A)
def _():
    w, c, t = 980, 280, 53
    tip = D * math.hypot(w / 2 - c, CAP) / CAP / 2
    return join(wedge(0, w / 2 + tip, CAP, c, 0, t), wedge(w / 2 - tip, w, CAP, w - c, 0, t))



@glyph("X", A, A)
def _():
    one = span(0, 0, 640, CAP)
    return join(one, mirror(one, 640))


@glyph("Y", A - 6, A - 6)
def _():
    w = 640
    return join(wedge(0, w, CAP, w / 2, 290, v), stem(w / 2 - v, 0, 291))



@glyph("Z", E - 4, E - 4)
def _():
    return zed(580, CAP, D + 4)



# Small letters.
i, o = I - 6, O - 6


@glyph("a", E - 6, i)
def _():
    w, m = 510, 288
    back = track([(46, X - h), (w - v, X - h), (w - v, 0)], RX, first=(0, CUT * 0.8))
    bowl = track([(w - v, m), (v, m), (v, h), (w - v, h)], 92)
    return join(back, bowl)



def bowl(w, y0=0, y1=X):
    return ring(w, y0, y1, RX)


@glyph("b", i, o)
def _():
    return join(bowl(530), stem(0, 0, ASC))


@glyph("c", o, E - 6)
def _():
    w, a = 480, 186
    return track([(w - v, X - a), (w - v, X - h), (v, X - h), (v, h), (w - v, h), (w - v, a)], RX, first=(0, CUT), last=(CUT, 0))


@glyph("d", o, i)
def _():
    return join(bowl(530), stem(530 - V, 0, ASC))


@glyph("e", o, o - 6)
def _():
    w, m = 520, 262
    return track([(v, m), (w - v, m), (w - v, X - h), (v, X - h), (v, h), (w - 42, h)], RX, last=(CUT * 0.8, 0), radii=[0, RX, RX, RX])


@glyph("f", 24, 14)
def _():
    x = 70
    return join(track([(x + v, 0), (x + v, ASC - h), (372, ASC - h)], RX, last=(0, CUT * 0.8)), bar(0, 350, X - H))


@glyph("g", o, i)
def _():
    w = 530
    return join(bowl(w), track([(w - v, X), (w - v, DESC + h), (62, DESC + h)], RX, last=(0, CUT * 0.8)), box(w - V, 200, w, X))


def arch(w, x=0, r=RX):
    return track([(x + v, X - h), (x + w - v, X - h), (x + w - v, 0)], r)


@glyph("h", i, i - 2)
def _():
    return join(stem(0, 0, ASC), arch(515))


@glyph("i", i, i)
def _():
    return join(stem(0, 0, X), dot(-3, 652))


@glyph("j", -40, i)
def _():
    x = 120
    return join(track([(x + v, X), (x + v, DESC + h), (14, DESC + h)], RX, last=(0, CUT * 0.8)), dot(x - 3, 652))


@glyph("k", i, A)
def _():
    return join(stem(0, 0, ASC), crow(505, 0, 284, X, V - 40))



@glyph("l", i, 20)
def _():
    return track([(v, ASC), (v, h), (226, h)], RX, last=(CUT * 0.8, 0))


@glyph("m", i, i - 2)
def _():
    w = 790
    return join(stem(0, 0, X), stem(w / 2 - v, 0, X - h), arch(w))



@glyph("n", i, i - 2)
def _():
    return join(stem(0, 0, X), arch(515))


@glyph("o", o, o)
def _():
    return bowl(540)


@glyph("p", i, o)
def _():
    return join(bowl(530), stem(0, DESC, X))


@glyph("q", o, i)
def _():
    return join(bowl(530), stem(530 - V, DESC, X))


@glyph("r", i, 14)
def _():
    return join(stem(0, 0, X), track([(v, X - h), (330, X - h)], 0, last=(0, CUT * 0.8)))


@glyph("s", E - 6, o - 10)
def _():
    w, m = 480, 277
    return track([(w - 44, X - h), (v, X - h), (v, m), (w - v, m), (w - v, h), (44, h)], 100, first=(CUT * 0.8, 0), last=(0, CUT * 0.8))


@glyph("t", 24, 26)
def _():
    x = 70
    return join(track([(x + v, 700), (x + v, h), (350, h)], RX, last=(CUT * 0.8, 0)), bar(0, 345, X - H))


@glyph("u", i - 2, i)
def _():
    return join(track([(v, X), (v, h), (515 - v, h)], RX), stem(515 - V, 0, X))


@glyph("v", A - 2, A - 2)
def _():
    return wedge(0, 540, X, 270, 0, 52)



@glyph("w", A, A)
def _():
    w, c, t = 805, 228, 51
    tip = D * math.hypot(w / 2 - c, X) / X / 2
    return join(wedge(0, w / 2 + tip, X, c, 0, t), wedge(w / 2 - tip, w, X, w - c, 0, t))



@glyph("x", A, A)
def _():
    one = span(0, 0, 525, X)
    return join(one, mirror(one, 525))


@glyph("y", A - 2, A - 2)
def _():
    w, c = 540, 270
    tip = D * math.hypot(c - 54, X) / X / 2
    lean = (w - c - tip) / X
    right = poly((w, X), (w - tip * 2, X), (c - tip + lean * DESC, DESC), (c + tip + lean * DESC, DESC))
    return join(wedge(0, w, X, c, 0, tip), right)



@glyph("z", E - 8, E - 8)
def _():
    return zed(468, X, D + 2)



# Digits, for those that belong to a name.
@glyph("zero", O, O)
def _():
    return ring(590, 0, CAP, RC)


@glyph("one", 34, I)
def _():
    return join(stem(190, 0, CAP), poly((0, 540), (0, 424), (190 + v, 612), (190 + v, CAP), (190, CAP)))


@glyph("two", E, E)
def _():
    w, m = 560, 368
    return track([(v, CAP - 214), (v, CAP - h), (w - v, CAP - h), (w - v, m), (v, m), (v, h), (w, h)], 118, first=(CUT, 0), radii=[118, 118, 118, 118, 0])


@glyph("three", E, O - 8)
def _():
    w, m = 575, 378
    top = track([(v, CAP - 200), (v, CAP - h), (w - 20 - v, CAP - h), (w - 20 - v, m), (150, m)], 0, first=(CUT, 0), radii=[118, 118, 142])
    low = track([(150, m), (w - v, m), (w - v, h), (v, h), (v, 200)], 0, last=(0, CUT), radii=[142, 118, 118])
    return join(top, low)



@glyph("four", 30, 34)
def _():
    w = 610
    return join(stem(390, 0, CAP), bar(0, w, 150), span(0, 150, 390 + V, CAP, D + 4))


@glyph("five", E, O - 8)
def _():
    w = 570
    return track([(w - 24, CAP - h), (v, CAP - h), (v, 402), (w - v, 402), (w - v, h), (v, h), (v, 206)], 118, last=(0, CUT), radii=[0, 0, 118, 118, 118])


@glyph("six", O, O - 4)
def _():
    w = 590
    return join(ring(w, 0, 450, 118), track([(v, 225), (v, CAP - h), (w - 60, CAP - h)], RC, last=(0, CUT * 0.8)))


@glyph("seven", 30, 16)
def _():
    return zed(545, CAP, D + 4, foot=False)



@glyph("eight", O - 4, O - 4)
def _():
    w = 600
    top = box(12, 332, w - 12, CAP, 132).cut(box(12 + V, 332 + H, w - 12 - V, CAP - H, 22))
    return join(top, box(0, 0, w, 332 + H, 132).cut(box(V, H, w - V, 332, 22)))



@glyph("nine", O - 4, O)
def _():
    w = 590
    return join(ring(w, 280, CAP, 118), track([(w - v, 505), (w - v, h), (60, h)], RC, last=(0, CUT * 0.8)))


# Marks. Those that hold much are drawn with a finer pen.
FINE = (84, 74)
MID = CAP / 2
P = V + 6


def quote(x):
    return poly((x, ASC), (x + 108, ASC), (x + 94, 520), (x + 14, 520))


def comma(x):
    return poly((x + 26, 112), (x + 142, 112), (x + 92, -118), (x, -118))


def bracket(r):
    return track([(250, 790 - h), (v, 790 - h), (v, -130 + h), (250, -130 + h)], r)


# Opens to the right.
def chevron():
    w, high, tall = 440, 235, 112
    slope = (high - tall / 2) / w
    inner = w - (high - tall) / slope
    return poly((w, MID + high), (0, MID + tall / 2), (0, MID - tall / 2), (w, MID - high), (w, MID - high + tall), (inner, MID), (w, MID + high - tall))


@glyph("exclam", 62, 62)
def _():
    return join(dot(0, 0), poly((0, CAP), (P, CAP), (P - 12, 225), (12, 225)))


@glyph("quotedbl", 46, 46)
def _():
    return join(quote(0), quote(172))


@glyph("numbersign", 36, 36)
def _():
    w = 660
    return join(slab(80, 0, 190, CAP, 88), slab(370, 0, 480, CAP, 88), box(0, 182, w - 34, 182 + 84), box(34, 464, w, 464 + 84))


@glyph("dollar", E, O - 10)
def _():
    return join(GLYPHS["S"][0], box(290 - 45, CAP - 10, 290 + 45, CAP + 96), box(290 - 45, -96, 290 + 45, 10))


@glyph("percent", 46, 46)
def _():
    w = 800
    return join(ring(300, 372, CAP, 96, pen=FINE), ring(300, 0, 358, 96, x=w - 300, pen=FINE), span(150, 0, w - 150, CAP, 84))


@glyph("ampersand", O, 30)
def _():
    m = 392
    top = track([(500 - v, CAP - 190), (500 - v, CAP - h), (56 + v, CAP - h), (56 + v, m)], 112, first=(0, CUT), radii=[112, 112])
    low = track([(640, m), (v, m), (v, h), (560 - v, h), (560 - v, m)], 0, radii=[124, 118, 118])
    return join(top, low)


@glyph("quotesingle", 46, 46)
def _():
    return quote(0)


@glyph("parenleft", 62, 30)
def _():
    return bracket(128)


@glyph("parenright", 30, 62)
def _():
    return mirror(bracket(128), 250)


# Strokes that cross in the middle, turned by so many degrees each.
def star(y, reach, wide, *turns):
    def arm(turn):
        a = math.radians(turn)
        (ux, uy), (nx, ny) = (math.cos(a) * reach, math.sin(a) * reach), (-math.sin(a) * wide / 2, math.cos(a) * wide / 2)
        return poly((nx - ux, y + ny - uy), (-nx - ux, y - ny - uy), (ux - nx, y + uy - ny), (ux + nx, y + uy + ny))
    return join(*[arm(turn) for turn in turns])


@glyph("asterisk", 30, 30)
def _():
    return star(CAP - 190, 190, 84, 90, 210, 330)


@glyph("plus", 50, 50)
def _():
    return join(bar(0, 440, MID - h), box(220 - v, MID - 220, 220 + v, MID + 220))


@glyph("comma", 34, 46)
def _():
    return comma(0)


@glyph("hyphen", 48, 48)
def _():
    return bar(0, 290, 282)


@glyph("period", 46, 46)
def _():
    return dot(0, 0)


@glyph("slash", 16, 16)
def _():
    return span(0, -90, 420, 790)


@glyph("colon", 58, 58)
def _():
    return join(dot(0, 0), dot(0, 392))


@glyph("semicolon", 40, 58)
def _():
    return join(comma(0), dot(26, 392))


@glyph("less", 50, 50)
def _():
    return chevron()


@glyph("equal", 50, 50)
def _():
    return join(bar(0, 440, MID + 48), bar(0, 440, MID - 48 - H))


@glyph("greater", 50, 50)
def _():
    return mirror(chevron(), 440)


@glyph("question", E, E)
def _():
    w, stop = 510, 250
    return join(track([(v, CAP - 206), (v, CAP - h), (w - v, CAP - h), (w - v, 372), (stop, 372), (stop, 205)], 118, first=(CUT, 0)), dot(stop - P / 2, 0))


@glyph("at", O, O)
def _():
    w, x, foot = 900, 262, 130
    fv, fh = FINE[0] / 2, FINE[1] / 2
    return join(ring(350, foot, 500, 92, x=x, pen=FINE), track([(x + 350 - fv, 300), (x + 350 - fv, foot + fh), (w - fv, foot + fh), (w - fv, CAP - fh), (fv, CAP - fh), (fv, -130 + fh), (w - 90, -130 + fh)], 150, radii=[0, 92, 150, 150, 150], pen=FINE))


@glyph("bracketleft", 66, 30)
def _():
    return bracket(0)


@glyph("backslash", 16, 16)
def _():
    return mirror(span(0, -90, 420, 790), 420)


@glyph("bracketright", 30, 66)
def _():
    return mirror(bracket(0), 250)


@glyph("asciicircum", 40, 40)
def _():
    return wedge(0, 430, 420, 215, CAP, 54)


@glyph("underscore")
def _():
    return bar(0, 500, -140)


@glyph("grave", 60, 60)
def _():
    return poly((0, ASC), (124, ASC), (190, 610), (92, 610))


def brace():
    x = 86
    return join(track([(x + 220, 790 - h), (x + v, 790 - h), (x + v, -130 + h), (x + 220, -130 + h)], 112), bar(0, x + v, 330 - h))


@glyph("braceleft", 30, 30)
def _():
    return brace()


@glyph("bar", 80, 80)
def _():
    return box(0, -130, V - 10, 790)


@glyph("braceright", 30, 30)
def _():
    return mirror(brace(), 306)


@glyph("asciitilde", 50, 50)
def _():
    up, r = 56, 46
    line = [(0, MID - 62), (118, MID + 52), (322, MID - 52), (440, MID + 62)]
    return Shape().contour([(x, y - up, r if 0 < k < 3 else 0) for k, (x, y) in enumerate(line)] + [(x, y + up, r if 0 < k < 3 else 0) for k, (x, y) in reversed(list(enumerate(line)))])


@glyph("degree", 46, 46)
def _():
    return ring(272, CAP - 272, CAP, 100, pen=(80, 74))


@glyph("multiply", 50, 50)
def _():
    return star(MID, 236, D - 4, 45, 135)


@glyph("minus", 50, 50)
def _():
    return bar(0, 440, MID - h)


CODES = {AGL2UV[n]: n for n in GLYPHS}

# For other programs; the game sets letters by their widths alone.
KERNING = """
languagesystem DFLT dflt; languagesystem latn dflt;
@LOW=[a c d e g o q s]; @FLAT=[m n p r u x z];
feature kern {
  enum pos [A] [T Y] -62; enum pos [A] [V W] -46; enum pos [T Y] [A] -62; enum pos [V W] [A] -46;
  enum pos [L] [T Y V] -62; enum pos [P F] [A] -58; enum pos [R K] [T V Y] -14;
  enum pos [T] @LOW -70; enum pos [T] @FLAT -50; enum pos [Y] @LOW -52; enum pos [V W] @LOW -30;
  enum pos [r f T Y V W P F] [period comma] -70; enum pos [y v w] [period comma] -44;
  enum pos [k x K X] [o c e d q O C G Q] -16; enum pos [seven] [period comma] -60;
} kern;
"""


def build(target):
    order = [".notdef", "space"] + list(GLYPHS)
    glyphs, metrics = {}, {}

    for name, (shape, left, right) in GLYPHS.items():
        shape.path.simplify(fix_winding=True, keep_starting_points=False, clockwise=True)
        x0, _, x1, _ = shape.path.bounds
        pen = TTGlyphPen(None)
        shape.path.draw(Cu2QuPen(TransformPen(pen, (1, 0, 0, 1, left - x0, 0)), 0.6, reverse_direction=False))
        glyphs[name] = pen.glyph()
        metrics[name] = (round(x1 - x0 + left + right), 0)

    pen = TTGlyphPen(None)
    join(ring(480, 0, CAP, 0)).path.draw(Cu2QuPen(TransformPen(pen, (1, 0, 0, 1, 60, 0)), 0.6))
    glyphs[".notdef"], metrics[".notdef"] = pen.glyph(), (600, 60)
    glyphs["space"], metrics["space"] = TTGlyphPen(None).glyph(), (270, 0)

    fb = FontBuilder(1000, isTTF=True)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({32: "space", 160: "space", **CODES})
    fb.setupGlyf(glyphs)
    fb.setupHorizontalMetrics({n: (a, fb.font["glyf"][n].xMin if fb.font["glyf"][n].numberOfContours else 0) for n, (a, _) in metrics.items()})
    fb.setupHorizontalHeader(ascent=960, descent=-240)
    fb.setupNameTable({"familyName": NAME, "styleName": "Regular", "uniqueFontIdentifier": f"{NAME} {VERSION}", "fullName": NAME, "psName": NAME.replace(" ", ""), "version": f"Version {VERSION}"})
    fb.setupOS2(sTypoAscender=960, sTypoDescender=-240, sTypoLineGap=0, usWinAscent=960, usWinDescent=240, sxHeight=X, sCapHeight=CAP, usWeightClass=600)
    fb.setupPost()
    addOpenTypeFeaturesFromString(fb.font, KERNING)
    fb.save(target)
    print(target, len(order), "glyphs")


build(sys.argv[1] if len(sys.argv) > 1 else "FullThrust.ttf")
