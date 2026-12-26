"""K2K: an 8-bit computer with 2 KB of ROM, 2 KB of RAM and an 8-bit input and output port.

    python3 k2k.py OUTPUT_FOLDER [program.asm]

Memory: 000-7FF ROM, 800-FFF RAM (the stack grows down from FFF).
Every instruction is two bytes: [oooo aaaa] [aaaaaaaa].
"""

import sys

import parts
import rw
import z80
from floorplan import tidy
from pla import pla

# ---- the instruction set ----

OPS = ["", "LDA", "STA", "ADD", "SUB", "AND", "OR", "XOR", "CMP", "JMP", "JZ", "JNZ", "JC", "CALL", "LDAX", "STAX"]
SUBS = ["NOP", "LDI", "ADDI", "SUBI", "ANDI", "ORI", "XORI", "CMPI", "INP", "OUTP", "TAX", "TXA", "INX", "SHR", "RET", "HLT"]


def assemble(source):
    """LDA addr / LDI n / IN / OUT / "LDA addr,X"; labels end in ':'; .equ NAME value."""
    lines, labels = [], {}
    for raw in source.split("\n"):
        line = raw.split(";")[0].strip()
        if line.startswith(".equ"):
            _, name, value = line.split()
            labels[name] = int(value, 0)
            continue
        while ":" in line:
            name, line = line.split(":", 1)
            labels[name.strip()] = len(lines) * 2
            line = line.strip()
        if line:
            p = line.split(None, 1)
            lines.append((p[0].upper(), p[1].strip() if len(p) > 1 else ""))
    out = []
    for op, arg in lines:
        op = {"IN": "INP", "OUT": "OUTP"}.get(op, op)
        if arg.upper().endswith(",X"):
            op, arg = op + "X", arg[:-2].strip()
        n = 0
        if arg:
            n = labels[arg] if arg in labels else int(arg, 0)
        if op in SUBS:
            assert 0 <= n <= 255, (op, arg)
            out += [SUBS.index(op), n]
        else:
            assert op in OPS and op and 0 <= n <= 0xFFF, (op, arg)
            out += [OPS.index(op) << 4 | n >> 8, n & 255]
    assert len(out) <= 2048, "program does not fit in 2 KB"
    return out


# ---- control equations ----

def bits(prefix, value, n):
    return " ".join(("" if value >> i & 1 else "!") + f"{prefix}{i}" for i in range(n - 1, -1, -1))


DECODE_OPS = [("G0", "!I7 !I6 !I5 !I4")] + [(OPS[k], " ".join(("" if k >> i & 1 else "!") + f"I{4 + i}" for i in (3, 2, 1, 0)))
                                            for k in range(1, 16)]
DECODE_SUB = [(SUBS[k], "G0 " + bits("I", k, 4)) for k in range(1, 16)]


def anyof(*names):
    return " | ".join(names)


GROUPS = [
    ("MEMOP", anyof("LDA", "STA", "ADD", "SUB", "AND", "OR", "XOR", "CMP", "LDAX", "STAX")),
    ("STORE", anyof("STA", "STAX")),
    ("INDEX", anyof("LDAX", "STAX")),
    ("READOP", anyof("LDA", "ADD", "SUB", "AND", "OR", "XOR", "CMP", "LDAX")),
    ("AMEM", anyof("LDA", "ADD", "SUB", "AND", "OR", "XOR", "LDAX")),
    ("AIMM", anyof("LDI", "ADDI", "SUBI", "ANDI", "ORI", "XORI", "INP", "TXA", "SHR")),
    ("JUMPS", anyof("JMP", "JZ", "JNZ", "JC")),
    ("ARITHI", anyof("ADDI", "SUBI", "CMPI")),
    ("ARITHM", anyof("ADD", "SUB", "CMP")),
    ("SUBF", anyof("SUBI", "CMPI", "SUB", "CMP")),
    ("BONLY", anyof("LDI", "LDA", "LDAX", "INP", "TXA", "SHR")),
    ("F1", anyof("ORI", "XORI", "OR", "XOR")),
    ("F0", anyof("ANDI", "XORI", "AND", "XOR")),
]

