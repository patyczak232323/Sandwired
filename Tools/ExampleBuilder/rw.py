"""Builds Sandwired chip files from hand-made layouts.

Every chip of the example projects is written in the examples/*.py files the way it would
be drawn by hand: the parts are placed on the grid by the author (inputs on the left,
outputs on the right, columns in the order the signals flow), and this module only does
the tedious part: it draws the wires along the grid with right angles, branching off an
existing wire when one signal goes to several places, and writes the JSON files the game
reads.
"""

import heapq
import json
import math
import os

G = 0.125  # the editor's grid
STRICT = False
STUB = 2   # grid steps a wire goes straight out of a pin before it may turn


def snap_width(w):
    """Width of a chip whose input and output pins sit on grid lines (as the editor makes it)."""
    n = round(w / G)
    if n % 2:
        n += 1
    return n * G - 0.02


# ---------------------------------------------------------------------------------------
# Chip descriptions: size and pins (pin = (name, id, bits))
# ---------------------------------------------------------------------------------------

def pin_layout(bits_list, size_y):
    """Local y of each pin on one side of a chip (SubChipInstance.CalculatePinLayout)."""
    if len(bits_list) == 1:
        return [0.0]
    grid_y = 0
    ys = []
    for b in bits_list:
        h = {1: 2, 4: 3, 8: 4}[b]
        ys.append(grid_y - h / 2)
        grid_y -= h
    min_h = abs(grid_y) * G
    top = size_y / 2
    out = [top + gy * G for gy in ys]
    space = size_y - min_h
    if space > 0:
        step = space / (len(bits_list) - 1)
        out = [y - step * i for i, y in enumerate(out)]
    return out


def min_height(bits_list):
    return sum({1: 2, 4: 3, 8: 4}[b] for b in bits_list) * G


class ChipType:
    Custom, Nand, TriStateBuffer, Clock, Pulse = 0, 1, 2, 3, 4
    Rom = 6
    SevenSegment, DisplayRGB, DisplayDot, DisplayLED = 7, 8, 9, 10
    Merge_1To4, Merge_1To8, Merge_4To8, Split_4To1, Split_8To4, Split_8To1 = 11, 12, 13, 14, 15, 16
    Key = 23
    DisplayRGB64 = 31


class Desc:
    """What the layout needs to know about a chip: size and pins."""

    def __init__(self, name, size, ins, outs, chip_type=ChipType.Custom):
        self.name = name
        self.size = size
        self.ins = ins  # [(name, id, bits)]
        self.outs = outs
        self.type = chip_type

    def pin(self, name):
        for p in self.ins:
            if p[0] == name:
                return p, True
        for p in self.outs:
            if p[0] == name:
                return p, False
        raise KeyError(f"{self.name} has no pin {name!r} (has {[p[0] for p in self.ins + self.outs]})")


def _split_merge(name, t, bits_in, bits_out, n_in, n_out):
    def pname(i, n, is_in):
        letter = "" if n == 1 else " " + chr(ord('A') + n - i - 1)
        return ("IN" if is_in else "OUT") + letter
    ins = [(pname(i, n_in, True), i, bits_in) for i in range(n_in)]
    outs = [(pname(i, n_out, False), n_in + i, bits_out) for i in range(n_out)]
    h = max(min_height([p[2] for p in ins]), min_height([p[2] for p in outs]))
    return Desc(name, (G * 9, h), ins, outs, t)


BUILTIN = {}


def _add(d):
    BUILTIN[d.name] = d


_add(Desc("NAND", (snap_width(G * 8), G * 4), [("IN B", 0, 1), ("IN A", 1, 1)], [("OUT", 2, 1)], ChipType.Nand))
_add(Desc("3-STATE BUFFER", (snap_width(1.5), G * 5), [("IN", 0, 1), ("ENABLE", 1, 1)], [("OUT", 2, 1)], ChipType.TriStateBuffer))
_add(Desc("CLOCK", (1.0, G * 3), [], [("CLK", 0, 1)], ChipType.Clock))
_add(Desc("KEY", (G * 3, G * 3), [], [("OUT", 0, 1)], ChipType.Key))
_add(Desc("ROM 256×16", (G * 12, 1.0), [("ADDRESS", 0, 8)], [("OUT B", 1, 8), ("OUT A", 2, 8)], ChipType.Rom))
_add(_split_merge("4-1BIT", ChipType.Split_4To1, 4, 1, 1, 4))
_add(_split_merge("8-4BIT", ChipType.Split_8To4, 8, 4, 1, 2))
_add(_split_merge("8-1BIT", ChipType.Split_8To1, 8, 1, 1, 8))
_add(_split_merge("1-8BIT", ChipType.Merge_1To8, 1, 8, 8, 1))
_add(_split_merge("1-4BIT", ChipType.Merge_1To4, 1, 4, 4, 1))
_add(_split_merge("4-8BIT", ChipType.Merge_4To8, 4, 8, 2, 1))
_add(Desc("7-SEGMENT", (G * 10, G * 16), [(c, i, 1) for i, c in enumerate(["A", "B", "C", "D", "E", "F", "G", "COL"])], [], ChipType.SevenSegment))
_add(Desc("DOT DISPLAY", (G * 14, G * 14),
          [("ADDRESS", 0, 8), ("PIXEL IN", 1, 1), ("RESET", 2, 1), ("WRITE", 3, 1), ("REFRESH", 4, 1), ("CLOCK", 5, 1)],
          [("PIXEL OUT", 6, 1)], ChipType.DisplayDot))
