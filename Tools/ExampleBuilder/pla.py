"""Chips that turn a list of conditions into control lines, drawn as a small PLA.

The real Z80 decodes its instructions with a programmable logic array: a block where the
inputs run down as rails, a row of gates picks the combinations that matter, and the rows
that belong to one output are added up. `pla(...)` draws that block from equations such as

    ("WR", "M1 PUSH | M2 PUSH | M1 BCDE !D0")

("WR is 1 in step 1 or 2 of PUSH, and in step 1 of LD (BC),A, where D0 is 0"). Each row is a
NAND of its inputs; the rows of an output meet in one wide NAND, which is an OR of them.
"""

from rw import Chip, G

WIDE = [2, 3, 4, 6, 8, 12, 16]


def terms(equation):
    """The product terms, as lists of inputs. There is no 5-input gate: the last input is
    then connected twice."""
    out = [t.split() for t in equation.split("|")]
    return [t + t[-1:] if len(t) == 5 else t for t in out]


def used_inputs(equations):
    """Every input the equations use, in the order they are first mentioned."""
    seen = []
    for _, eq in equations:
        for t in terms(eq):
            for lit in t:
                n = lit.lstrip("!")
                if n not in seen:
                    seen.append(n)
    return seen


def gate_name(n):
    return {1: "NOT", 2: "NAND"}.get(n, f"NAND {n}")


def gate_height(n):
    return 0.375 if n == 1 else 0.25 * n


def pla(p, name, equations, colour="decode", order=None, names=None, colours=None, width=None, rail_pitch=None):
    names = names or {}
    colours = colours or {}
    label = lambda n: names.get(n, n)
    ins = used_inputs(equations)
    assert not {n for n, _ in equations} & set(ins), f"{name}: an output is used inside"
    if order:
        rank = {n: i for i, n in enumerate(order)}
        ins.sort(key=lambda n: rank.get(n, 10000))
    c = Chip(name, colour, width=width)

    # ---- the rows: one gate for every product term, grouped by output ----
    # (gate, its literals, y); pins of gates sit on odd grid lines and the inputs on even
    # ones, so a tap of a rail never lies on top of an input coming in
    rows = []
    bands = []
    y = 0.0
    prev_h = 0.0
    for out, eq in equations:
        ts = terms(eq)
        band = []
        y -= 0.25
        for t in ts:
            h = gate_height(len(t))
            y -= prev_h / 2 + h / 2 + 0.25
            k = round(y / G)
            odd = len(t) % 2 == 1        # a gate with a pin on its middle line
            if (k % 2 == 1) != odd:
                k -= 1
            y = k * G
            band.append((t, y))
            prev_h = h
        bands.append((out, band))
        rows += band
    top, bottom = rows[0][1], rows[-1][1]

    # ---- the inputs, spread along the left side ----
    pos = set()
    neg = set()
    for t, _ in rows:
        for lit in t:
            (neg if lit[0] == "!" else pos).add(lit.lstrip("!"))
    need = [1.0 if n in neg and n in pos else 0.75 for n in ins]
    total = sum(need)
    span = max(top - bottom, total)
    slack = (span - total) / max(1, len(ins))
    pitch = rail_pitch or (0.25 if len(pos) + len(neg) > 16 else 0.5)
    x_pin = 0.0
    x_not = 2.25
    x_rail = 3.5
    centre = (top + bottom) / 2
    yy = centre + span / 2
    rails = {}
    refs = {}
    x = x_rail
    for n, h in zip(ins, need):
        yk = round((yy - h / 2) / 0.25) * 0.25
        yy -= h + slack
        refs[n] = c.input(label(n), x_pin, yk, colour=colours.get(n, "red"))
        if n in pos:
            rails[n] = x
            x += pitch
        if n in neg:
            inv = c.add(p.descs["NOT"], x_not, yk - (0.5 if n in pos else 0.0))
            refs["!" + n] = inv["OUT"]
            rails["!" + n] = x
            refs["not " + n] = inv["IN"]
            x += pitch
    x_gate = x + 1.5
    x_gate = round(x_gate / 0.25) * 0.25

    taps = {k: [] for k in rails}
    lanes = max([len(b) for _, b in bands])
    x_or = x_gate + 1.75 + lanes * 0.25 + 0.75
    x_or = round(x_or / 0.25) * 0.25
    x_out = x_or + 3.0
    for out, band in bands:
        gates = []
        for t, y in band:
            if len(band) == 1 and len(t) > 1:
                g = c.add(p.descs["AND" if len(t) == 2 else f"AND {len(t)}"], x_gate, y)
            else:
                g = c.add(p.descs[gate_name(len(t))], x_gate, y)
            for lit, pin in zip(t, g.desc.ins):
                taps[lit].append(g[pin[0]])
            gates.append(g)
        mid = (band[0][1] + band[-1][1]) / 2
        if len(gates) == 1:
            g = gates[0]
            assert len(band[0][0]) > 1, f"{name}: {out} is just a wire"
            o = c.output(label(out), x_out, g.out().pos[1])
            c.wire(g.out(), o)
            continue
        size = next(s for s in WIDE if s >= len(gates))
        k = round(mid / G)
        if k % 2:
            k += 1
        wide = c.add(p.descs[gate_name(size)], x_or, k * G)
        pins = [wide[q[0]] for q in wide.desc.ins]
        extra = size - len(gates)
        # inputs left over are tied to the neighbouring one
        pairs = []
        k = 0
        for i, g in enumerate(gates):
            pairs.append((g.out(), pins[k]))
            k += 1
            if i < extra:
                pairs.append((g.out(), pins[k]))
                k += 1
        firsts = []
        ties = []
        seen = set()
        for s, t in pairs:
            key = (s.owner, s.pin_id)
            (ties if key in seen else firsts).append((s, t))
            seen.add(key)
        c.bundle(firsts, x_gate + 0.75, x_or - 0.75)
        for s, t in ties:
            c.wire(s, t)
        o = c.output(label(out), x_out, wide.out().pos[1])
        c.wire(wide.out(), o)
    for n in ins:
        if n in neg and n not in pos:
            c.wire(refs[n], refs["not " + n])
        elif n in neg:
            c.wire(refs[n], *taps[n], refs["not " + n], rail=rails[n], on_rail=list(taps[n]))
        else:
            c.wire(refs[n], *taps[n], rail=rails[n])
        if n in neg:
            c.wire(refs["!" + n], *taps["!" + n], rail=rails["!" + n])
    for _, tgts, opt in c.nets:
        if "rail" in opt:       # a gate reaches the rail in a straight line
            opt["tap"] = {(t.owner, t.pin_id): (round(opt["rail"] / G), None) for t in tgts}
    return c


def evaluate(equations, values):
    """The outputs for given inputs (used to check a drawn PLA)."""
    out = {}
    for name, eq in equations:
        out[name] = int(any(all((not values[l[1:]]) if l[0] == "!" else values[l] for l in t) for t in terms(eq)))
    return out
