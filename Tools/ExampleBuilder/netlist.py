"""Flattens a chip of a project down to NAND gates, to simulate and count it without the game."""

import rw

T = rw.ChipType


class Flat:
    def __init__(self, project, top):
        self.chips = {c.name: c for c in project.chips}
        self.parent = []
        self.nands = []         # (a, b, out)
        self.names = {}         # "path/of/chip.PIN" -> list of nets, bit 0 first
        self.devices = []       # (type, part, {pin: nets})
        self.count = {}
        self.pins = {}
        self._chip(self.chips[top], "", None)
        root = [self.find(i) for i in range(len(self.parent))]
        index = {}
        self.net = [index.setdefault(r, len(index)) for r in root]
        self.n = len(index)
        self.nands = [(self.net[a], self.net[b], self.net[o]) for a, b, o in self.nands]
        fix = lambda ns: [self.net[i] for i in ns]
        self.names = {k: fix(v) for k, v in self.names.items()}
        self.devices = [(t, part, {k: fix(v) for k, v in pins.items()}) for t, part, pins in self.devices]

    def find(self, i):
        while self.parent[i] != i:
            self.parent[i] = self.parent[self.parent[i]]
            i = self.parent[i]
        return i

    def new(self, bits):
        s = len(self.parent)
        self.parent += range(s, s + bits)
        return list(range(s, s + bits))

    def join(self, a, b):
        for x, y in zip(a, b):
            self.parent[self.find(x)] = self.find(y)

    def _chip(self, chip, path, outer):
        """outer: pin id -> nets of the chip that uses this one."""
        nets = {}
        for q in chip.ins + chip.outs:
            nets[(q.id, 0)] = outer[q.id] if outer else self.new(q.bits)
            self.names[f"{path}.{q.name}"] = nets[(q.id, 0)]
            if not outer:
                self.pins[q.name] = nets[(q.id, 0)]
        for part in chip.parts:
            for _, pid, bits in part.desc.ins + part.desc.outs:
                nets[(part.id, pid)] = self.new(bits)
        for src, tgts, _ in chip.nets:
            for t in tgts:
                self.join(nets[(src.owner, src.pin_id)], nets[(t.owner, t.pin_id)])
        for part in chip.parts:
            d = part.desc
            get = lambda pins: [nets[(part.id, q[1])] for q in pins]
            if d.type == T.Nand:
                (a,), (b,) = get(d.ins)
                self.nands.append((a, b, get(d.outs)[0][0]))
            elif d.type in (T.Merge_1To4, T.Merge_1To8, T.Merge_4To8, T.Split_4To1, T.Split_8To4, T.Split_8To1):
                # the first pin is the top one: the highest bits
                a = [n for q in reversed(get(d.ins)) for n in q]
                b = [n for q in reversed(get(d.outs)) for n in q]
                self.join(a, b)
            elif d.type == T.Custom:
                sub = f"{path}/{part.label or d.name}#{part.id}"
                self.count[d.name] = self.count.get(d.name, 0) + 1
                self._chip(self.chips[d.name], sub, {q[1]: nets[(part.id, q[1])] for q in d.ins + d.outs})
            else:
                self.devices.append((d.type, part, {q[0]: nets[(part.id, q[1])] for q in d.ins + d.outs}))