_add(Desc("RGB DISPLAY", (G * 21, G * 21),
          [("ADDRESS", 0, 8), ("RED", 1, 4), ("GREEN", 2, 4), ("BLUE", 3, 4), ("RESET", 4, 1), ("WRITE", 5, 1), ("REFRESH", 6, 1), ("CLOCK", 7, 1)],
          [("R OUT", 8, 4), ("G OUT", 9, 4), ("B OUT", 10, 4)], ChipType.DisplayRGB))
_add(Desc("RGB DISPLAY 64", (G * 41, G * 41),
          [("X", 0, 8), ("Y", 1, 8), ("RED", 2, 4), ("GREEN", 3, 4), ("BLUE", 4, 4), ("RESET", 5, 1), ("WRITE", 6, 1), ("REFRESH", 7, 1), ("CLOCK", 8, 1)],
          [("R OUT", 9, 4), ("G OUT", 10, 4), ("B OUT", 11, 4)], ChipType.DisplayRGB64))
_add(Desc("PULSE", (1.0, G * 3), [("IN", 0, 1)], [("PULSE", 1, 1)], ChipType.Pulse))
_add(Desc("LED", (G * 2, G * 2), [("IN", 0, 1)], [], ChipType.DisplayLED))

# Colours of the example chips, by what they do.
COL = {
    "gate": (0.20, 0.38, 0.62),       # NOT AND OR ...
    "gate2": (0.27, 0.32, 0.60),      # XOR, MUX
    "wide": (0.26, 0.44, 0.56),       # 8-bit versions of gates
    "arith": (0.16, 0.50, 0.42),      # adders, ALU
    "memory": (0.66, 0.42, 0.16),     # latches, flip-flops, registers, RAM
    "count": (0.60, 0.30, 0.20),      # counters
    "decode": (0.45, 0.28, 0.55),     # decoders, control
    "io": (0.24, 0.27, 0.32),         # screens, keys, displays
    "top": (0.18, 0.20, 0.24),
}

PIN_COLOURS = {"red": 0, "orange": 1, "yellow": 2, "green": 3, "blue": 4, "violet": 5, "pink": 6, "white": 7}


# ---------------------------------------------------------------------------------------
# A chip being drawn
# ---------------------------------------------------------------------------------------

class PinRef:
    def __init__(self, owner, pin_id, bits, pos, outward, is_source, name):
        self.owner = owner      # subchip id or dev pin id
        self.pin_id = pin_id
        self.bits = bits
        self.pos = pos          # (x, y) world
        self.outward = outward  # +1: wire leaves to the right, -1: to the left
        self.is_source = is_source
        self.name = name

    def __repr__(self):
        return f"<pin {self.name} of {self.owner}>"


class Part:
    def __init__(self, chip, desc, sid, x, y, label, mirror):
        self.chip = chip
        self.desc = desc
        self.id = sid
        self.x, self.y = x, y
        self.label = label
        self.mirror = mirror
        self.internal = None
        self.rom_file = None
        self.rom_start = 0
        self.colour_info = None

    def __getitem__(self, name):
        p, is_in = self.desc.pin(name)
        side_ins = [q[2] for q in self.desc.ins]
        side_outs = [q[2] for q in self.desc.outs]
        if is_in:
            idx = [q[0] for q in self.desc.ins].index(name)
            ly = pin_layout(side_ins, self.desc.size[1])[idx]
        else:
            idx = [q[0] for q in self.desc.outs].index(name)
            ly = pin_layout(side_outs, self.desc.size[1])[idx]
        right = (not is_in) ^ self.mirror
        lx = (self.desc.size[0] / 2 + 0.01) * (1 if right else -1)
        return PinRef(self.id, p[1], p[2], (self.x + lx, self.y + ly), 1 if right else -1, not is_in, f"{self.desc.name}.{name}")

    def out(self, i=0):
        return self[self.desc.outs[i][0]]

    def inp(self, i=0):
        return self[self.desc.ins[i][0]]

    @property
    def left(self):
        return self.x - self.desc.size[0] / 2

    @property
    def right(self):
        return self.x + self.desc.size[0] / 2

    @property
    def top(self):
        return self.y + self.desc.size[1] / 2

    @property
    def bottom(self):
        return self.y - self.desc.size[1] / 2