SIGNALS = [
    ("EA", "T4 MEMOP"),
    ("MARSP", "T4 RET | T5 CALL | T6 RET | T8 CALL"),
    ("MARLOAD", "T0 | T2 | T4 MEMOP | T4 RET | T5 CALL | T6 RET | T8 CALL"),
    ("OPLLOAD", "T3 | T5 RET"),
    ("PCINC", "T1 | T3"),
    ("PCLOAD", "T4 JMP | T4 JZ Z | T4 JNZ !Z | T4 JC C | T7 RET | T10 CALL"),
    ("SPDEC", "T4 CALL | T7 CALL"),
    ("SPINC", "T5 RET | T7 RET"),
    ("WSTEP", "T5 STORE | T6 CALL | T9 CALL"),
    ("PCLOUT", "T6 CALL | T7 CALL"),
    ("PCHOUT", "T8 CALL | T9 CALL | T10 CALL"),
    ("ALOAD", "T4 AIMM | T5 AMEM"),
    ("ZLOAD", "T4 AIMM | T4 CMPI | T5 AMEM | T5 CMP"),
    ("CLOAD", "T4 ARITHI | T4 SHR | T5 ARITHM"),
    ("XLOAD", "T4 TAX | T4 INX"),
    ("OUTLOAD", "T4 OUTP"),
    ("END", "T4 G0 !RET !HLT | T4 JUMPS | T5 READOP | T6 STORE | T7 RET | T10 CALL"),
    ("HOLD", "T4 HLT"),
]

NEXT_STATE = [("D0", "RESET | END")] + [
    (f"D{k}", f"T{k - 1} !END !RESET") for k in (1, 2, 3)] + [
    ("D4", "T3 !END !RESET | HOLD !RESET"),
    ("D5", "T4 !END !RESET !HOLD")] + [
    (f"D{k}", f"T{k - 1} !END !RESET") for k in range(6, 11)]


def table(name, equations):
    return lambda p: pla(p, name, equations)


def neat(f, **kw):
    return lambda p: tidy(f(p), **kw)


LET = "HGFEDCBA"  # pin letters of a split / merge, top to bottom (bit 7 first)


def sbit(split, i):
    return split[f"OUT {'ABCDEFGH'[i]}"]


def mbit(merge, i):
    return merge[f"IN {'ABCDEFGH'[i]}"]


class Draw:
    """A chip under construction: parts in columns (x), stacked from the top."""

    def __init__(self, p, name, colour):
        self.p = p
        self.c = rw.Chip(name, colour)
        self.y = {}
        self.iy = 0.0

    def add(self, kind, col, label="", h=None):
        d = self.p.descs[kind]
        height = h or d.size[1]
        y = self.y.get(col, 0.0) - height / 2
        y = round(y / 0.25) * 0.25
        self.y[col] = y - height / 2 - 0.5
        return self.c.add(d, col * 4.0, y, label=label)

    def inp(self, name, bits=1, colour="red"):
        self.iy -= 1.25
        return self.c.input(name, -5.0, self.iy, bits=bits, colour=colour)

    def mux8(self, col, a, b, sel, label=""):
        m = self.add("MUX 8", col, label)
        if a is not None:
            self.c.wire(a, m["A"])
        if b is not None:
            self.c.wire(b, m["B"])
        self.c.wire(sel, m["SEL"])
        return m

    def outs(self, col, pairs):
        for k, (name, src) in enumerate(pairs):
            o = self.c.output(name, col * 4.0, -k * 1.5, bits=src.bits)
            self.c.wire(src, o)


# ---- memory ----

def latch8(p):
    # One byte of RAM: eight latches that are open while EN is 1.
    c = rw.Chip("BYTE", "memory")
    d = c.input("D", -8.5, 5.0, bits=8)
    en = c.input("EN", -8.5, -5.25, colour="green")
    sd = c.add(p.descs["8-1BIT"], -5.75, 5.0)
    ls = [c.add(p.descs["D LATCH"], 1.5, 4.5 - i * 1.25) for i in range(8)]
    m = c.add(p.descs["1-8BIT"], 5.5, 0.0)
    q = c.output("Q", 8.5, 0.0, bits=8)
    c.wire(d, sd["IN"])
    c.bundle([(sd[f"OUT {LET[i]}"], ls[i]["D"]) for i in range(8)], -3.5, -1.5)
    c.wire(en, *[x["EN"] for x in ls], rail=-0.75)
    c.bundle([(ls[i]["Q"], m[f"IN {LET[i]}"]) for i in range(8)], 2.25, 4.5)
    c.wire(m["OUT"], q)
    return c


