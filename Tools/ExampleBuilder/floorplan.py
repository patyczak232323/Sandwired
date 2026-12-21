"""Spacing and wiring for chips made of bigger blocks.

The author says roughly where the blocks go: which column (blocks with about the same x) and
in what order from top to bottom. `tidy(chip)` then does what one does by hand with a ruler:
it spaces the columns so that all the wires fit between them, lines the pins up with what
they are connected to, and gives every signal a lane of its own:

- between two columns is a channel; every signal used there runs down it on its own rail,
  and the blocks tap the rail;
- a signal needed further away goes along a lane below the blocks (the bus at the bottom)
  and up the channel where it is needed.
"""

import math

from rw import G, STUB, pin_node

GAP = 5          # grid steps between two blocks of a column
MARGIN = STUB + 2


def snap(v):
    return round(v / G)


def tidy(chip, column_step=1.3, spread=True, keep_pin_order=False):
    parts = {q.id: q for q in chip.parts}
    pins = {q.id: q for q in chip.ins + chip.outs}
    descs = {}

    # ---- columns ----
    columns = []
    for q in sorted(chip.parts, key=lambda q: q.x):
        if columns and q.x - columns[-1][0].x < column_step:
            columns[-1].append(q)
        else:
            columns.append([q])
    for col in columns:
        col.sort(key=lambda q: -q.y)
    col_of = {q.id: k for k, col in enumerate(columns) for q in col}

    def fresh(ref):
        """The pin again, at its present position."""
        if ref.owner in pins:
            return pins[ref.owner].ref
        part = parts[ref.owner]
        side = part.desc.outs if ref.is_source else part.desc.ins
        return part[next(q[0] for q in side if q[1] == ref.pin_id)]

    # ---- heights ----
    # Blocks are stacked with a small gap and then moved towards the middle of what they
    # are connected to.
    def stack(items, want, half, gap):
        """Positions close to `want` (descending) that keep the distances."""
        n = len(items)
        y = list(want)
        for _ in range(60):
            moved = False
            for i in range(n - 1):
                need = half[i] + half[i + 1] + gap
                have = y[i] - y[i + 1]
                if have < need - 1e-9:
                    push = (need - have) / 2
                    y[i] += push
                    y[i + 1] -= push
                    moved = True
            if not moved:
                break
        for i in range(n - 1):
            need = half[i] + half[i + 1] + gap
            if y[i] - y[i + 1] < need - 1e-9:
                y[i + 1] = y[i] - need
        return y

    for col in columns:
        half = [q.desc.size[1] / 2 for q in col]
        total = sum(2 * h for h in half) + G * GAP * (len(col) - 1)
        y = total / 2
        for q, h in zip(col, half):
            q.y = y - h
            y -= 2 * h + G * GAP

    def neighbours(owner_ids):
        """For every net end in owner_ids: (own offset from the block's middle, other y)."""
        out = {}
        for src, tgts, _ in chip.nets:
            ends = [src] + tgts
            for a in ends:
                if a.owner not in owner_ids:
                    continue
                others = [b for b in ends if b.owner != a.owner]
                if a is not src:
                    others = [src]
                for b in others:
                    out.setdefault(a.owner, []).append((a, b))
        return out

    if spread:
        for sweep in range(6):
            order = range(len(columns)) if sweep % 2 == 0 else range(len(columns) - 1, -1, -1)
            for k in order:
                col = columns[k]
                near = neighbours({q.id for q in col})
                want = []
                for q in col:
                    d = [fresh(b).pos[1] - (fresh(a).pos[1] - q.y) for a, b in near.get(q.id, []) if b.owner in parts]
                    want.append(sum(d) / len(d) if d else q.y)
                # the blocks keep the order the author gave them
                for i in range(1, len(want)):
                    want[i] = min(want[i], want[i - 1])
                ys = stack(col, want, [q.desc.size[1] / 2 for q in col], G * GAP)
                for q, yy in zip(col, ys):
                    q.y = snap(yy) * G
    for col in columns:
        for q in col:
            q.y = snap(q.y) * G
        for a, b in zip(col, col[1:]):
            limit = a.y - a.desc.size[1] / 2 - b.desc.size[1] / 2 - G * GAP
            if b.y > limit + 1e-9:
                b.y = math.floor(limit / G + 1e-6) * G

    # ---- the pins of the chip itself ----
    def place_pins(side):
        near = neighbours({q.id for q in side})
        want = {}
        for q in side:
            d = [fresh(b).pos[1] for a, b in near.get(q.id, [])]
            want[q.id] = sum(d) / len(d) if d else q.y
        items = sorted(side, key=lambda q: -q.y) if keep_pin_order else sorted(side, key=lambda q: -want[q.id])
        w = [want[q.id] for q in items]
        for i in range(1, len(w)):
            w[i] = min(w[i], w[i - 1])
        ys = stack(items, w, [0.5 if q.bits == 8 else 0.3125 for q in items], 0.125)
        prev = None
        for q, yy in zip(items, ys):
            j = snap(yy)
            need = {(1, 1): 6, (1, 8): 7, (8, 1): 7, (8, 8): 9}
            if prev is not None:
                j = min(j, prev[0] - need.get((prev[1], q.bits), 9))
            q.y = j * G
            prev = (j, q.bits)

    place_pins(chip.ins)
    place_pins(chip.outs)

    # ---- channels ----
    n = len(columns)
    channel_nets = [[] for _ in range(n + 1)]
    plan = []
    for k, (src, tgts, _) in enumerate(chip.nets):
        s_ch = 0 if src.owner in pins else col_of[src.owner] + 1
        t_ch = [n if t.owner in pins else col_of[t.owner] for t in tgts]
        used = sorted(set([s_ch] + t_ch))
        plan.append((s_ch, t_ch, used))
        for ch in used:
            channel_nets[ch].append(k)

    def order_rails(ch):
        """The rails of a channel from left to right, and the wires that would lie on top
        of each other: [(net on the left, net on the right, row)]."""
        nets = channel_nets[ch]
        left, right, down, up = {}, {}, {}, {}
        for k in nets:
            src, tgts, _ = chip.nets[k]
            s_ch, t_ch, _ = plan[k]
            if s_ch == ch:
                y = pin_y(fresh(src))
                left[y] = k
                up[k] = y
            ys = []
            for t, tc in zip(tgts, t_ch):
                if tc == ch:
                    y = pin_y(fresh(t))
                    right[y] = k
                    ys.append(y)
            down[k] = sum(ys) / len(ys) if ys else -10000
        pairs = [(left[y], right[y], y) for y in left if y in right and left[y] != right[y]]
        after = {k: set() for k in nets}     # rails that must be left of this one
        for a, b, _ in pairs:
            after[b].add(a)

        def middle(k):
            u = up.get(k, -10000)
            # signals that go up turn first at the top, the ones that go down at the bottom
            return (0, -u) if down[k] < u else (1, u)
        order = []
        placed = set()
        todo = sorted(nets, key=middle)
        while todo:
            free = [k for k in todo if after[k] <= placed]
            pick = free[0] if free else min(todo, key=lambda k: len(after[k] - placed))
            order.append(pick)
            placed.add(pick)
            todo.remove(pick)
        at = {k: i for i, k in enumerate(order)}
        return order, [(a, b, y) for a, b, y in pairs if at[a] > at[b]]

    # two rails can each want to be left of the other: then a block (or a pin of the chip)
    # has to move a little, so that their wires are not in the same row
    def movable(k, right_side, ch):
        src, tgts, _ = chip.nets[k]
        s_ch, t_ch, _ = plan[k]
        return [t.owner for t, tc in zip(tgts, t_ch) if tc == ch] if right_side else [src.owner]

    def fits(owner):
        if owner in parts:
            col = columns[col_of[owner]]
            return all(a.y - b.y >= a.desc.size[1] / 2 + b.desc.size[1] / 2 + G * (GAP - 1) - 1e-9 for a, b in zip(col, col[1:]))
        side = chip.ins if pins[owner] in chip.ins else chip.outs
        q = pins[owner]
        need = {(1, 1): 6, (1, 8): 7, (8, 1): 7, (8, 8): 9}
        return all(q is r or abs(snap(q.y) - snap(r.y)) >= need.get((q.bits, r.bits), 9) for r in side)

    def touched(owner):
        if owner in parts:
            return (col_of[owner], col_of[owner] + 1)
        return (0,) if pins[owner] in chip.ins else (n,)

    clashes = [len(order_rails(ch)[1]) for ch in range(n + 1)]
    for _ in range(200):
        if not any(clashes):
            break
        best = None
        for ch in range(n + 1):
            if not clashes[ch]:
                continue
            owners = {o for a, b, _ in order_rails(ch)[1] for o in movable(a, False, ch) + movable(b, True, ch)}
            for o in sorted(owners):
                q = parts.get(o) or pins[o]
                y0 = q.y
                for step in (1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6, -6, 8, -8, 11, -11, 15, -15):
                    q.y = y0 + step * G
                    if fits(o):
                        now = {c: len(order_rails(c)[1]) for c in touched(o)}
                        gain = sum(clashes[c] - v for c, v in now.items())
                        if gain > 0 and (best is None or (gain, -abs(step)) > best[0]):
                            best = ((gain, -abs(step)), o, q.y, now)
                    q.y = y0
        if best is None:
            break
        _, o, yy, now = best
        (parts.get(o) or pins[o]).y = yy
        for c, v in now.items():
            clashes[c] = v
    chip.clashes = sum(clashes)

    rail = {}
    counts = []
    for ch in range(n + 1):
        # a wire that goes straight across needs no rail
        lanes = []
        for k in order_rails(ch)[0]:
            src, tgts, _ = chip.nets[k]
            s_ch, t_ch, used = plan[k]
            here = [t for t, tc in zip(tgts, t_ch) if tc == ch]
            straight = (used == [ch] and len(here) == 1 and pin_y(fresh(src)) == pin_y(fresh(here[0])))
            if not straight:
                lanes.append(k)
        for i, k in enumerate(lanes):
            rail[(ch, k)] = i
        counts.append(len(lanes))

    # ---- x positions ----
    x = 0
    rail_x = {}
    ins_x = None
    for ch in range(n + 1):
        if ch == 0:
            wide = any(q.bits == 8 for q in chip.ins)
            ins_x = -((9 if wide else 6) + MARGIN)
        width = max(4, 2 * counts[ch])
        for (c2, k), i in rail.items():
            if c2 == ch:
                rail_x[(ch, k)] = x + 2 * i
        x += width
        if ch < n:
            col = columns[ch]
            w = max(math.ceil(q.desc.size[0] / G - 1e-6) for q in col)
            w += w % 2
            cx = x + MARGIN + w // 2
            for q in col:
                q.x = cx * G
                half = (q.desc.size[0] / 2 + 0.01) / G
                if abs(half - round(half)) > 0.3:
                    q.x += G / 2
            x = cx + w // 2 + MARGIN + 1
    out_x = x + MARGIN
    for q in chip.ins:
        q.x = ins_x * G - (0 if any(r.bits == 8 for r in chip.ins) and q.bits == 8 else 0)
        if q.bits != 8 and any(r.bits == 8 for r in chip.ins):
            q.x = ins_x * G
    for q in chip.outs:
        q.x = (out_x + (9 if q.bits == 8 else 6)) * G

    # ---- the bus lanes at the bottom ----
    low = min([snap(q.bottom) for q in chip.parts] + [snap(q.y) for q in chip.ins + chip.outs]) - 6
    far = [k for k in range(len(chip.nets)) if len(plan[k][2]) > 1]

    def reach(k):
        xs = [rail_x.get((ch, k), 0) for ch in plan[k][2]]
        return max(xs) - min(xs)
    far.sort(key=reach)
    lane = {k: low - 2 * i for i, k in enumerate(far)}

    # ---- tell the router ----
    for k, (src, tgts, opt) in enumerate(chip.nets):
        s_ch, t_ch, used = plan[k]
        new_src = fresh(src)
        new = [fresh(t) for t in tgts]
        sy = pin_y(new_src)
        opt.clear()
        at = sorted(range(len(new)), key=lambda i: (t_ch[i] != s_ch, abs(t_ch[i] - s_ch), abs(pin_y(new[i]) - sy)))
        first = at[0]
        ty = pin_y(new[first])
        rs = rail_x.get((s_ch, k))
        if rs is not None:
            if t_ch[first] == s_ch:
                opt["via"] = [(rs * G, sy * G), (rs * G, ty * G)]
            else:
                rt = rail_x[(t_ch[first], k)]
                opt["via"] = [(rs * G, sy * G), (rs * G, lane[k] * G), (rt * G, lane[k] * G), (rt * G, ty * G)]
            opt["via"] = [q for i, q in enumerate(opt["via"]) if i == 0 or q != opt["via"][i - 1]]
        opt["first"] = new[first]
        opt["first rail"] = rs
        opt["tap"] = {i: (rail_x.get((t_ch[i], k)), lane.get(k)) for i in range(len(new))}
        opt["tap"] = {(new[i].owner, new[i].pin_id): v for i, v in opt["tap"].items()}
        chip.nets[k] = (new_src, new, opt)
    for d in chip.displays:
        pass
    return chip


def pin_y(ref):
    return pin_node(ref)[1]