class DevPin:
    def __init__(self, name, pid, bits, x, y, is_input, colour, display):
        self.name, self.id, self.bits = name, pid, bits
        self.x, self.y = x, y
        self.is_input = is_input
        self.colour = colour
        self.display = display

    @property
    def ref(self):
        d = 0.75 if self.bits in (1, 4) else 1.125
        face = 1 if self.is_input else -1
        return PinRef(self.id, 0, self.bits, (self.x + face * d, self.y), face, self.is_input, self.name)


class Chip:
    def __init__(self, name, colour="gate", size=None, name_loc=0, pitch=0.25, width=None):
        self.name = name
        self.pitch = pitch
        self.width = width
        self.colour = COL.get(colour, colour)
        self._size = size
        self.name_loc = name_loc
        self.parts = []
        self.ins = []
        self.outs = []
        self.nets = []  # (source, [targets], options)
        self.next_id = 1
        self.displays = []
        self.cache_mode = 0
        self.notes = []

    # ---- elements ----
    def _id(self):
        i = self.next_id
        self.next_id += 1
        return i

    def input(self, name, x, y, bits=1, colour="red", display=0):
        p = DevPin(name, self._id(), bits, x, y, True, PIN_COLOURS[colour], display)
        self.ins.append(p)
        return p.ref

    def output(self, name, x, y, bits=1, display=0):
        p = DevPin(name, self._id(), bits, x, y, False, 0, display)
        self.outs.append(p)
        return p.ref

    def add(self, desc, x, y, label="", mirror=False):
        half = (desc.size[0] / 2 + 0.01) / G
        if abs(half - round(half)) > 0.3 and abs(x / G - round(x / G)) < 1e-6:
            x += G / 2  # pins half a grid step off: move the chip so they land on the grid
        part = Part(self, desc, self._id(), x, y, label, mirror)
        self.parts.append(part)
        return part

    def key(self, x, y, char):
        part = self.add(BUILTIN["KEY"], x, y)
        part.internal = [ord(char)]
        return part

    def wire(self, source, *targets, **options):
        """source -> targets. options: via=[(x,y),...] points the trunk must pass (in order)."""
        if not source.is_source:
            raise ValueError(f"{source} is not an output")
        for t in targets:
            if t.is_source:
                raise ValueError(f"{t} is not an input")
            if t.bits != source.bits:
                raise ValueError(f"{source} ({source.bits} bits) -> {t} ({t.bits} bits)")
        for n in self.nets:
            if n[0].owner == source.owner and n[0].pin_id == source.pin_id:
                n[1].extend(targets)
                return
        self.nets.append((source, list(targets), options))

    def bundle(self, pairs, x0, x1, pitch=0.25):
        """Wires that run side by side through the space between x0 and x1 (left to right),
        each turning up or down in a lane of its own. The lanes are put in an order in
        which the wires do not cross one another where that is possible."""
        bends = [(s, t) for s, t in pairs if abs(s.pos[1] - t.pos[1]) > 1e-6]
        for s, t in pairs:
            if abs(s.pos[1] - t.pos[1]) <= 1e-6:
                self.wire(s, t)
        n = len(bends)
        span = [(min(s.pos[1], t.pos[1]), max(s.pos[1], t.pos[1])) for s, t in bends]
        left_of = {i: set() for i in range(n)}  # j in left_of[i]: lane j must be left of lane i
        for i in range(n):
            lo, hi = span[i]
            for j in range(n):
                if i == j:
                    continue
                sj, dj = bends[j][0].pos[1], bends[j][1].pos[1]
                if lo < sj < hi:
                    left_of[i].add(j)
                if lo < dj < hi:
                    left_of[j].add(i)
        # order lanes left to right: a lane goes after everything that must be left of it
        order = []
        placed = set()
        while len(order) < n:
            ready = [i for i in range(n) if i not in placed and not (left_of[i] - placed)]
            if not ready:  # crossings cannot be avoided: take the one with fewest waits
                ready = [min((i for i in range(n) if i not in placed), key=lambda i: len(left_of[i] - placed))]
            ready.sort(key=lambda i: bends[i][0].pos[1])
            order.append(ready[0])
            placed.add(ready[0])
        width = (n - 1) * pitch
        start = (x0 + x1) / 2 - width / 2
        start = round(start / (2 * G)) * 2 * G
        for k, i in enumerate(order):
            x = start + k * pitch
            s, t = bends[i]
            self.wire(s, t, via=[(x, s.pos[1]), (x, t.pos[1])])

    def display(self, part, x, y, scale):
        self.displays.append((part.id, x, y, scale))

    # ---- the chip as seen from outside ----
    def sort_pins(self):
        # the editor orders a chip's pins by where they are, top to bottom (then left to
        # right), and saves them in that order
        self.ins.sort(key=lambda q: (-q.y, q.x))
        self.outs.sort(key=lambda q: (-q.y, q.x))

    def desc(self):
        self.sort_pins()
        ins = [(p.name, p.id, p.bits) for p in self.ins]
        outs = [(p.name, p.id, p.bits) for p in self.outs]
        if self._size:
            size = (snap_width(self._size[0]), self._size[1])
        else:
            def side(pins):
                if not pins:
                    return 0
                return min_height([p[2] for p in pins]) + (len(pins) - 1) * (self.pitch - 2 * G)
            h = max(side(ins), side(outs), G * 3)
            lines = self.name.split(" ") if len(self.name) > 6 and " " in self.name else [self.name]
            longest = max(len(s) for s in lines)
            if len(lines) > 1:
                h = max(h, G * 4)
            # grow until every pin is on a grid line
            for _ in range(32):
                ok = True
                for pins in (ins, outs):
                    if pins:
                        for y in pin_layout([p[2] for p in pins], h):
                            if abs(y / G - round(y / G)) > 1e-6:
                                ok = False
                if ok:
                    break
                h += G
            w = self.width if self.width else max(longest * 0.15 + 0.3, 0.75)
            size = (snap_width(w), h)
        d = Desc(self.name, size, ins, outs)
        d.colour = self.colour
        return d