def ram_block(name, cell, lo_bit, extra=False):
    """Eight of the smaller memory, a DECODER 3 that picks the one written and a SELECT 8
    that picks the one read. lo_bit: the first of the three address bits used here.
    extra: the third of those bits is bit 8 and comes on its own pin, A8."""
    def make(p):
        c = rw.Chip(name, "memory", pitch=0.75)
        d = c.input("D", -14.0, 10.0, bits=8)
        addr = c.input("ADDRESS", -14.0, -8.25, bits=8)
        a8 = c.input("A8", -14.0, -10.0) if extra else None
        we = c.input("WRITE", -14.0, -12.5, colour="red")
        sa = c.add(p.descs["8-1BIT"], -10.0, -10.5)
        dec = c.add(p.descs["DECODER 3"], -6.5, -11.25)
        cells = [c.add(p.descs[cell], 1.5, 9.0 - k * 2.5) for k in range(8)]
        sel = c.add(p.descs["SELECT 8"], 7.0, -1.0)
        q = c.output("Q", 10.5, -1.0, bits=8)
        if lo_bit == 0:
            c.wire(addr, sa["IN"])
        else:
            taps = [r["ADDRESS"] for r in cells]
            c.wire(addr, sa["IN"], *taps, rail=-1.75, on_rail=taps)
        for j in range(3):
            targets = [dec[f"A{j}"], sel[f"S{j}"]]
            if extra and lo_bit + j == 8:
                c.wire(a8, *targets)
            else:
                c.wire(sbit(sa, lo_bit + j), *targets)
        c.wire(we, dec["EN"])
        wpin = "EN" if cell == "BYTE" else "WRITE"
        c.bundle([(dec[f"Y{k}"], cells[k][wpin]) for k in range(8)], -4.75, -2.75)
        c.wire(d, *[r["D"] for r in cells], rail=-2.25)
        c.bundle([(cells[k]["Q"], sel[f"IN{k}"]) for k in range(8)], 3.0, 5.25)
        c.wire(sel["OUT"], q)
        return c
    return make


def ram2k(p):
    # Four RAM 512. Bit 0 of HIGH is address bit 8, bits 1 and 2 pick the RAM 512.
    g = Draw(p, "RAM 2K", "memory")
    c = g.c
    d = g.inp("D", 8)
    addr = g.inp("ADDRESS", 8)
    high = g.inp("HIGH", 8)
    we = g.inp("WRITE")
    sh = g.add("8-1BIT", 0)
    dec = g.add("DECODER 2", 1)
    rams = [g.add("RAM 512", 2, str(k)) for k in range(4)]
    sel = g.add("SELECT 4", 3)
    c.wire(high, sh["IN"])
    c.wire(sbit(sh, 0), *[r["A8"] for r in rams])
    c.wire(sbit(sh, 1), dec["A0"], sel["S0"])
    c.wire(sbit(sh, 2), dec["A1"], sel["S1"])
    c.wire(we, dec["EN"])
    for k, r in enumerate(rams):
        c.wire(dec[f"Y{k}"], r["WRITE"])
        c.wire(r["Q"], sel[f"IN{k}"])
    c.wire(d, *[r["D"] for r in rams])
    c.wire(addr, *[r["ADDRESS"] for r in rams])
    g.outs(4, [("Q", sel["OUT"])])
    return tidy(c)


def rom2k(data):
    def make(p):
        # Four ROM 256x16 are 2 KB. Address bits 8-1 pick the word, bit 0 the byte,
        # bits 10-9 the ROM.
        g = Draw(p, "ROM 2K", "io")
        c = g.c
        addr = g.inp("ADDRESS", 8)
        high = g.inp("HIGH", 8)
        sl = g.add("8-1BIT", 0)
        sh = g.add("8-1BIT", 0)
        word = g.add("1-8BIT", 1, "WORD")
        roms = [g.add("ROM 256\u00d716", 2, f"ROM {k}") for k in range(4)]
        muxes = [g.add("MUX 8", 3, "BYTE") for _ in range(4)]
        sel = g.add("SELECT 4", 4)
        c.wire(addr, sl["IN"])
        c.wire(high, sh["IN"])
        for i in range(7):
            c.wire(sbit(sl, i + 1), mbit(word, i))
        c.wire(sbit(sh, 0), mbit(word, 7))
        c.wire(word["OUT"], *[r["ADDRESS"] for r in roms])
        c.wire(sbit(sl, 0), *[m["SEL"] for m in muxes])
        full = list(data) + [0] * (2048 - len(data))
        for k, (r, m) in enumerate(zip(roms, muxes)):
            chunk = full[k * 512:(k + 1) * 512]
            r.internal = [chunk[2 * j] | chunk[2 * j + 1] << 8 for j in range(256)]
            c.wire(r["OUT A"], m["A"])
            c.wire(r["OUT B"], m["B"])
            c.wire(m["OUT"], sel[f"IN{k}"])
        c.wire(sbit(sh, 1), sel["S0"])
        c.wire(sbit(sh, 2), sel["S1"])
        g.outs(5, [("Q", sel["OUT"])])
        return tidy(c)
    return make