# ---------------------------------------------------------------------------------------
# Routing: right-angled wires on the grid
# ---------------------------------------------------------------------------------------

DIRS = [(1, 0), (0, 1), (-1, 0), (0, -1)]


def gi(v):
    r = v / G
    n = round(r)
    if abs(r - n) > 1e-3:
        raise ValueError(f"{v} is not on the grid")
    return n


def pin_node(ref):
    x, y = ref.pos
    # Pins of some built-in chips sit 0.01 off the grid; that small step is not seen.
    i = round(x / G)
    if abs(x - i * G) > 0.02:
        raise ValueError(f"{ref} is off the grid in x ({x})")
    j = math.floor(y / G + 0.5)
    if abs(y - j * G) > G / 2 + 1e-6:
        raise ValueError(f"{ref} is off the grid in y ({y})")
    return i, j


def true_y_fix(pts, ref, first):
    """A pin half a grid step off the grid (4-bit pins of some built-in chips): the wire's
    first (or last) straight piece is moved to the pin's own height."""
    y = ref.pos[1]
    node_y = pin_node(ref)[1] * G
    if abs(y - node_y) < 1e-6 or len(pts) < 3:
        return
    k = 1 if first else len(pts) - 2
    if abs(pts[k]["y"] - node_y) < 1e-6:
        pts[k]["y"] = round(y, 4)