def memory(p):
    g = Draw(p, "MEMORY", "memory")
    c = g.c
    addr = g.inp("ADDRESS", 8)
    high = g.inp("HIGH", 8)
    d = g.inp("D", 8)
    we = g.inp("WRITE", colour="red")
    sh = g.add("8-1BIT", 0)
    gate = g.add("AND", 1, "RAM WRITE")
    rom = g.add("ROM 2K", 2)
    ram = g.add("RAM 2K", 2)
    mux = g.add("MUX 8", 3)
    c.wire(high, sh["IN"], rom["HIGH"], ram["HIGH"])
    c.wire(addr, rom["ADDRESS"], ram["ADDRESS"])
    c.wire(d, ram["D"])
    c.wire(we, gate["A"])
    c.wire(sbit(sh, 3), gate["B"], mux["SEL"])
    c.wire(gate["OUT"], ram["WRITE"])
    c.wire(rom["Q"], mux["A"])
    c.wire(ram["Q"], mux["B"])
    g.outs(4, [("Q", mux["OUT"])])
    return tidy(c)


# ---- the processor ----

def sequencer(p):
    # Which step of the instruction this is: one flip-flop per step, a single 1 moves
    # from T0 down to where the instruction ends.
    c = rw.Chip("SEQUENCER", "count", pitch=0.5)
    end = c.input("END", -12.0, 8.0)
    hold = c.input("HOLD", -12.0, 6.0)
    rst = c.input("RESET", -12.0, 4.0, colour="red")
    clk = c.input("CLK", -12.0, -16.0, colour="yellow")
    nxt = c.add(p.descs["NEXT STATE"], -4.0, 0.0)
    ffs = [c.add(p.descs["D FLIP-FLOP"], 4.0, 8.0 - k * 1.5, label=f"T{k}") for k in range(11)]
    c.wire(end, nxt["END"])
    c.wire(hold, nxt["HOLD"])
    c.wire(rst, nxt["RESET"])
    c.wire(clk, *[f["CLK"] for f in ffs])
    for k, f in enumerate(ffs):
        o = c.output(f"T{k}", 10.0, f.y)
        c.wire(nxt[f"D{k}"], f["D"])
        c.wire(f["Q"], o, *([nxt[f"T{k}"]] if k < 10 else []))
    return tidy(c)


def control(p):
    # Instruction byte and step -> the control lines.
    g = Draw(p, "CONTROL", "decode")
    c = g.c
    ir = g.inp("IR", 8)
    split = g.add("8-1BIT", 0)
    c.wire(ir, split["IN"])
    seq = g.add("SEQUENCER", 2)
    blocks = [g.add(n, col) for n, col in (("DECODE OPS", 1), ("DECODE SUB", 2), ("GROUPS", 3), ("SIGNALS", 4))]
    have = {f"I{i}": sbit(split, i) for i in range(8)}
    for b in blocks + [seq]:
        for n, _, _ in b.desc.outs:
            have[n] = b[n]
    want = {}
    for b in blocks + [seq]:
        for n, _, _ in b.desc.ins:
            want.setdefault(n, []).append(b[n])
    for n, targets in want.items():
        if n not in have:
            have[n] = g.inp(n, colour="yellow" if n == "CLK" else "red")
        c.wire(have[n], *targets)
    out = [("EA", "EA"), ("MARSP", "MARSP"), ("MARLOAD", "MARLOAD"), ("INDEX", "INDEX"), ("IRLOAD", "T1"),
           ("OPLLOAD", "OPLLOAD"), ("PCINC", "PCINC"), ("PCLOAD", "PCLOAD"), ("RET", "RET"), ("SPDEC", "SPDEC"),
           ("SPINC", "SPINC"), ("WSTEP", "WSTEP"), ("PCLOUT", "PCLOUT"), ("PCHOUT", "PCHOUT"), ("ALOAD", "ALOAD"),
           ("ZLOAD", "ZLOAD"), ("CLOAD", "CLOAD"), ("SUB", "SUBF"), ("BONLY", "BONLY"), ("F1", "F1"), ("F0", "F0"),
           ("USEMEM", "T5"), ("USEPORT", "INP"), ("USEX", "TXA"), ("USESHR", "SHR"), ("XLOAD", "XLOAD"),
           ("XINC", "INX"), ("OUTLOAD", "OUTLOAD")]
    g.outs(6, [(n, have[src]) for n, src in out])
    return tidy(c)