class Router:
    def __init__(self, chip):
        self.chip = chip
        self.blocked = set()
        self.reserved = {}      # node -> net index (pin stubs)
        self.edge = {}          # (node, node) sorted -> net
        self.use = {}           # node -> {net: 'H'|'V'|'B'}
        self.failures = []
        self.failed_nets = []
        xs, ys = [], []
        for part in chip.parts:
            l, r = math.floor(part.left / G + 1e-6), math.ceil(part.right / G - 1e-6)
            b, t = math.floor(part.bottom / G + 1e-6), math.ceil(part.top / G - 1e-6)
            for i in range(l, r + 1):
                for j in range(b - 1, t + 2):
                    self.blocked.add((i, j))
            # keep wires that pass by a step away from the pins (each pin's own first step
            # is reserved for its wire further down)
            for i in list(range(l - STUB, l)) + list(range(r + 1, r + STUB + 1)):
                for j in range(b - 1, t + 2):
                    self.blocked.add((i, j))
            xs += [l, r]
            ys += [b, t]
        for p in chip.ins + chip.outs:
            ref = p.ref
            pi, pj = pin_node(ref)
            hi = gi(p.x)
            for i in (range(hi - 2, pi) if p.is_input else range(pi + 1, hi + 3)):
                for dj in (-1, 0, 1):
                    self.blocked.add((i, pj + dj))
            xs += [hi - 3, pi]
            ys += [pj]
        self.box = (min(xs) - 12, max(xs) + 12, min(ys) - 12, max(ys) + 12)

    def fail(self, src, t, net):
        self.failures.append(f"{self.chip.name}: no route {src} -> {t}")
        self.failed_nets.append(net)

    def free_for(self, node, net):
        if node in self.blocked:
            return False
        r = self.reserved.get(node)
        return r is None or r == net

    def route_all(self, order=None):
        chip = self.chip
        wires = []
        # reserve pin nodes and their first step
        for n, (src, tgts, opt) in enumerate(chip.nets):
            for ref in [src] + tgts:
                node = pin_node(ref)
                if node in self.reserved and self.reserved[node] != n:
                    raise ValueError(f"{chip.name}: pin {ref} used by two nets")
                self.reserved[node] = n
                self.blocked.discard(node)
                for k in range(1, STUB + 1):
                    stub = (node[0] + ref.outward * k, node[1])
                    if self.reserved.get(stub, n) != n:
                        raise ValueError(f"{chip.name}: pin {ref} is too close to another pin")
                    self.reserved[stub] = n
                    self.blocked.discard(stub)
        if order is None:
            order = list(range(len(chip.nets)))
            # wires the author laid out (rails, lanes) first; the rest find their way around
            guided = lambda o: 0 if ("rail" in o or "hrail" in o or "via" in o) else 1
            order.sort(key=lambda n: (chip.nets[n][2].get("order", 0), guided(chip.nets[n][2])))
        for n in order:
            src, tgts, opt = chip.nets[n]
            wires.extend(self.route_net(n, src, tgts, opt))
        return wires

    # A* from start (forced first direction) to goal predicate.
    def astar(self, net, start, start_dir, goal_fn, own_tree, free_start=False):
        x0, x1, y0, y1 = self.box
        sx, sy = start
        open_ = []
        best = {}
        st = (start, start_dir)
        heapq.heappush(open_, (0, 0, start, start_dir, None))
        parents = {}
        best[st] = 0
        counter = 0
        goal_h = goal_fn("h")
        while open_:
            f, g, node, d, par = heapq.heappop(open_)
            if (node, d) in parents:
                continue
            parents[(node, d)] = par
            if node != start and goal_fn(node, d):
                # rebuild
                path = [node]
                key = par
                while key is not None:
                    path.append(key[0])
                    key = parents[key]
                return path[::-1]
            foreign = {m: k for m, k in self.use.get(node, {}).items() if m != net}
            for nd in DIRS:
                if node == start and nd != start_dir and not (free_start and nd != (-d[0], -d[1])):
                    continue
                if nd == (-d[0], -d[1]):
                    continue
                if foreign and nd != d:
                    continue  # crossing another wire: go straight through
                nxt = (node[0] + nd[0], node[1] + nd[1])
                if not (x0 <= nxt[0] <= x1 and y0 <= nxt[1] <= y1):
                    continue
                if not self.free_for(nxt, net):
                    continue
                ek = (min(node, nxt), max(node, nxt))
                if ek in self.edge:
                    continue
                if nxt in own_tree and not goal_fn(nxt, nd):
                    continue
                cost = 1.0
                if nd != d:
                    cost += 2.5
                nuse = {m: k for m, k in self.use.get(nxt, {}).items() if m != net}
                if nuse:
                    kind = "H" if nd[0] else "V"
                    if any(k != ("V" if kind == "H" else "H") for k in nuse.values()):
                        continue  # only straight perpendicular crossings
                    cost += 4.0
                # keep a little distance from parallel wires
                for side in ((nd[1], nd[0]), (-nd[1], -nd[0])):
                    a = (node[0] + side[0], node[1] + side[1])
                    b = (nxt[0] + side[0], nxt[1] + side[1])
                    m = self.edge.get((min(a, b), max(a, b)))
                    if m is not None and m != net:
                        cost += 1.2
                ng = g + cost
                key = (nxt, nd)
                if best.get(key, 1e18) <= ng:
                    continue
                best[key] = ng
                h = goal_h(nxt) if callable(goal_h) else 0
                heapq.heappush(open_, (ng + h, ng, nxt, nd, (node, d)))
        return None

    def straight(self, net, a, b, d_in, free_start, arrive_dir, own):
        """The straight line from a to b, if it may be drawn (crossing other wires at right
        angles is fine)."""
        if a[0] != b[0] and a[1] != b[1]:
            return None
        if a == b:
            return None
        d = ((b[0] > a[0]) - (b[0] < a[0]), (b[1] > a[1]) - (b[1] < a[1]))
        if d == (-d_in[0], -d_in[1]) or (not free_start and d != d_in):
            return None
        if arrive_dir and d != arrive_dir:
            return None
        path = [a]
        node = a
        foreign_a = {m: k for m, k in self.use.get(a, {}).items() if m != net}
        if foreign_a and d != d_in:
            return None
        while node != b:
            nxt = (node[0] + d[0], node[1] + d[1])
            if not self.free_for(nxt, net) or nxt in own:
                return None
            if (min(node, nxt), max(node, nxt)) in self.edge:
                return None
            nuse = {m: k for m, k in self.use.get(nxt, {}).items() if m != net}
            if nuse:
                if nxt == b:
                    return None
                kind = "H" if d[0] else "V"
                if any(k != ("V" if kind == "H" else "H") for k in nuse.values()):
                    return None
            path.append(nxt)
            node = nxt
        return path

    def commit(self, net, path):
        for a, b in zip(path, path[1:]):
            self.edge[(min(a, b), max(a, b))] = net
        for k, node in enumerate(path):
            u = self.use.setdefault(node, {})
            if 0 < k < len(path) - 1:
                a, b = path[k - 1], path[k + 1]
                if a[1] == b[1]:
                    kind = "H"
                elif a[0] == b[0]:
                    kind = "V"
                else:
                    kind = "B"
            else:
                kind = "B"
            if net in u and u[net] != kind:
                kind = "B"
            u[net] = kind

    def route_net(self, net, src, tgts, opt):
        chip = self.chip
        s = pin_node(src)
        sdir = (src.outward, 0)
        tree = {}   # node -> (wire index in net list, segment index)
        out = []
        # targets sorted by distance
        tgts = sorted(tgts, key=lambda t: abs(pin_node(t)[0] - s[0]) + abs(pin_node(t)[1] - s[1]))
        rail = gi(opt["rail"]) if "rail" in opt else None
        hrail = gi(opt["hrail"]) if "hrail" in opt else None
        if hrail is not None:
            # a horizontal rail at y = hrail from the source to the farthest target
            far = max([t for t in tgts if t in opt.get("on_rail", tgts)], key=lambda t: abs(pin_node(t)[0] - s[0]))
            tgts.remove(far)
            tgts.insert(0, far)
            fx = pin_node(far)[0] + far.outward * (STUB + 2)
            sx = s[0] + src.outward * (STUB + 1)
            opt = dict(opt, via=[(sx * G, hrail * G), (fx * G, hrail * G)] + list(opt.get("via", [])))
        on_rail = [t for t in tgts if t in (opt.get("on_rail") or tgts)]
        if "rail" in opt:
            # a vertical rail at x = rail from the source's height down (or up) to the
            # farthest target; the other targets branch off it
            far = max(on_rail, key=lambda t: abs(pin_node(t)[1] - s[1]))
            tgts.remove(far)
            tgts.insert(0, far)
            rx = gi(opt["rail"])
            opt = dict(opt, via=[(rx * G, s[1] * G), (rx * G, pin_node(far)[1] * G)] + list(opt.get("via", [])))
        if opt.get("first") is not None:
            tgts.remove(opt["first"])
            tgts.insert(0, opt["first"])
        for ti, t in enumerate(tgts):
            tn = pin_node(t)
            tdir_in = (-t.outward, 0)  # direction of travel when arriving at the target
            if ti == 0:
                via = [((gi(x), gi(y))) for x, y in opt.get("via", [])]
                pts = [s] + via + [tn]
                path = [s]
                d0 = sdir
                for k in range(len(pts) - 1):
                    a, b = pts[k], pts[k + 1]
                    final = k == len(pts) - 2

                    def goal(node, d=None, b=b, final=final):
                        if node == "h":
                            return lambda q: abs(q[0] - b[0]) + abs(q[1] - b[1])
                        return node == b and (not final or d == tdir_in)
                    seg = self.straight(net, a, b, d0, k > 0, final and tdir_in, set(path[:-1])) if via else None
                    if seg is None:
                        seg = self.astar(net, a, d0, goal, set(path[:-1]), free_start=k > 0)
                    if seg is None:
                        self.fail(src, t, net)
                        return []
                    path += seg[1:]
                    d0 = (seg[-1][0] - seg[-2][0], seg[-1][1] - seg[-2][1])
                self.commit(net, path)
                out.append((t, "trunk", path, None))
                self._index(tree, len(out) - 1, path, 0)
            else:
                start = tn
                bdir = (t.outward, 0)
                path = self.tap(net, t, tree, s, opt)
                if path is not None:
                    self.commit(net, path)
                    parent, segi = tree[path[0]]
                    out.append((t, "branch", path, (parent, segi)))
                    self._index(tree, len(out) - 1, path, 1)
                    continue

                def goal(node, d=None):
                    if node == "h":
                        tx0 = min(q[0] for q in tree); tx1 = max(q[0] for q in tree)
                        ty0 = min(q[1] for q in tree); ty1 = max(q[1] for q in tree)
                        return lambda q: max(tx0 - q[0], 0, q[0] - tx1) + max(ty0 - q[1], 0, q[1] - ty1)
                    return (node in tree and node != s and node not in tgt_nodes
                            and (rail is None or t not in on_rail or node[0] == rail)
                            and (hrail is None or t not in on_rail or node[1] == hrail)
                            and not any(m != net for m in self.use.get(node, {})))
                tgt_nodes = {pin_node(x) for x in tgts}
                path = self.astar(net, start, bdir, goal, set(tree))
                if path is None:
                    self.fail(src, t, net)
                    continue
                path = path[::-1]  # junction ... target
                self.commit(net, path)
                parent, segi = tree[path[0]]
                out.append((t, "branch", path, (parent, segi)))
                self._index(tree, len(out) - 1, path, 1)
        return [(net, src, t, kind, path, link) for t, kind, path, link in out]

    def tap(self, net, t, tree, s, opt):
        """From a target along the rail and the lane floorplan.py gave the net, to where
        they meet the wire that is already there. None: there is no such way."""
        rail, lane = opt.get("tap", {}).get((t.owner, t.pin_id), (None, None))
        if rail is None:
            return None
        at = pin_node(t)
        d = (t.outward, 0)
        path = [at]
        ends = [q for q in tree if q[0] == rail]
        stops = [(rail, at[1])]
        if stops[0] not in tree:
            if ends:
                stops.append(min(ends, key=lambda q: abs(q[1] - at[1])))
            elif lane is not None:
                on_lane = [q for q in tree if q[1] == lane]
                first = opt.get("first rail")
                near = [q for q in tree if q[0] == first]
                stops.append((rail, lane))
                if on_lane:
                    stops.append(min(on_lane, key=lambda q: abs(q[0] - rail)))
                elif near:      # the wire does not reach down to the lane yet
                    stops += [(first, lane), min(near, key=lambda q: abs(q[1] - lane))]
                else:
                    return None
            else:
                return None
        for stop in stops:
            if stop == path[-1]:
                continue
            part = self.straight(net, path[-1], stop, d, len(path) > 1, None, set(path[:-1]))
            if part is None:
                return None
            path += part[1:]
            d = (path[-1][0] - path[-2][0], path[-1][1] - path[-2][1])
        # the first point of the way that is already part of the wire is the junction
        for k in range(1, len(path)):
            if path[k] in tree:
                path = path[:k + 1]
                break
        if path[-1] not in tree or path[-1] == s:
            return None
        if any(m != net for m in self.use.get(path[-1], {})):
            return None
        return path[::-1]

    @staticmethod
    def _index(tree, wire_i, path, first_point_index):
        corners = corner_indices(path)
        seg = 0
        cset = set(corners)
        for k, node in enumerate(path):
            if node not in tree:
                tree[node] = (wire_i, seg)
            if k in cset:
                seg += 1


def corner_indices(path):
    out = []
    for k in range(1, len(path) - 1):
        a, b, c = path[k - 1], path[k], path[k + 1]
        if (b[0] - a[0], b[1] - a[1]) != (c[0] - b[0], c[1] - b[1]):
            out.append(k)
    return out


# ---------------------------------------------------------------------------------------
# Writing the files
# ---------------------------------------------------------------------------------------

def v2(x, y):
    return {"x": round(x, 4), "y": round(y, 4)}


def build_chip(chip, library, route=True):
    """Routes the chip and returns its JSON description (a dict). route=False: the wires
    go straight from pin to pin (enough for simulating)."""
    if route:
        order = None
        best = None
        for attempt in range(5):
            router = Router(chip)
            routed = router.route_all(order)
            if best is None or len(router.failures) < len(best[1].failures):
                best = (routed, router)
            if not router.failures:
                break
            # route the nets that did not fit first, and try again
            first = list(dict.fromkeys(router.failed_nets))
            order = first + [n for n in (order or range(len(chip.nets))) if n not in first]
        routed, router = best
        for f in router.failures:
            print("  !!", f)
        if router.failures and STRICT:
            raise RuntimeError("; ".join(router.failures))
    else:
        routed = [(n, src, t, "trunk", [pin_node(src), pin_node(t)], None)
                  for n, (src, tgts, opt) in enumerate(chip.nets) for t in tgts]
    wires = []
    net_wire_index = {}
    for net, src, tgt, kind, path, link in routed:
        corners = corner_indices(path)
        if kind == "trunk":
            pts = [v2(0, 0)] + [v2(path[k][0] * G, path[k][1] * G) for k in corners] + [v2(0, 0)]
            true_y_fix(pts, src, True)
            true_y_fix(pts, tgt, False)
            w = {"SourcePinAddress": {"PinID": src.pin_id, "PinOwnerID": src.owner},
                 "TargetPinAddress": {"PinID": tgt.pin_id, "PinOwnerID": tgt.owner},
                 "ConnectionType": 0, "ConnectedWireIndex": -1, "ConnectedWireSegmentIndex": -1, "Points": pts}
        else:
            parent, segi = link
            j = path[0]
            pts = [v2(j[0] * G, j[1] * G)] + [v2(path[k][0] * G, path[k][1] * G) for k in corners] + [v2(0, 0)]
            true_y_fix(pts, tgt, False)
            w = {"SourcePinAddress": {"PinID": src.pin_id, "PinOwnerID": src.owner},
                 "TargetPinAddress": {"PinID": tgt.pin_id, "PinOwnerID": tgt.owner},
                 "ConnectionType": 1, "ConnectedWireIndex": net_wire_index[(net, parent)],
                 "ConnectedWireSegmentIndex": segi, "Points": pts}
        local_i = sum(1 for k in net_wire_index if k[0] == net)
        net_wire_index[(net, local_i)] = len(wires)
        wires.append(w)

    d = chip.desc()
    sub = []
    for p in chip.parts:
        info = []
        if p.desc.type not in ():
            info = [{"PinColour": 0, "PinID": o[1]} for o in p.desc.outs]
        s = {"Name": p.desc.name, "ID": p.id, "Label": p.label, "Position": v2(p.x, p.y),
             "OutputPinColourInfo": info, "MirrorX": p.mirror, "MirrorY": False, "InternalData": p.internal}
        if p.rom_file:
            s["RomFile"] = p.rom_file
            if p.rom_start:
                s["RomFileStart"] = p.rom_start
        sub.append(s)

    def pin(p):
        return {"Name": p.name, "ID": p.id, "Position": v2(p.x, p.y), "BitCount": p.bits,
                "Colour": p.colour, "ValueDisplayMode": p.display}

    out = {
        "DLSVersion": "2.1.6",
        "Name": chip.name,
        "NameLocation": chip.name_loc,
        "ChipType": 0,
        "CacheMode": chip.cache_mode,
        "Size": v2(*d.size),
        "Colour": {"r": chip.colour[0], "g": chip.colour[1], "b": chip.colour[2], "a": 1},
        "InputPins": [pin(p) for p in chip.ins],
        "OutputPins": [pin(p) for p in chip.outs],
        "SubChips": sub,
        "Wires": wires,
        "Displays": [{"SubChipID": i, "Position": v2(x, y), "Scale": s} for i, x, y, s in chip.displays] or None,
    }
    return out