def pc12(p):
    # The program counter: PC + 1 when INC, the jump target when LOAD, 0 while RESET.
    g = Draw(p, "PC 12", "count")
    c = g.c
    tl, th = g.inp("TL", 8), g.inp("TH", 8)
    load, inc = g.inp("LOAD", colour="blue"), g.inp("INC", colour="green")
    rst, clk = g.inp("RESET"), g.inp("CLK", colour="yellow")
    lo = g.add("ADDER 8", 1, "LOW +1")
    hi = g.add("ADDER 8", 1, "HIGH")
    ml = g.mux8(2, lo["SUM"], tl, load)
    mh = g.mux8(2, hi["SUM"], th, load)
    nr = g.add("NOT", 2)
    keep = g.add("1-8BIT", 2, "NOT RESET")
    al, ah = g.add("AND 8", 3), g.add("AND 8", 3)
    one = g.add("NOT", 2, "1")
    rl, rh = g.add("REGISTER 8", 4, "PC LOW"), g.add("REGISTER 8", 4, "PC HIGH")
    c.wire(inc, lo["CIN"])
    c.wire(lo["COUT"], hi["CIN"])
    c.wire(rst, nr["IN"])
    c.wire(nr["OUT"], *[mbit(keep, i) for i in range(8)])
    c.wire(keep["OUT"], al["B"], ah["B"])
    c.wire(ml["OUT"], al["A"])
    c.wire(mh["OUT"], ah["A"])
    c.wire(al["OUT"], rl["D"])
    c.wire(ah["OUT"], rh["D"])
    c.wire(one["OUT"], rl["LOAD"], rh["LOAD"])
    c.wire(clk, rl["CLK"], rh["CLK"])
    c.wire(rl["Q"], lo["A"])
    c.wire(rh["Q"], hi["A"])
    g.outs(5, [("PCL", rl["Q"]), ("PCH", rh["Q"])])
    return tidy(c)


def stack_pointer(p):
    # SP + 1 or SP - 1 (adding 11111111), 0 while RESET.
    g = Draw(p, "STACK POINTER", "count")
    c = g.c
    inc, dec = g.inp("INC", colour="green"), g.inp("DEC", colour="blue")
    rst, clk = g.inp("RESET"), g.inp("CLK", colour="yellow")
    ff = g.add("1-8BIT", 0, "-1")
    add = g.add("ADDER 8", 1)
    nr = g.add("NOT", 1)
    keep = g.add("1-8BIT", 2, "NOT RESET")
    an = g.add("AND 8", 3)
    one = g.add("NOT", 3, "1")
    reg = g.add("REGISTER 8", 4, "SP")
    c.wire(dec, *[mbit(ff, i) for i in range(8)])
    c.wire(ff["OUT"], add["B"])
    c.wire(inc, add["CIN"])
    c.wire(rst, nr["IN"])
    c.wire(nr["OUT"], *[mbit(keep, i) for i in range(8)])
    c.wire(add["SUM"], an["A"])
    c.wire(keep["OUT"], an["B"])
    c.wire(an["OUT"], reg["D"])
    c.wire(one["OUT"], reg["LOAD"])
    c.wire(clk, reg["CLK"])
    c.wire(reg["Q"], add["A"])
    g.outs(5, [("SP", reg["Q"])])
    return tidy(c)


def address_unit(p):
    # What goes on the address bus: the PC, the address in the instruction (plus X) or
    # the stack page F00 + SP. Kept in two registers (MAR).
    g = Draw(p, "ADDRESS UNIT", "wide")
    c = g.c
    pcl, pch = g.inp("PCL", 8), g.inp("PCH", 8)
    sp, opl = g.inp("SP", 8), g.inp("OPL", 8)
    x, ir = g.inp("X", 8), g.inp("IR", 8)
    ea, marsp = g.inp("EA", colour="blue"), g.inp("MARSP", colour="blue")
    index, load = g.inp("INDEX", colour="blue"), g.inp("MARLOAD", colour="green")
    clk = g.inp("CLK", colour="yellow")
    si = g.add("8-1BIT", 0, "IR")
    page = g.add("1-8BIT", 1, "IR 3-0")
    one = g.add("NOT", 0, "1")
    f = g.add("1-8BIT", 1, "0F")
    add = g.add("ADDER 8", 1, "+X")
    eal = g.mux8(2, opl, add["SUM"], index)
    l1 = g.mux8(3, pcl, sp, marsp)
    h1 = g.mux8(3, pch, f["OUT"], marsp)
    l2 = g.mux8(4, l1["OUT"], eal["OUT"], ea)
    h2 = g.mux8(4, h1["OUT"], page["OUT"], ea)
    rl, rh = g.add("REGISTER 8", 5, "MAR LOW"), g.add("REGISTER 8", 5, "MAR HIGH")
    c.wire(ir, si["IN"])
    for i in range(4):
        c.wire(sbit(si, i), mbit(page, i))
    c.wire(one["OUT"], *[mbit(f, i) for i in range(4)])
    c.wire(opl, add["A"])
    c.wire(x, add["B"])
    c.wire(l2["OUT"], rl["D"])
    c.wire(h2["OUT"], rh["D"])
    c.wire(load, rl["LOAD"], rh["LOAD"])
    c.wire(clk, rl["CLK"], rh["CLK"])
    g.outs(6, [("ADDRESS", rl["Q"]), ("HIGH", rh["Q"])])
    return tidy(c)


def pc_target(p):
    # Where a jump goes: the address in the instruction, or (RET) the two bytes from the stack.
    g = Draw(p, "JUMP TARGET", "wide")
    c = g.c
    ir, opl, mem = g.inp("IR", 8), g.inp("OPL", 8), g.inp("MEM", 8)
    ret = g.inp("RET", colour="blue")
    si, so = g.add("8-1BIT", 0, "IR"), g.add("8-1BIT", 0, "OPL")
    hi_i, hi_o = g.add("1-8BIT", 1, "IR 3-0"), g.add("1-8BIT", 1, "OPL 3-0")
    tl = g.mux8(2, opl, mem, ret)
    th = g.mux8(2, hi_i["OUT"], hi_o["OUT"], ret)
    c.wire(ir, si["IN"])
    c.wire(opl, so["IN"])
    for i in range(4):
        c.wire(sbit(si, i), mbit(hi_i, i))
        c.wire(sbit(so, i), mbit(hi_o, i))
    g.outs(3, [("TL", tl["OUT"]), ("TH", th["OUT"])])
    return tidy(c)


def data_unit(p):
    # The registers A and X, the flags, the ALU and the output port.
    g = Draw(p, "DATA UNIT", "arith")
    c = g.c
    opl, mem, port = g.inp("OPL", 8), g.inp("MEM", 8), g.inp("PORT", 8)
    pcl, pch = g.inp("PCL", 8), g.inp("PCH", 8)
    names = ["USEMEM", "USEPORT", "USEX", "USESHR", "SUB", "BONLY", "F1", "F0", "ALOAD", "ZLOAD", "CLOAD",
             "XLOAD", "XINC", "OUTLOAD", "PCLOUT", "PCHOUT"]
    k = {n: g.inp(n, colour="violet") for n in names}
    rst, clk = g.inp("RESET"), g.inp("CLK", colour="yellow")
    sa = g.add("8-1BIT", 0, "A")
    shr = g.add("1-8BIT", 0, "A >> 1")
    m1 = g.mux8(1, opl, mem, k["USEMEM"], "VALUE")
    m2 = g.mux8(2, m1["OUT"], port, k["USEPORT"], "VALUE")
    m3 = g.mux8(3, m2["OUT"], None, k["USEX"], "VALUE")
    m4 = g.mux8(4, m3["OUT"], shr["OUT"], k["USESHR"], "VALUE")
    alu_ = g.add("ALU", 5)
    a = g.add("REGISTER 8", 6, "A")
    cm = g.add("MUX", 6, "CARRY")
    z, cf = g.add("BIT", 7, "Z"), g.add("BIT", 7, "C")
    inc = g.add("INC 8", 1, "X + 1")
    xm = g.mux8(2, a["Q"], inc["OUT"], k["XINC"])
    x = g.add("REGISTER 8", 3, "X")
    nr = g.add("NOT", 6)
    keep = g.add("1-8BIT", 7, "NOT RESET")
    oa = g.add("AND 8", 8)
    ol = g.add("OR", 8)
    out = g.add("REGISTER 8", 9, "OUT PORT")
    d1 = g.mux8(8, a["Q"], pcl, k["PCLOUT"], "DATA")
    d2 = g.mux8(9, d1["OUT"], pch, k["PCHOUT"], "DATA")
    c.wire(x["Q"], m3["B"], inc["A"])
    c.wire(a["Q"], sa["IN"], alu_["A"], oa["A"])
    for i in range(7):
        c.wire(sbit(sa, i + 1), mbit(shr, i))
    c.wire(m4["OUT"], alu_["B"])
    for pin, n in (("SUB", "SUB"), ("B ONLY", "BONLY"), ("F1", "F1"), ("F0", "F0")):
        c.wire(k[n], alu_[pin])
    c.wire(alu_["RESULT"], a["D"])
    c.wire(k["ALOAD"], a["LOAD"])
    c.wire(alu_["CARRY"], cm["A"])
    c.wire(sbit(sa, 0), cm["B"])
    c.wire(k["USESHR"], cm["SEL"])
    c.wire(alu_["ZERO"], z["D"])
    c.wire(cm["OUT"], cf["D"])
    c.wire(k["ZLOAD"], z["LOAD"])
    c.wire(k["CLOAD"], cf["LOAD"])
    c.wire(xm["OUT"], x["D"])
    c.wire(k["XLOAD"], x["LOAD"])
    c.wire(rst, nr["IN"], ol["B"])
    c.wire(nr["OUT"], *[mbit(keep, i) for i in range(8)])
    c.wire(keep["OUT"], oa["B"])
    c.wire(oa["OUT"], out["D"])
    c.wire(k["OUTLOAD"], ol["A"])
    c.wire(ol["OUT"], out["LOAD"])
    c.wire(clk, a["CLK"], z["CLK"], cf["CLK"], x["CLK"], out["CLK"])
    g.outs(10, [("DATA", d2["OUT"]), ("OUT", out["Q"]), ("A", a["Q"]), ("X", x["Q"]), ("Z", z["Q"]), ("C", cf["Q"])])
    return tidy(c)