class Project:
    def __init__(self, name, steps_per_second=20, startup=None):
        self.name = name
        self.chips = []         # Chip objects, parts first
        self.descs = dict(BUILTIN)
        self.steps_per_second = steps_per_second
        self.startup = startup
        self.collections = []   # (name, [chip names])
        self.programs = {}      # file name -> text

    def add(self, chip):
        self.chips.append(chip)
        d = chip.desc()
        self.descs[chip.name] = d
        return d

    def write(self, folder):
        chips_dir = os.path.join(folder, "Chips")
        os.makedirs(chips_dir, exist_ok=True)
        for f in os.listdir(chips_dir):
            os.remove(os.path.join(chips_dir, f))
        built = {}
        for chip in self.chips:
            print("  ", chip.name, flush=True)
            j = build_chip(chip, self.descs)
            built[chip.name] = j
            with open(os.path.join(chips_dir, chip.name + ".json"), "w") as fh:
                json.dump(j, fh, indent=2, ensure_ascii=False)
        names = [c.name for c in self.chips]
        project = {
            "ProjectName": self.name,
            "DLSVersion_LastSaved": "2.1.6",
            "DLSVersion_EarliestCompatible": "2.0.0",
            "CreationTime": "2026-12-11T00:00:00.000",
            "LastSaveTime": "2026-12-11T00:00:00.000",
            "Prefs_MainPinNamesDisplayMode": 1,
            "Prefs_ChipPinNamesDisplayMode": 1,
            "Prefs_GridDisplayMode": 0,
            "Prefs_Snapping": 0,
            "Prefs_StraightWires": 0,
            "Prefs_SimPaused": False,
            "Prefs_SimTargetStepsPerSecond": self.steps_per_second,
            "Prefs_SimStepsPerClockTick": 1,
            "Prefs_SimOwnClockSpeed": True,
            "AllCustomChipNames": names,
            "StarredList": [{"Name": "IN/OUT", "IsCollection": True}, {"Name": "NAND", "IsCollection": False}]
                           + [{"Name": c, "IsCollection": True} for c, _ in self.collections],
            "ChipCollections": [
                {"Chips": ["NAND", "CLOCK", "PULSE", "KEY", "3-STATE BUFFER"], "IsToggledOpen": False, "Name": "BASIC"},
                {"Chips": ["IN-1", "IN-4", "IN-8", "OUT-1", "OUT-4", "OUT-8"], "IsToggledOpen": False, "Name": "IN/OUT"},
                {"Chips": ["1-4BIT", "1-8BIT", "4-8BIT", "4-1BIT", "8-4BIT", "8-1BIT"], "IsToggledOpen": False, "Name": "MERGE/SPLIT"},
                {"Chips": ["BUS-1", "BUS-4", "BUS-8"], "IsToggledOpen": False, "Name": "BUS"},
                {"Chips": ["7-SEGMENT", "DOT DISPLAY", "RGB DISPLAY", "RGB DISPLAY 64", "LED"], "IsToggledOpen": False, "Name": "DISPLAY"},
                {"Chips": ["ROM 256×16"], "IsToggledOpen": False, "Name": "MEMORY"},
                {"Chips": ["BUZZER"], "IsToggledOpen": False, "Name": "AUDIO"},
                {"Chips": ["PORT"], "IsToggledOpen": False, "Name": "PROGRAMS"},
            ] + [{"Chips": list(cs), "IsToggledOpen": False, "Name": c} for c, cs in self.collections],
            "StartupChipName": self.startup or names[-1],
        }
        with open(os.path.join(folder, "ProjectDescription.json"), "w") as fh:
            json.dump(project, fh, indent=2, ensure_ascii=False)
        if self.programs:
            pdir = os.path.join(folder, "Programs")
            os.makedirs(pdir, exist_ok=True)
            for f, text in self.programs.items():
                with open(os.path.join(pdir, f), "w") as fh:
                    fh.write(text)
        return built