def cpu(p):
    g = Draw(p, "CPU", "decode")
    c = g.c
    mem, port = g.inp("MEM", 8), g.inp("PORT", 8)
    rst, clk = g.inp("RESET"), g.inp("CLK", colour="yellow")
    ir = g.add("REGISTER 8", 0, "IR")
    opl = g.add("REGISTER 8", 0, "OPERAND")
    ctl = g.add("CONTROL", 1)
    tgt = g.add("JUMP TARGET", 2)
    pc = g.add("PC 12", 2)
    sp = g.add("STACK POINTER", 2)
    au = g.add("ADDRESS UNIT", 3)
    du = g.add("DATA UNIT", 3)
    ncl = g.add("NOT", 4, "CLK LOW")
    we = g.add("AND", 4, "WRITE")
    c.wire(mem, ir["D"], opl["D"], tgt["MEM"], du["MEM"])
    c.wire(port, du["PORT"])
    c.wire(rst, ctl["RESET"], pc["RESET"], sp["RESET"], du["RESET"])
    c.wire(clk, ir["CLK"], opl["CLK"], ctl["CLK"], pc["CLK"], sp["CLK"], au["CLK"], du["CLK"], ncl["IN"])
    c.wire(ir["Q"], ctl["IR"], tgt["IR"], au["IR"])
    c.wire(opl["Q"], tgt["OPL"], au["OPL"], du["OPL"])
    c.wire(ctl["IRLOAD"], ir["LOAD"])
    c.wire(ctl["OPLLOAD"], opl["LOAD"])
    c.wire(ctl["RET"], tgt["RET"])
    c.wire(tgt["TL"], pc["TL"])
    c.wire(tgt["TH"], pc["TH"])
    c.wire(ctl["PCLOAD"], pc["LOAD"])
    c.wire(ctl["PCINC"], pc["INC"])
    c.wire(ctl["SPINC"], sp["INC"])
    c.wire(ctl["SPDEC"], sp["DEC"])
    for n in ("EA", "MARSP", "INDEX", "MARLOAD"):
        c.wire(ctl[n], au[n])
    for n in ("USEMEM", "USEPORT", "USEX", "USESHR", "SUB", "BONLY", "F1", "F0", "ALOAD", "ZLOAD", "CLOAD",
              "XLOAD", "XINC", "OUTLOAD", "PCLOUT", "PCHOUT"):
        c.wire(ctl[n], du[n])
    c.wire(pc["PCL"], au["PCL"], du["PCL"])
    c.wire(pc["PCH"], au["PCH"], du["PCH"])
    c.wire(sp["SP"], au["SP"])
    c.wire(du["X"], au["X"])
    c.wire(du["Z"], ctl["Z"])
    c.wire(du["C"], ctl["C"])
    c.wire(ncl["OUT"], we["B"])
    c.wire(ctl["WSTEP"], we["A"])
    g.outs(5, [("ADDRESS", au["ADDRESS"]), ("HIGH", au["HIGH"]), ("DATA", du["DATA"]), ("WRITE", we["OUT"]),
               ("OUT", du["OUT"]), ("A", du["A"]), ("PC", pc["PCL"])])
    return tidy(c)


def computer(p):
    c = rw.Chip("COMPUTER", "top")
    port = c.input("IN PORT", -10.0, 3.0, bits=8, display=1)
    proc = c.add(p.descs["CPU"], 0.0, 0.0)
    mem = c.add(p.descs["MEMORY"], 7.0, 0.0)
    clock = c.add(p.descs["CLOCK"], -10.0, -3.0)
    one = c.add(p.descs["NOT"], -10.0, -5.0, label="1")
    pulse = c.add(p.descs["PULSE"], -7.75, -5.0, label="POWER ON")
    pulse.internal = [8, 0, 0]
    key_r = c.key(-8.0, -6.5, "R")
    reset = c.add(p.descs["OR"], -5.5, -5.5)
    c.wire(one["OUT"], pulse["IN"])
    c.wire(pulse["PULSE"], reset["A"])
    c.wire(key_r["OUT"], reset["B"])
    c.wire(reset["OUT"], proc["RESET"])
    c.wire(clock["CLK"], proc["CLK"])
    c.wire(port, proc["PORT"])
    c.wire(proc["ADDRESS"], mem["ADDRESS"])
    c.wire(proc["HIGH"], mem["HIGH"])
    c.wire(proc["DATA"], mem["D"])
    c.wire(proc["WRITE"], mem["WRITE"])
    c.wire(mem["Q"], proc["MEM"])
    c.wire(proc["OUT"], c.output("OUT PORT", 13.0, 3.0, bits=8, display=1))
    c.wire(proc["A"], c.output("A", 13.0, 0.0, bits=8, display=1))
    c.wire(proc["PC"], c.output("PC", 13.0, -3.0, bits=8, display=3))
    return c


GATES = [parts.not_gate, parts.and_gate, parts.or_gate, parts.xor_gate, parts.mux, parts.and3, z80.nand3, z80.or3, parts.or4]


def rom_files(data):
    """One file per ROM chip inside ROM 2K, one hex word per line."""
    full = data + [0] * (2048 - len(data))
    return {f"rom{k}.txt": "".join(f"{full[i] | full[i + 1] << 8:04X}\n" for i in range(k * 512, (k + 1) * 512, 2))
            for k in range(4)}


def project(source):
    data = assemble(source)
    p = rw.Project("K2K", steps_per_second=2000, startup="COMPUTER")
    wide = lambda *a: neat(z80.wide_gate(*a), keep_pin_order=True)
    make = GATES + [
        wide("AND 4", "AND", "AND"), wide("NAND 4", "AND", "NAND"), wide("AND 6", "AND 3", "AND"),
        wide("NAND 6", "AND 3", "NAND"), wide("NAND 8", "AND 4", "NAND"),
        wide("NAND 12", "AND 4", "NAND 3"), wide("NAND 16", "AND 4", "NAND 4"),
        parts.half_adder, parts.full_adder, parts.adder4, z80.d_latch, parts.d_flip_flop, parts.bit,
        lambda p: parts.bitwise8(p, "AND 8", "AND"), lambda p: parts.bitwise8(p, "OR 8", "OR"),
        lambda p: parts.bitwise8(p, "XOR 8", "XOR"), parts.mux8, parts.register8, parts.adder8, parts.inc8,
        parts.is_zero, parts.decoder2, parts.decoder3, parts.select4, parts.select8, parts.alu,
        latch8, ram_block("RAM 8", "BYTE", 0), ram_block("RAM 64", "RAM 8", 3),
        ram_block("RAM 512", "RAM 64", 6, extra=True), ram2k, rom2k(data), memory,
        table("NEXT STATE", NEXT_STATE), sequencer, table("DECODE OPS", DECODE_OPS), table("DECODE SUB", DECODE_SUB),
        table("GROUPS", GROUPS), table("SIGNALS", SIGNALS), control, pc12, stack_pointer, address_unit, pc_target,
        data_unit, cpu, computer,
    ]
    for f in make:
        p.add(f(p))
        print("made", p.chips[-1].name, flush=True)
    p.collections = [
        ("GATES", ["NOT", "AND", "OR", "XOR", "MUX", "AND 3", "NAND 3", "OR 3", "OR 4", "AND 4", "NAND 4", "AND 6",
                   "NAND 6", "NAND 8", "NAND 12", "NAND 16"]),
        ("8 BITS", ["AND 8", "OR 8", "XOR 8", "MUX 8", "SELECT 4", "SELECT 8"]),
        ("ARITHMETIC", ["HALF ADDER", "FULL ADDER", "ADDER 4", "ADDER 8", "INC 8", "IS ZERO", "ALU"]),
        ("MEMORY", ["D LATCH", "D FLIP-FLOP", "BIT", "REGISTER 8", "BYTE", "RAM 8", "RAM 64", "RAM 512", "RAM 2K",
                    "ROM 2K", "MEMORY"]),
        ("CONTROL", ["DECODER 2", "DECODER 3", "DECODE OPS", "DECODE SUB", "GROUPS", "SIGNALS", "NEXT STATE",
                     "SEQUENCER", "CONTROL"]),
        ("CPU", ["PC 12", "STACK POINTER", "ADDRESS UNIT", "JUMP TARGET", "DATA UNIT", "CPU"]),
    ]
    p.programs = {"program.asm": source, **rom_files(data)}
    return p


if __name__ == "__main__":
    out = sys.argv[1]
    with open(sys.argv[2]) as fh:
        src = fh.read()
    p = project(src)
    p.write(out)
