"""The Z80 example: a processor that runs Z80 machine code, drawn from NAND gates up.

Chips are placed by hand as in parts.py; the control lines come from the equations in
z80_control.py, which pla.py draws. Positions are in editor units (a grid step is 0.125).
"""

import re

import z80_control as ctl
from pla import pla
from rw import Chip, G

LETTERS = "ABCDEFGHIJKLMNOP"
HI2LO = "HGFEDCBA"      # the bit pins of the split and merge chips, bit 7 first


# ---- Wide gates ----

def wide_gate(name, first, last):
    """Several AND gates side by side, and one gate that puts them together."""
    def make(p):
        c = Chip(name, "gate2")
        fd, ld = p.descs[first], p.descs[last]
        m, k = len(fd.ins), len(ld.ins)
        step = max(0.75 * m, fd.size[1] + 0.5)
        ys = [step * ((k - 1) / 2 - j) for j in range(k)]
        ys = [round(y / 0.25) * 0.25 for y in ys]
        gates = [c.add(fd, 0.0, y) for y in ys]
        end = c.add(ld, 2.5, 0.0)
        q = c.output("OUT", 4.75, end.out().pos[1])
        pairs = []
        for j, g in enumerate(gates):
            for i in range(m):
                a = c.input(LETTERS[j * m + i], -3.25, ys[j] + 0.75 * ((m - 1) / 2 - i))
                pairs.append((a, g.inp(i)))
        c.bundle(pairs, -2.0, -0.75)
        c.bundle([(g.out(), end.inp(j)) for j, g in enumerate(gates)], 0.75, 1.75)
        c.wire(end.out(), q)
        return c
    return make


def nand3(p):
    c = Chip("NAND 3", "gate2")
    ins = [c.input(n, -3.5, y) for n, y in zip("ABC", (0.75, 0.0, -0.75))]
    a = c.add(p.descs["AND"], -1.0, 0.375)
    n = c.add(p.descs["NAND"], 1.0, 0.0)
    q = c.output("OUT", 3.0, 0.0)
    c.wire(ins[0], a["A"])
    c.wire(ins[1], a["B"])
    c.wire(ins[2], n["IN A"])
    c.wire(a["OUT"], n["IN B"])
    c.wire(n["OUT"], q)
    return c


# ---- Remembering ----

def d_latch(p):
    # While EN is 1, Q follows D; when EN goes to 0, Q keeps the last value. Four gates:
    # the first one also gives the inverse of D that the second one needs.
    c = Chip("D LATCH", "memory")
    d = c.input("D", -4.0, 0.875)
    en = c.input("EN", -4.0, -0.875, colour="blue")
    n1 = c.add(p.descs["NAND"], -1.25, 0.75)
    n2 = c.add(p.descs["NAND"], 0.75, -0.75)
    n3 = c.add(p.descs["NAND"], 2.75, 0.625)
    n4 = c.add(p.descs["NAND"], 2.75, -0.625)
    q = c.output("Q", 5.25, 0.625)
    nq = c.output("NQ", 5.25, -0.625)
    c.wire(d, n1["IN B"])
    c.wire(en, n2["IN A"], n1["IN A"])
    c.wire(n1["OUT"], n3["IN B"], n2["IN B"])
    c.wire(n2["OUT"], n4["IN A"])
    c.wire(n3["OUT"], q, n4["IN B"])
    c.wire(n4["OUT"], nq, n3["IN A"])
    return c


def d_flip_flop(p):
    # Two latches. CLK' is the clock upside down: while it is 1 the first latch follows D,
    # and when it goes to 0 that value moves on to Q.
    c = Chip("D FLIP-FLOP", "memory")
    d = c.input("D", -4.5, 0.375)
    clk = c.input("CLK'", -4.5, -0.5, colour="yellow")
    m = c.add(p.descs["D LATCH"], -1.75, 0.25)
    inv = c.add(p.descs["NOT"], 0.0, -0.75)
    s = c.add(p.descs["D LATCH"], 1.75, 0.25)
    q = c.output("Q", 4.25, 0.375)
    c.wire(d, m["D"])
    c.wire(clk, m["EN"], inv["IN"])
    c.wire(inv["OUT"], s["EN"])
    c.wire(m["Q"], s["D"])
    c.wire(s["Q"], q)
    return c


def clock_gate(p):
    # Lets a clock tick through only when LOAD is 1. The latch holds LOAD still while the
    # clock is high, so a tick is never cut short. The result is upside down (CLK').
    c = Chip("CLOCK GATE", "memory")
    ld = c.input("LOAD", -4.0, 0.5, colour="green")
    clk = c.input("CLK", -4.0, -0.75, colour="yellow")
    inv = c.add(p.descs["NOT"], -1.75, 0.0)
    l = c.add(p.descs["D LATCH"], 0.25, 0.375)
    n = c.add(p.descs["NAND"], 2.5, -0.25)
    q = c.output("CLK'", 4.75, -0.25)
    c.wire(ld, l["D"])
    c.wire(clk, n["IN A"], inv["IN"])
    c.wire(inv["OUT"], l["EN"])
    c.wire(l["Q"], n["IN B"])
    c.wire(n["OUT"], q)
    return c


def bit(p):
    c = Chip("BIT", "memory")
    d = c.input("D", -4.0, 0.75)
    ld = c.input("LOAD", -4.0, -0.25, colour="green")
    clk = c.input("CLK", -4.0, -1.0, colour="yellow")
    g = c.add(p.descs["CLOCK GATE"], -1.25, -0.625)
    ff = c.add(p.descs["D FLIP-FLOP"], 1.25, 0.25)
    q = c.output("Q", 4.0, 0.25)
    c.wire(d, ff["D"])
    c.wire(ld, g["LOAD"])
    c.wire(clk, g["CLK"])
    c.wire(g["CLK'"], ff["CLK'"])
    c.wire(ff["Q"], q)
    return c


def state_bit(p):
    # One bit of what the processor is doing: takes D on every clock tick, and is 0 while
    # RUN is 0 (during a reset).
    c = Chip("STATE", "memory")
    d = c.input("D", -4.0, 0.75)
    run = c.input("RUN", -4.0, 0.0, colour="green")
    clk = c.input("CLK", -4.0, -0.75, colour="yellow")
    a = c.add(p.descs["AND"], -1.25, 0.375)
    n = c.add(p.descs["NOT"], -1.25, -0.625)
    ff = c.add(p.descs["D FLIP-FLOP"], 1.25, 0.25)
    q = c.output("Q", 4.0, 0.25)
    c.wire(d, a["A"])
    c.wire(run, a["B"])
    c.wire(clk, n["IN"])
    c.wire(a["OUT"], ff["D"])
    c.wire(n["OUT"], ff["CLK'"])
    c.wire(ff["Q"], q)
    return c


def register8(p):
    c = Chip("REGISTER 8", "memory")
    d = c.input("D", -8.5, 1.0, bits=8)
    ld = c.input("LOAD", -8.5, -3.0, colour="green")
    clk = c.input("CLK", -8.5, -3.75, colour="yellow")
    sd = c.add(p.descs["8-1BIT"], -5.75, 1.0)
    g = c.add(p.descs["CLOCK GATE"], -5.25, -3.375)
    ffs = [c.add(p.descs["D FLIP-FLOP"], 0.75, 3.5 - i) for i in range(8)]
    m = c.add(p.descs["1-8BIT"], 4.75, 0.0)
    q = c.output("Q", 7.75, 0.0, bits=8)
    c.wire(d, sd["IN"])
    c.wire(ld, g["LOAD"])
    c.wire(clk, g["CLK"])
    c.bundle([(sd[f"OUT {b}"], ffs[i]["D"]) for i, b in enumerate(HI2LO)], -4.5, -2.0)
    c.wire(g["CLK'"], *[f["CLK'"] for f in ffs], rail=-1.0)
    c.bundle([(ffs[i]["Q"], m[f"IN {b}"]) for i, b in enumerate(HI2LO)], 1.75, 4.0)
    c.wire(m["OUT"], q)
    return c


# ---- Arithmetic ----

def adder8(p):
    # Two 4-bit adders. HALF is the carry between them (the Z80 has a flag for it).
    c = Chip("ADDER 8", "arith", pitch=0.5)
    a = c.input("A", -9.0, 3.0, bits=8)
    b = c.input("B", -9.0, -1.0, bits=8)
    ci = c.input("CIN", -9.0, -4.5)
    sa = c.add(p.descs["8-1BIT"], -6.25, 3.0)
    sb = c.add(p.descs["8-1BIT"], -6.25, -1.0)
    hi = c.add(p.descs["ADDER 4"], 1.0, 2.5)
    lo = c.add(p.descs["ADDER 4"], 1.0, -2.75)
    m = c.add(p.descs["1-8BIT"], 5.5, 0.0)
    s = c.output("SUM", 8.5, 0.0, bits=8)
    co = c.output("COUT", 8.5, 3.5)
    half = c.output("HALF", 8.5, -3.0)
    c.wire(a, sa["IN"])
    c.wire(b, sb["IN"])
    pick = lambda i: hi if i < 4 else lo
    c.bundle([(sb[f"OUT {HI2LO[i]}"], pick(i)[f"B{3 - i % 4}"]) for i in range(8)], -5.0, -3.0)
    c.bundle([(sa[f"OUT {HI2LO[i]}"], pick(i)[f"A{3 - i % 4}"]) for i in range(8)], -2.5, -0.5)
    c.wire(ci, lo["CIN"])
    c.bundle([(pick(i)[f"S{3 - i % 4}"], m[f"IN {HI2LO[i]}"]) for i in range(8)], 2.0, 4.25)
    c.wire(lo["COUT"], hi["CIN"], half)
    c.wire(hi["COUT"], co)
    c.wire(m["OUT"], s)
    return c


def fill8(p):
    # Eight copies of one bit, as a byte.
    c = Chip("FILL 8", "wide")
    a = c.input("IN", -3.5, 0.0)
    m = c.add(p.descs["1-8BIT"], 0.5, 0.0)
    q = c.output("OUT", 3.5, 0.0, bits=8)
    c.wire(a, *[m[f"IN {b}"] for b in HI2LO], rail=-1.25)
    c.wire(m["OUT"], q)
    return c


def parity(p):
    # 1 when the number of ones in the byte is even.
    c = Chip("PARITY", "arith")
    a = c.input("A", -8.0, 0.0, bits=8)
    s = c.add(p.descs["8-1BIT"], -5.25, 0.0)
    x1 = [c.add(p.descs["XOR"], -2.0, 2.25 - i * 1.5) for i in range(4)]
    x2 = [c.add(p.descs["XOR"], 0.25, 1.5 - i * 3.0) for i in range(2)]
    x3 = c.add(p.descs["XOR"], 2.5, 0.0)
    n = c.add(p.descs["NOT"], 4.25, 0.0)
    q = c.output("EVEN", 6.75, 0.0)
    c.wire(a, s["IN"])
    c.bundle([(s[f"OUT {b}"], x1[i // 2]["AB"[i % 2]]) for i, b in enumerate(HI2LO)], -4.0, -2.75)
    for i in range(4):
        c.wire(x1[i]["OUT"], x2[i // 2]["AB"[i % 2]])
    c.wire(x2[0]["OUT"], x3["A"])
    c.wire(x2[1]["OUT"], x3["B"])
    c.wire(x3["OUT"], n["IN"])
    c.wire(n["OUT"], q)
    return c


def arithmetic(p):
    # L + X, or L - X (X upside down and the carry the other way round). HALF and CARRY
    # mean "borrow" after a subtraction; OVERFLOW: the signed result does not fit.
    c = Chip("ARITHMETIC", "arith", pitch=0.5)
    l = c.input("L", -11.0, 4.0, bits=8)
    x = c.input("X", -11.0, 1.5, bits=8)
    sub = c.input("SUB", -11.0, -1.5, colour="violet")
    use = c.input("USE C", -11.0, -3.0, colour="violet")
    cf = c.input("C FLAG", -11.0, -3.75)
    one = c.input("+1", -11.0, -5.25, colour="violet")
    fill = c.add(p.descs["FILL 8"], -8.0, -0.25)
    inv = c.add(p.descs["XOR 8"], -5.25, 1.0)
    a1 = c.add(p.descs["AND"], -7.75, -3.375)
    x1 = c.add(p.descs["XOR"], -5.5, -3.25)
    o1 = c.add(p.descs["OR"], -3.5, -3.75)
    add = c.add(p.descs["ADDER 8"], -1.0, 2.5)
    s1 = c.add(p.descs["8-1BIT"], 2.5, 6.25)
    s2 = c.add(p.descs["8-1BIT"], 2.5, -4.25)
    s3 = c.add(p.descs["8-1BIT"], 2.5, -1.0)
    v1 = c.add(p.descs["XOR"], 5.5, 5.0)
    v2 = c.add(p.descs["XOR"], 5.5, -3.0)
    v3 = c.add(p.descs["AND"], 8.0, 1.0)
    xh = c.add(p.descs["XOR"], 8.0, -5.5)
    xc = c.add(p.descs["XOR"], 8.0, 3.0)
    o_s = c.output("SUM", 11.0, -1.0, bits=8)
    o_c = c.output("CARRY", 11.0, 3.0)
    o_v = c.output("OVERFLOW", 11.0, 1.0)
    o_h = c.output("HALF", 11.0, -5.5)
    c.wire(l, add["A"], s1["IN"])
    c.wire(x, inv["A"])
    c.wire(sub, fill["IN"], x1["A"], xh["B"], xc["B"])
    c.wire(fill["OUT"], inv["B"])
    c.wire(inv["OUT"], add["B"], s2["IN"])
    c.wire(use, a1["A"])
    c.wire(cf, a1["B"])
    c.wire(a1["OUT"], x1["B"])
    c.wire(x1["OUT"], o1["A"])
    c.wire(one, o1["B"])
    c.wire(o1["OUT"], add["CIN"])
    c.wire(add["SUM"], o_s, s3["IN"])
    c.wire(s1["OUT H"], v1["A"])
    c.wire(s3["OUT H"], v1["B"], v2["A"])
    c.wire(s2["OUT H"], v2["B"])
    c.wire(v1["OUT"], v3["A"])
    c.wire(v2["OUT"], v3["B"])
    c.wire(v3["OUT"], o_v)
    c.wire(add["COUT"], xc["A"])
    c.wire(add["HALF"], xh["A"])
    c.wire(xc["OUT"], o_c)
    c.wire(xh["OUT"], o_h)
    return c


def shifter(p):
    # The eight rotates and shifts, D2 D1 D0 as in the opcode: RLC RRC RL RR SLA SRA SLL SRL.
    # D0 is the direction. FILL is the bit that comes in at the end that is left empty.
    c = Chip("SHIFTER", "arith", pitch=0.5)
    x = c.input("X", -12.0, 2.0, bits=8)
    d2 = c.input("D2", -12.0, -2.0, colour="blue")
    d1 = c.input("D1", -12.0, -2.75, colour="blue")
    d0 = c.input("D0", -12.0, -3.5, colour="blue")
    cf = c.input("C FLAG", -12.0, -4.25)
    s = c.add(p.descs["8-1BIT"], -9.0, 2.0)
    left = c.add(p.descs["1-8BIT"], 0.0, 4.0, label="LEFT")
    right = c.add(p.descs["1-8BIT"], 0.0, 0.5, label="RIGHT")
    m = c.add(p.descs["MUX 8"], 4.0, 2.0)
    out_bit = c.add(p.descs["MUX"], -5.0, -2.75, label="OUT BIT")
    keep = c.add(p.descs["AND"], -5.0, -4.25)
    ones = c.add(p.descs["NOT"], -5.0, -5.5)
    f0 = c.add(p.descs["MUX"], -2.5, -3.0)
    f1 = c.add(p.descs["MUX"], -2.5, -4.75)
    f2 = c.add(p.descs["MUX"], 0.0, -3.75, label="FILL")
    q = c.output("OUT", 7.5, 2.0, bits=8)
    co = c.output("C OUT", 7.5, -2.5)
    c.wire(x, s["IN"])
    # shifted left: bit 7 comes from bit 6 ...; shifted right: bit 6 comes from bit 7 ...
    for i in range(8):
        tgts = []
        if i < 7:
            tgts.append(left[f"IN {LETTERS[i + 1]}"])
        if i > 0:
            tgts.append(right[f"IN {LETTERS[i - 1]}"])
        if i == 7:
            tgts += [out_bit["A"], keep["A"]]
        if i == 0:
            tgts += [out_bit["B"]]
        c.wire(s[f"OUT {LETTERS[i]}"], *tgts, rail=-7.75 + 0.25 * i)
    c.wire(d0, out_bit["SEL"], keep["B"], ones["IN"], m["SEL"])
    c.wire(out_bit["OUT"], f0["A"], co)
    c.wire(cf, f0["B"])
    c.wire(keep["OUT"], f1["A"])
    c.wire(ones["OUT"], f1["B"])
    c.wire(d1, f0["SEL"], f1["SEL"])
    c.wire(d2, f2["SEL"])
    c.wire(f0["OUT"], f2["A"])
    c.wire(f1["OUT"], f2["B"])
    c.wire(f2["OUT"], left["IN A"], right["IN H"])
    c.wire(left["OUT"], m["A"])
    c.wire(right["OUT"], m["B"])
    c.wire(m["OUT"], q)
    return c


def bit_unit(p):
    # BIT keeps only the chosen bit of X, RES clears it and SET sets it. The top two bits
    # of the opcode (OP7 OP6) say which: 01 BIT, 10 RES, 11 SET.
    c = Chip("BIT UNIT", "arith", pitch=0.5)
    x = c.input("X", -11.0, 5.0, bits=8)
    n = [c.input(k, -11.0, 2.5 - i * 0.75, colour="blue") for i, k in enumerate(("D2", "D1", "D0"))]
    x1 = c.input("OP7", -11.0, -3.5, colour="violet")
    x0 = c.input("OP6", -11.0, -4.25, colour="violet")
    one = c.add(p.descs["NOT"], -9.0, -1.5, label="1")
    dec = c.add(p.descs["DECODER 3"], -6.5, 0.5)
    mask = c.add(p.descs["1-8BIT"], -2.75, 0.5, label="MASK")
    inv = c.add(p.descs["FILL 8"], -3.0, -2.5)
    st = c.add(p.descs["AND"], -6.0, -4.0)
    sets = c.add(p.descs["FILL 8"], -3.0, -4.5)
    flip = c.add(p.descs["XOR 8"], 0.5, 0.0)
    keep = c.add(p.descs["AND 8"], 3.5, 2.5)
    add = c.add(p.descs["AND 8"], 3.5, -3.5)
    o = c.add(p.descs["OR 8"], 6.5, 0.0)
    q = c.output("OUT", 9.5, 0.0, bits=8)
    for k in range(3):
        c.wire(n[k], dec[f"A{2 - k}"])
    c.wire(one["OUT"], dec["EN"])
    c.bundle([(dec[f"Y{k}"], mask[f"IN {LETTERS[k]}"]) for k in range(8)], -5.5, -3.75)
    c.wire(x1, inv["IN"], st["A"])
    c.wire(x0, st["B"])
    c.wire(st["OUT"], sets["IN"])
    c.wire(mask["OUT"], flip["A"], add["A"])
    c.wire(inv["OUT"], flip["B"])
    c.wire(x, keep["A"])
    c.wire(flip["OUT"], keep["B"])
    c.wire(sets["OUT"], add["B"])
    c.wire(keep["OUT"], o["A"])
    c.wire(add["OUT"], o["B"])
    c.wire(o["OUT"], q)
    return c


def nibbles(p):
    # RLD and RRD move half bytes between A and memory. In step M2 the result goes to
    # memory, in step M3 to A. Everything else passes through unchanged.
    c = Chip("NIBBLES", "arith", pitch=0.5)
    x = c.input("X", -10.0, 3.0, bits=8)
    a = c.input("A", -10.0, -1.0, bits=8)
    on = c.input("RLD RRD", -10.0, -3.5, colour="violet")
    rrd = c.input("RRD", -10.0, -4.25, colour="violet")
    m1 = c.input("M1", -10.0, -5.0, colour="green")
    m3 = c.input("M3", -10.0, -5.75, colour="green")
    sx = c.add(p.descs["8-4BIT"], -7.0, 3.0)
    sa = c.add(p.descs["8-4BIT"], -7.0, -1.0)
    # (the high half, the low half) for RLD M2, RRD M2, RLD M3, RRD M3
    mix = [((sx, "OUT A"), (sa, "OUT A")), ((sa, "OUT A"), (sx, "OUT B")),
           ((sa, "OUT B"), (sx, "OUT B")), ((sa, "OUT B"), (sx, "OUT A"))]
    ms = [c.add(p.descs["4-8BIT"], -1.5, 3.5 - k * 1.75) for k in range(4)]
    for m, (hi, lo) in zip(ms, mix):
        c.wire(hi[0][hi[1]], m["IN B"])
        c.wire(lo[0][lo[1]], m["IN A"])
    sel = c.add(p.descs["SELECT 4"], 2.0, 0.0)
    n1 = c.add(p.descs["NOT"], -1.5, -5.0)
    go = c.add(p.descs["AND"], 1.0, -4.25)
    end = c.add(p.descs["MUX 8"], 5.0, 1.0)
    q = c.output("OUT", 8.0, 1.0, bits=8)
    c.wire(x, sx["IN"], end["A"])
    c.wire(a, sa["IN"])
    for k in range(4):
        c.wire(ms[k]["OUT"], sel[f"IN{k}"])
    c.wire(m3, sel["S1"])
    c.wire(rrd, sel["S0"])
    c.wire(m1, n1["IN"])
    c.wire(on, go["A"])
    c.wire(n1["OUT"], go["B"])
    c.wire(go["OUT"], end["SEL"])
    c.wire(sel["OUT"], end["B"])
    c.wire(end["OUT"], q)
    return c


def daa(p):
    # What DAA adds to A to make it a decimal number again: 06 if the low digit is above 9
    # (or there was a half carry), 60 if the number is above 99 (or there was a carry).
    c = Chip("DAA", "arith", pitch=0.5)
    a = c.input("A", -10.0, 1.0, bits=8)
    hf = c.input("H FLAG", -10.0, -3.0)
    cf = c.input("C FLAG", -10.0, 4.5)
    s = c.add(p.descs["8-1BIT"], -7.0, 1.0)
    o65 = c.add(p.descs["OR"], -4.0, 2.25)
    a7 = c.add(p.descs["AND"], -1.75, 2.875)
    a74 = c.add(p.descs["AND"], -1.75, 1.25)
    o21 = c.add(p.descs["OR"], -4.0, -1.0)
    a3 = c.add(p.descs["AND"], -1.75, -0.5)
    a99 = c.add(p.descs["AND"], 0.5, 0.75)
    o1 = c.add(p.descs["OR"], 2.5, 2.0)
    o60 = c.add(p.descs["OR"], 4.25, 3.0)
    o06 = c.add(p.descs["OR"], 4.25, -1.75)
    m = c.add(p.descs["1-8BIT"], 7.0, 1.0)
    q = c.output("ADD", 10.0, 1.0, bits=8)
    co = c.output("CARRY", 10.0, 3.5)
    c.wire(a, s["IN"])
    c.wire(s["OUT H"], a7["A"], a74["A"])
    c.wire(s["OUT G"], o65["A"])
    c.wire(s["OUT F"], o65["B"])
    c.wire(s["OUT E"], a74["B"])
    c.wire(s["OUT D"], a3["A"])
    c.wire(s["OUT C"], o21["A"])
    c.wire(s["OUT B"], o21["B"])
    c.wire(o65["OUT"], a7["B"])
    c.wire(o21["OUT"], a3["B"])
    c.wire(a74["OUT"], a99["A"])
    c.wire(a3["OUT"], a99["B"], o06["A"])
    c.wire(a7["OUT"], o1["A"])
    c.wire(a99["OUT"], o1["B"])
    c.wire(cf, o60["A"])
    c.wire(o1["OUT"], o60["B"])
    c.wire(hf, o06["B"])
    c.wire(o60["OUT"], co, m["IN G"], m["IN F"])
    c.wire(o06["OUT"], m["IN C"], m["IN B"])
    c.wire(m["OUT"], q)
    return c


def result_select(p):
    # Which unit of the ALU gives the result: 0 or 7 the adder, 1 the shifter, 2 the bit
    # unit, 3 nothing (X passes), 4 AND, 5 XOR, 6 OR (4 to 7 as in the opcode).
    c = Chip("RESULT CODE", "decode")
    names = ["ALU OP", "D2", "D1", "D0", "ADD", "ROTATE", "BITS", "CPL"]
    ins = {n: c.input(n, -8.0, 3.0 - i * 0.875, colour="violet") for i, n in enumerate(names)}
    g2 = c.add(p.descs["AND"], -4.0, 2.75)
    g1 = c.add(p.descs["AND"], -1.5, 1.75)
    g0 = c.add(p.descs["AND"], -1.5, 0.625)
    any1 = c.add(p.descs["OR 4"], -4.0, -1.5)
    any2 = c.add(p.descs["OR"], -1.5, -1.5)
    idle = c.add(p.descs["NOT"], 0.25, -1.5, label="PASS")
    o2 = c.add(p.descs["OR"], 3.0, 2.625)
    o1 = c.add(p.descs["OR 4"], 3.0, 0.5)
    o0 = c.add(p.descs["OR 4"], 3.0, -2.0)
    outs = [c.output(n, 6.0, y) for n, y in (("S2", 2.625), ("S1", 0.5), ("S0", -2.0))]
    c.wire(ins["ALU OP"], g2["A"], any1["A"])
    c.wire(ins["D2"], g2["B"])
    c.wire(g2["OUT"], o2["A"], g1["A"], g0["A"])
    c.wire(ins["D1"], g1["B"])
    c.wire(ins["D0"], g0["B"])
    c.wire(ins["ADD"], any1["B"])
    c.wire(ins["ROTATE"], any1["C"], o0["C"])
    c.wire(ins["BITS"], any1["D"], o1["C"])
    c.wire(ins["CPL"], o2["B"], any2["B"], o0["D"])
    c.wire(any1["OUT"], any2["A"])
    c.wire(any2["OUT"], idle["IN"])
    c.wire(g1["OUT"], o1["A"])
    c.wire(idle["OUT"], o1["B"], o0["B"])
    c.wire(g0["OUT"], o0["A"])
    c.wire(o2["OUT"], outs[0])
    c.wire(o1["OUT"], outs[1])
    c.wire(o0["OUT"], outs[2])
    return c


def alu(p):
    # The left operand is A, half of the address pair (16-bit sums) or a constant; the right
    # one a register, the data bus or the DAA correction. All units work side by side and
    # RESULT CODE picks one.
    c = Chip("ALU", "arith", pitch=0.25)
    y = 13.0
    def inp(name, bits=1, colour="red", gap=0.75):
        nonlocal y
        r = c.input(name, -20.0, y, bits=bits, colour=colour)
        y -= gap
        return r
    a = inp("A", 8, gap=1.25)
    ph = inp("PAIR HI", 8, gap=1.25)
    pl = inp("PAIR LO", 8, gap=1.25)
    reg = inp("REG", 8, gap=1.25)
    din = inp("DATA", 8, gap=1.25)
    f = inp("F", 8, gap=1.25)
    names = ["L=LOW", "L=HIGH", "L=K", "K", "X=DATA", "DAA", "SUB", "USE C", "INC r", "D2", "D1", "D0", "OP7", "OP6",
             "ALU OP", "ADD", "ROTATE", "BITS", "CPL", "RLD RRD", "RRD", "M1", "M3"]
    i = {n: inp(n, colour="violet") for n in names}
    # flags used here
    sf = c.add(p.descs["8-1BIT"], -16.5, 5.5)
    # operands
    k8 = c.add(p.descs["FILL 8"], -13.0, 8.0)
    ls1 = c.add(p.descs["OR"], -16.0, 2.0)
    ls0 = c.add(p.descs["OR"], -16.0, 3.0)
    left = c.add(p.descs["SELECT 4"], -9.0, 10.0, label="LEFT")
    da = c.add(p.descs["DAA"], -13.0, 5.5)
    xm = c.add(p.descs["MUX 8"], -12.0, 0.5, label="REG/DATA")
    right = c.add(p.descs["MUX 8"], -9.0, 3.5, label="RIGHT")
    # units
    ar = c.add(p.descs["ARITHMETIC"], -2.0, 9.0)
    sh = c.add(p.descs["SHIFTER"], -2.0, 5.0)
    bu = c.add(p.descs["BIT UNIT"], -2.0, 1.5)
    nb = c.add(p.descs["NIBBLES"], -2.0, -2.0)
    an = c.add(p.descs["AND 8"], -2.0, -5.0)
    xo = c.add(p.descs["XOR 8"], -2.0, -7.0)
    orr = c.add(p.descs["OR 8"], -2.0, -9.0)
    code = c.add(p.descs["RESULT CODE"], -2.0, -12.0)
    sel = c.add(p.descs["SELECT 8"], 5.0, 1.0, label="RESULT")
    z = c.add(p.descs["IS ZERO"], 9.0, -2.0)
    par = c.add(p.descs["PARITY"], 9.0, -4.0)
    res = c.output("RESULT", 12.0, 1.0, bits=8)
    outs = {n: c.output(n, 12.0, yy) for n, yy in
            (("CARRY", 9.0), ("OVER", 8.0), ("HALF", 7.0), ("SHIFTED", 5.0), ("DAA CARRY", 3.5), ("ZERO", -2.0), ("PARITY", -4.0))}
    c.wire(f, sf["IN"])
    c.wire(a, left["IN0"], da["A"], nb["A"])
    c.wire(pl, left["IN1"])
    c.wire(ph, left["IN2"])
    c.wire(i["K"], k8["IN"])
    c.wire(k8["OUT"], left["IN3"])
    c.wire(i["L=LOW"], ls0["A"])
    c.wire(i["L=HIGH"], ls1["A"])
    c.wire(i["L=K"], ls0["B"], ls1["B"])
    c.wire(ls1["OUT"], left["S1"])
    c.wire(ls0["OUT"], left["S0"])
    c.wire(sf["OUT E"], da["H FLAG"])
    c.wire(sf["OUT A"], da["C FLAG"], ar["C FLAG"], sh["C FLAG"])
    c.wire(reg, xm["A"])
    c.wire(din, xm["B"])
    c.wire(i["X=DATA"], xm["SEL"])
    c.wire(xm["OUT"], right["A"])
    c.wire(da["ADD"], right["B"])
    c.wire(i["DAA"], right["SEL"])
    c.wire(left["OUT"], ar["L"], an["A"], xo["A"], orr["A"])
    c.wire(right["OUT"], ar["X"], sh["X"], bu["X"], nb["X"], an["B"], xo["B"], orr["B"])
    c.wire(i["SUB"], ar["SUB"])
    c.wire(i["USE C"], ar["USE C"])
    c.wire(i["INC r"], ar["+1"])
    c.wire(i["D2"], sh["D2"], bu["D2"], code["D2"])
    c.wire(i["D1"], sh["D1"], bu["D1"], code["D1"])
    c.wire(i["D0"], sh["D0"], bu["D0"], code["D0"])
    c.wire(i["OP7"], bu["OP7"])
    c.wire(i["OP6"], bu["OP6"])
    c.wire(i["RLD RRD"], nb["RLD RRD"])
    c.wire(i["RRD"], nb["RRD"])
    c.wire(i["M1"], nb["M1"])
    c.wire(i["M3"], nb["M3"])
    for n in ("ALU OP", "ADD", "ROTATE", "BITS", "CPL"):
        c.wire(i[n], code[n])
    c.wire(ar["SUM"], sel["IN0"], sel["IN7"])
    c.wire(sh["OUT"], sel["IN1"])
    c.wire(bu["OUT"], sel["IN2"])
    c.wire(nb["OUT"], sel["IN3"])
    c.wire(an["OUT"], sel["IN4"])
    c.wire(xo["OUT"], sel["IN5"])
    c.wire(orr["OUT"], sel["IN6"])
    for n in ("S2", "S1", "S0"):
        c.wire(code[n], sel[n])
    c.wire(sel["OUT"], res, z["A"], par["A"])
    c.wire(ar["CARRY"], outs["CARRY"])
    c.wire(ar["OVERFLOW"], outs["OVER"])
    c.wire(ar["HALF"], outs["HALF"])
    c.wire(sh["C OUT"], outs["SHIFTED"])
    c.wire(da["CARRY"], outs["DAA CARRY"])
    c.wire(z["ZERO"], outs["ZERO"])
    c.wire(par["EVEN"], outs["PARITY"])
    return c


# ---- Registers ----

def pair(p):
    # A 16-bit register that is also two 8-bit ones. W PAIR stores the sum of the address
    # unit in both halves; W HI and W LO store the result of the ALU in one of them.
    c = Chip("PAIR", "memory", pitch=0.25)
    ih = c.input("SUM HI", -8.0, 3.5, bits=8)
    il = c.input("SUM LO", -8.0, -2.5, bits=8)
    y = c.input("BYTE", -8.0, 0.5, bits=8)
    wh = c.input("W HI", -8.0, 2.0, colour="green")
    wp = c.input("W PAIR", -8.0, -0.75, colour="green")
    wl = c.input("W LO", -8.0, -4.0, colour="green")
    clk = c.input("CLK", -8.0, -5.0, colour="yellow")
    mh = c.add(p.descs["MUX 8"], -2.5, 3.0)
    ml = c.add(p.descs["MUX 8"], -2.5, -2.0)
    oh = c.add(p.descs["OR"], -2.5, 1.25)
    ol = c.add(p.descs["OR"], -2.5, -3.75)
    rh = c.add(p.descs["REGISTER 8"], 1.5, 2.5, label="HIGH")
    rl = c.add(p.descs["REGISTER 8"], 1.5, -2.5, label="LOW")
    qh = c.output("HI", 5.0, 2.5, bits=8)
    ql = c.output("LO", 5.0, -2.5, bits=8)
    c.wire(ih, mh["B"])
    c.wire(il, ml["B"])
    c.wire(y, mh["A"], ml["A"])
    c.wire(wp, mh["SEL"], ml["SEL"], oh["B"], ol["A"])
    c.wire(wh, oh["A"])
    c.wire(wl, ol["B"])
    c.wire(oh["OUT"], rh["LOAD"])
    c.wire(ol["OUT"], rl["LOAD"])
    c.wire(mh["OUT"], rh["D"])
    c.wire(ml["OUT"], rl["D"])
    c.wire(clk, rh["CLK"], rl["CLK"])
    c.wire(rh["Q"], qh)
    c.wire(rl["Q"], ql)
    return c


def swap2(p):
    # A and B, or B and A when SWAP is 1.
    c = Chip("SWAP", "gate2")
    a = c.input("A", -3.5, 0.75)
    b = c.input("B", -3.5, -0.25)
    s = c.input("SWAP", -3.5, -1.0, colour="blue")
    m1 = c.add(p.descs["MUX"], 0.5, 0.625)
    m2 = c.add(p.descs["MUX"], 0.5, -0.875)
    qa = c.output("QA", 3.0, 0.625)
    qb = c.output("QB", 3.0, -0.875)
    c.wire(a, m1["A"], m2["B"])
    c.wire(b, m2["A"], m1["B"])
    c.wire(s, m1["SEL"], m2["SEL"])
    c.wire(m1["OUT"], qa)
    c.wire(m2["OUT"], qb)
    return c


def bank(p):
    # BC, DE and HL. EX DE,HL does not move any data: it turns a switch that makes the two
    # pairs answer to each other's number (as in the real chip).
    c = Chip("BANK", "memory", pitch=0.25)
    ih = c.input("SUM HI", -22.0, 11.0, bits=8)
    il = c.input("SUM LO", -22.0, 9.75, bits=8)
    by = c.input("BYTE", -22.0, 8.5, bits=8)
    names = ["WP1", "WP0", "WP ON", "WB2", "WB1", "WB0", "WB ON", "RP1", "RP0", "RB2", "RB1", "RB0"]
    i = {n: c.input(n, -22.0, 6.0 - k * 0.875, colour="green" if "ON" in n else "blue") for k, n in enumerate(names)}
    ex = c.input("EX DE,HL", -22.0, -7.5, colour="violet")
    run = c.input("RUN", -22.0, -8.5, colour="green")
    clk = c.input("CLK", -22.0, -9.5, colour="yellow")
    # the switch: flips on EX DE,HL
    flip = c.add(p.descs["XOR"], -18.0, -7.5)
    sw = c.add(p.descs["STATE"], -15.5, -7.75, label="SWITCH")
    s = [c.add(p.descs["SWAP"], -11.0, yy) for yy in (5.5, 2.5, -1.0, -4.0)]
    dp = c.add(p.descs["DECODER 2"], -7.5, 5.5)
    db = c.add(p.descs["DECODER 3"], -7.5, 1.0)
    pairs = [c.add(p.descs["PAIR"], 0.0, 8.0 - k * 5.0, label=n) for k, n in enumerate(("BC", "DE", "HL"))]
    rh = c.add(p.descs["SELECT 4"], 7.0, 8.0)
    rl = c.add(p.descs["SELECT 4"], 7.0, 3.5)
    bh = c.add(p.descs["SELECT 4"], 7.0, -1.0)
    bl = c.add(p.descs["SELECT 4"], 7.0, -5.5)
    bm = c.add(p.descs["MUX 8"], 11.0, -3.0)
    oh = c.output("PAIR HI", 15.0, 8.0, bits=8)
    ol = c.output("PAIR LO", 15.0, 3.5, bits=8)
    ob = c.output("REG", 15.0, -3.0, bits=8)
    c.wire(ex, flip["A"])
    c.wire(flip["OUT"], sw["D"])
    c.wire(run, sw["RUN"])
    c.wire(clk, sw["CLK"], *[q["CLK"] for q in pairs])
    c.wire(sw["Q"], flip["B"], *[q["SWAP"] for q in s])
    for q, (hi, lo) in zip(s, (("WP1", "WP0"), ("WB2", "WB1"), ("RP1", "RP0"), ("RB2", "RB1"))):
        c.wire(i[hi], q["A"])
        c.wire(i[lo], q["B"])
    c.wire(s[0]["QA"], dp["A1"])
    c.wire(s[0]["QB"], dp["A0"])
    c.wire(i["WP ON"], dp["EN"])
    c.wire(s[1]["QA"], db["A2"])
    c.wire(s[1]["QB"], db["A1"])
    c.wire(i["WB0"], db["A0"])
    c.wire(i["WB ON"], db["EN"])
    for k, q in enumerate(pairs):
        c.wire(dp[f"Y{k}"], q["W PAIR"])
        c.wire(db[f"Y{2 * k}"], q["W HI"])
        c.wire(db[f"Y{2 * k + 1}"], q["W LO"])
        c.wire(q["HI"], rh[f"IN{k}"], bh[f"IN{k}"])
        c.wire(q["LO"], rl[f"IN{k}"], bl[f"IN{k}"])
    c.wire(ih, *[q["SUM HI"] for q in pairs])
    c.wire(il, *[q["SUM LO"] for q in pairs])
    c.wire(by, *[q["BYTE"] for q in pairs])
    c.wire(s[2]["QA"], rh["S1"], rl["S1"])
    c.wire(s[2]["QB"], rh["S0"], rl["S0"])
    c.wire(s[3]["QA"], bh["S1"], bl["S1"])
    c.wire(s[3]["QB"], bh["S0"], bl["S0"])
    c.wire(bh["OUT"], bm["A"])
    c.wire(bl["OUT"], bm["B"])
    c.wire(i["RB0"], bm["SEL"])
    c.wire(rh["OUT"], oh)
    c.wire(rl["OUT"], ol)
    c.wire(bm["OUT"], ob)
    return c


PORTS = ["WP1", "WP0", "WP ON", "WB2", "WB1", "WB0", "WB ON", "RP1", "RP0", "RB2", "RB1", "RB0"]


def general(p):
    # Two banks of BC, DE and HL. EXX turns a switch that picks the one in use.
    c = Chip("GENERAL REGISTERS", "memory", pitch=0.25)
    data = {n: c.input(n, -14.0, 10.0 - k * 1.25, bits=8) for k, n in enumerate(("SUM HI", "SUM LO", "BYTE"))}
    i = {n: c.input(n, -14.0, 6.0 - k * 0.75, colour="green" if "ON" in n else "blue") for k, n in enumerate(PORTS)}
    ex = c.input("EX DE,HL", -14.0, -4.0, colour="violet")
    exx = c.input("EXX", -14.0, -5.0, colour="violet")
    run = c.input("RUN", -14.0, -6.0, colour="green")
    clk = c.input("CLK", -14.0, -7.0, colour="yellow")
    flip = c.add(p.descs["XOR"], -10.0, -5.0)
    sw = c.add(p.descs["STATE"], -7.5, -5.5, label="SWITCH")
    inv = c.add(p.descs["NOT"], -5.0, -7.0)
    gates = {}
    for k, (n, src) in enumerate((("WP ON", "WP ON"), ("WB ON", "WB ON"), ("EX DE,HL", "EX DE,HL"))):
        gates[n] = (c.add(p.descs["AND"], -5.0, 5.0 - k * 1.0), c.add(p.descs["AND"], -5.0, -0.5 - k * 1.0))
    b = [c.add(p.descs["BANK"], 1.0, 5.0, label="MAIN"), c.add(p.descs["BANK"], 1.0, -3.5, label="OTHER")]
    outs = ["PAIR HI", "PAIR LO", "REG"]
    m = [c.add(p.descs["MUX 8"], 6.0, 5.0 - k * 4.0) for k in range(3)]
    o = [c.output(n, 9.5, 5.0 - k * 4.0, bits=8) for k, n in enumerate(outs)]
    c.wire(exx, flip["A"])
    c.wire(flip["OUT"], sw["D"])
    c.wire(run, sw["RUN"], b[0]["RUN"], b[1]["RUN"])
    c.wire(clk, sw["CLK"], b[0]["CLK"], b[1]["CLK"])
    c.wire(sw["Q"], flip["B"], inv["IN"], *[g[1]["A"] for g in gates.values()], *[q["SEL"] for q in m])
    c.wire(inv["OUT"], *[g[0]["A"] for g in gates.values()])
    c.wire(i["WP ON"], *[g["B"] for g in gates["WP ON"]])
    c.wire(i["WB ON"], *[g["B"] for g in gates["WB ON"]])
    c.wire(ex, *[g["B"] for g in gates["EX DE,HL"]])
    for n, g in gates.items():
        c.wire(g[0]["OUT"], b[0][n])
        c.wire(g[1]["OUT"], b[1][n])
    for n in ("WP1", "WP0", "WB2", "WB1", "WB0", "RP1", "RP0", "RB2", "RB1", "RB0"):
        c.wire(i[n], b[0][n], b[1][n])
    for n in data:
        c.wire(data[n], b[0][n], b[1][n])
    for k, n in enumerate(outs):
        c.wire(b[0][n], m[k]["A"])
        c.wire(b[1][n], m[k]["B"])
        c.wire(m[k]["OUT"], o[k])
    return c


def index_registers(p):
    # IX and IY. They stand in for HL after a DD or FD prefix.
    c = Chip("INDEX REGISTERS", "memory", pitch=0.25)
    data = {n: c.input(n, -12.0, 8.0 - k * 1.25, bits=8) for k, n in enumerate(("SUM HI", "SUM LO", "BYTE"))}
    names = ["IY", "W PAIR", "W HI", "W LO", "RB0"]
    i = {n: c.input(n, -12.0, 3.0 - k * 0.875, colour="blue" if n in ("IY", "RB0") else "green") for k, n in enumerate(names)}
    clk = c.input("CLK", -12.0, -5.0, colour="yellow")
    inv = c.add(p.descs["NOT"], -9.0, 0.5)
    r = [c.add(p.descs["PAIR"], 0.0, 4.5, label="IX"), c.add(p.descs["PAIR"], 0.0, -3.0, label="IY")]
    for k, n in enumerate(("W PAIR", "W HI", "W LO")):
        g = [c.add(p.descs["AND"], -5.0, 3.5 - k * 1.0), c.add(p.descs["AND"], -5.0, -3.0 - k * 1.0)]
        c.wire(i[n], g[0]["B"], g[1]["B"])
        c.wire(inv["OUT"], g[0]["A"])
        c.wire(i["IY"], g[1]["A"])
        c.wire(g[0]["OUT"], r[0][n])
        c.wire(g[1]["OUT"], r[1][n])
    c.wire(i["IY"], inv["IN"])
    mh = c.add(p.descs["MUX 8"], 5.0, 4.0)
    ml = c.add(p.descs["MUX 8"], 5.0, 0.0)
    mb = c.add(p.descs["MUX 8"], 8.5, -3.0)
    oh = c.output("PAIR HI", 12.0, 4.0, bits=8)
    ol = c.output("PAIR LO", 12.0, 0.0, bits=8)
    ob = c.output("REG", 12.0, -3.0, bits=8)
    c.wire(i["IY"], mh["SEL"], ml["SEL"])
    c.wire(clk, r[0]["CLK"], r[1]["CLK"])
    for n in data:
        c.wire(data[n], r[0][n], r[1][n])
    c.wire(r[0]["HI"], mh["A"])
    c.wire(r[1]["HI"], mh["B"])
    c.wire(r[0]["LO"], ml["A"])
    c.wire(r[1]["LO"], ml["B"])
    c.wire(mh["OUT"], oh, mb["A"])
    c.wire(ml["OUT"], ol, mb["B"])
    c.wire(i["RB0"], mb["SEL"])
    c.wire(mb["OUT"], ob)
    return c


def refresh(p):
    # R counts the opcodes fetched (its low 7 bits; the real chip refreshes the memory
    # with it). LD R,A sets all 8 bits.
    c = Chip("REFRESH", "count", pitch=0.25)
    by = c.input("BYTE", -11.0, 2.5, bits=8)
    st = c.input("STORE", -11.0, -1.0, colour="green")
    cnt = c.input("COUNT", -11.0, -2.0, colour="green")
    clk = c.input("CLK", -11.0, -3.0, colour="yellow")
    inc = c.add(p.descs["INC 8"], -7.0, 5.0)
    s1 = c.add(p.descs["8-1BIT"], -4.25, 5.0)
    s0 = c.add(p.descs["8-1BIT"], -7.0, 8.0)
    m = c.add(p.descs["1-8BIT"], -1.0, 5.0)
    mx = c.add(p.descs["MUX 8"], 2.0, 3.0)
    o = c.add(p.descs["OR"], 2.0, -1.5)
    r = c.add(p.descs["REGISTER 8"], 5.0, 2.0, label="R")
    q = c.output("R", 9.0, 2.0, bits=8)
    c.wire(r["Q"], q, inc["A"], s0["IN"])
    c.wire(inc["OUT"], s1["IN"])
    c.wire(s0["OUT H"], m["IN H"])
    for b in "GFEDCBA":
        c.wire(s1[f"OUT {b}"], m[f"IN {b}"])
    c.wire(m["OUT"], mx["A"])
    c.wire(by, mx["B"])
    c.wire(st, mx["SEL"], o["A"])
    c.wire(cnt, o["B"])
    c.wire(o["OUT"], r["LOAD"])
    c.wire(mx["OUT"], r["D"])
    c.wire(clk, r["CLK"])
    return c


def special(p):
    # The registers with one job: SP the stack, PC the program, WZ a scratch pair for
    # addresses and values on their way (its low half is TEMP), I and R.
    c = Chip("SPECIAL REGISTERS", "memory", pitch=0.25)
    data = {n: c.input(n, -18.0, 12.0 - k * 1.25, bits=8) for k, n in enumerate(("SUM HI", "SUM LO", "BYTE"))}
    names = ["WP2", "WP1", "WP0", "WP ON", "WB3", "WB2", "WB1", "WB0", "WB ON", "COUNT R"]
    i = {n: c.input(n, -18.0, 8.0 - k * 0.875, colour="green" if "ON" in n or n == "COUNT R" else "blue") for k, n in enumerate(names)}
    run = c.input("RUN", -18.0, -5.0, colour="green")
    clk = c.input("CLK", -18.0, -6.0, colour="yellow")
    dp = c.add(p.descs["DECODER 3"], -12.0, 7.0)
    n3 = c.add(p.descs["NOT"], -14.5, 0.0)
    hi = c.add(p.descs["AND"], -12.5, 2.0)
    lo = c.add(p.descs["AND"], -12.5, 0.0)
    db = c.add(p.descs["DECODER 3"], -9.0, 2.5)
    d0 = c.add(p.descs["DECODER 3"], -9.0, -2.5)
    sp = c.add(p.descs["PAIR"], 0.0, 9.0, label="SP")
    wz = c.add(p.descs["PAIR"], 0.0, 4.0, label="WZ")
    rf = c.add(p.descs["FILL 8"], -5.0, -3.0)
    gh = c.add(p.descs["AND 8"], -2.0, -1.0)
    gl = c.add(p.descs["AND 8"], -2.0, -4.0)
    ph = c.add(p.descs["REGISTER 8"], 1.5, -1.5, label="PC HIGH")
    pl = c.add(p.descs["REGISTER 8"], 1.5, -4.5, label="PC LOW")
    ir = c.add(p.descs["REGISTER 8"], 1.5, -7.5, label="I")
    rr = c.add(p.descs["REFRESH"], 1.5, -10.5)
    outs = {}
    for k, n in enumerate(("SP HI", "SP LO", "W", "TEMP", "PC HI", "PC LO", "I", "R")):
        outs[n] = c.output(n, 7.0, 9.5 - k * 2.5, bits=8)
    la = c.output("LOAD A", 7.0, -11.0)
    for k, n in enumerate(("WP2", "WP1", "WP0")):
        c.wire(i[n], dp[f"A{2 - k}"])
    c.wire(i["WP ON"], dp["EN"])
    c.wire(i["WB3"], n3["IN"], hi["A"])
    c.wire(n3["OUT"], lo["A"])
    c.wire(i["WB ON"], hi["B"], lo["B"])
    for k, n in enumerate(("WB2", "WB1", "WB0")):
        c.wire(i[n], db[f"A{2 - k}"], d0[f"A{2 - k}"])
    c.wire(hi["OUT"], db["EN"])
    c.wire(lo["OUT"], d0["EN"])
    c.wire(dp["Y3"], sp["W PAIR"])
    c.wire(dp["Y4"], wz["W PAIR"])
    c.wire(dp["Y5"], ph["LOAD"], pl["LOAD"])
    c.wire(db["Y0"], wz["W HI"])
    c.wire(db["Y1"], rr["STORE"])
    c.wire(db["Y4"], ir["LOAD"])
    c.wire(db["Y6"], sp["W HI"])
    c.wire(db["Y7"], sp["W LO"])
    c.wire(d0["Y6"], wz["W LO"])
    c.wire(d0["Y7"], la)
    c.wire(data["SUM HI"], sp["SUM HI"], wz["SUM HI"], gh["A"])
    c.wire(data["SUM LO"], sp["SUM LO"], wz["SUM LO"], gl["A"])
    c.wire(data["BYTE"], sp["BYTE"], wz["BYTE"], ir["D"], rr["BYTE"])
    c.wire(run, rf["IN"])
    c.wire(rf["OUT"], gh["B"], gl["B"])
    c.wire(gh["OUT"], ph["D"])
    c.wire(gl["OUT"], pl["D"])
    c.wire(i["COUNT R"], rr["COUNT"])
    c.wire(clk, sp["CLK"], wz["CLK"], ph["CLK"], pl["CLK"], ir["CLK"], rr["CLK"])
    for ref, n in ((sp["HI"], "SP HI"), (sp["LO"], "SP LO"), (wz["HI"], "W"), (wz["LO"], "TEMP"),
                   (ph["Q"], "PC HI"), (pl["Q"], "PC LO"), (ir["Q"], "I"), (rr["R"], "R")):
        c.wire(ref, outs[n])
    return c


def vector(p):
    # Where restarts and interrupts go: RST 0-7 to 00, 08 ... 38 (and an interrupt in mode 1
    # to 38), NMI to 66. In interrupt mode 2 it is the address in the table: I and TEMP.
    c = Chip("VECTOR", "decode", pitch=0.25)
    ireg = c.input("I", -9.0, 5.0, bits=8)
    tmp = c.input("TEMP", -9.0, 1.0, bits=8)
    im2 = c.input("INT IM2", -9.0, 3.0, colour="violet")
    nmi = c.input("NMI", -9.0, -1.5, colour="violet")
    d = [c.input(n, -9.0, -2.5 - k * 0.75, colour="blue") for k, n in enumerate(("D2", "D1", "D0"))]
    f = c.add(p.descs["FILL 8"], -5.0, 3.0)
    g = c.add(p.descs["AND 8"], 2.0, 4.0)
    inv = c.add(p.descs["NOT"], -6.0, -1.5)
    a1 = c.add(p.descs["AND"], -3.0, -2.5)
    a0 = c.add(p.descs["AND"], -3.0, -3.75)
    m = c.add(p.descs["1-8BIT"], 0.0, -2.0)
    mx = c.add(p.descs["MUX 8"], 3.5, 0.0)
    oh = c.output("HI", 7.5, 4.0, bits=8)
    ol = c.output("LO", 7.5, 0.0, bits=8)
    c.wire(im2, f["IN"], mx["SEL"])
    c.wire(ireg, g["A"])
    c.wire(f["OUT"], g["B"])
    c.wire(g["OUT"], oh)
    c.wire(nmi, inv["IN"], m["IN G"], m["IN C"], m["IN B"])
    c.wire(d[0], m["IN F"])
    c.wire(d[1], a1["A"])
    c.wire(d[2], a0["A"])
    c.wire(inv["OUT"], a1["B"], a0["B"])
    c.wire(a1["OUT"], m["IN E"])
    c.wire(a0["OUT"], m["IN D"])
    c.wire(m["OUT"], mx["A"])
    c.wire(tmp, mx["B"])
    c.wire(mx["OUT"], ol)
    return c


def registers(p):
    # All registers behind three doors: one pair for the address (RP), one byte for the ALU
    # (RB), and on the clock one pair (WP) and one byte (WB) are written.
    c = Chip("REGISTERS", "memory", pitch=0.25)
    yy = 20.0
    def inp(name, bits=1, colour="blue"):
        nonlocal yy
        r = c.input(name, -26.0, yy, bits=bits, colour=colour)
        yy -= 1.25 if bits == 8 else 0.875
        return r
    data = {n: inp(n, 8, "red") for n in ("SUM HI", "SUM LO", "BYTE")}
    a, f = inp("A", 8, "red"), inp("F", 8, "red")
    codes = ["WP2", "WP1", "WP0", "WP ON", "WB3", "WB2", "WB1", "WB0", "WB ON",
             "RP2", "RP1", "RP0", "RB3", "RB2", "RB1", "RB0"]
    i = {n: inp(n, colour="green" if "ON" in n else "blue") for n in codes}
    i.update({n: inp(n, colour="violet") for n in ("IX/IY", "IY", "INDEX BYTE", "EX DE,HL", "EXX", "INT IM2", "NMI ACTIVE", "D2", "D1", "D0")})
    cnt, run, clk = inp("COUNT R", colour="green"), inp("RUN", colour="green"), inp("CLK", colour="yellow")
    ix = c.add(p.descs["INDEX CONTROL"], -16.0, -8.0)
    gen = c.add(p.descs["GENERAL REGISTERS"], -5.0, 13.0)
    ind = c.add(p.descs["INDEX REGISTERS"], -5.0, 0.0)
    spc = c.add(p.descs["SPECIAL REGISTERS"], -5.0, -10.0)
    vec = c.add(p.descs["VECTOR"], 2.0, -14.0)
    # the pair for the address
    names = ("HI", "LO")
    ob = c.output("REG", 22.0, -8.0, bits=8)
    outs = {}
    for k, n in enumerate(names):
        y0 = 14.0 - 10.0 * k
        m1 = c.add(p.descs["MUX 8"], 6.0, y0, label="INDEX?")
        m2 = c.add(p.descs["MUX 8"], 9.5, y0 - 1.0, label="SP?")
        s4 = c.add(p.descs["SELECT 4"], 9.5, y0 - 5.0)
        m3 = c.add(p.descs["MUX 8"], 14.0, y0 - 2.5)
        o = c.output(f"PAIR {n}", 22.0, y0 - 2.5, bits=8)
        c.wire(gen[f"PAIR {n}"], m1["A"])
        c.wire(ind[f"PAIR {n}"], m1["B"])
        c.wire(m1["OUT"], m2["A"])
        c.wire(spc[f"SP {n}"], m2["B"])
        c.wire(spc["W" if n == "HI" else "TEMP"], s4["IN0"])
        c.wire(spc[f"PC {n}"], s4["IN1"])
        c.wire(vec[n], s4["IN2"])
        c.wire(a if n == "HI" else spc["TEMP"], s4["IN3"])
        c.wire(m2["OUT"], m3["A"])
        c.wire(s4["OUT"], m3["B"])
        c.wire(m3["OUT"], o)
        c.wire(ix["READ PAIR"], m1["SEL"])
        c.wire(ix["READ SP"], m2["SEL"])
        c.wire(i["RP1"], s4["S1"])
        c.wire(i["RP0"], s4["S0"])
        c.wire(i["RP2"], m3["SEL"])
    # the byte for the ALU
    b1 = c.add(p.descs["MUX 8"], 6.0, -7.0, label="INDEX?")
    b2 = c.add(p.descs["MUX 8"], 6.0, -10.0)
    b3 = c.add(p.descs["MUX 8"], 9.5, -8.0)
    s8 = c.add(p.descs["SELECT 8"], 9.5, -14.0)
    b4 = c.add(p.descs["MUX 8"], 14.0, -8.0)
    c.wire(gen["REG"], b1["A"])
    c.wire(ind["REG"], b1["B"])
    c.wire(ix["READ REG"], b1["SEL"])
    c.wire(spc["TEMP"], b2["A"])
    c.wire(a, b2["B"])
    c.wire(i["RB0"], b2["SEL"], s8["S0"])
    c.wire(b1["OUT"], b3["A"])
    c.wire(b2["OUT"], b3["B"])
    c.wire(ix["READ A/T"], b3["SEL"])
    for k, src in enumerate((spc["W"], spc["R"], spc["PC HI"], spc["PC LO"], spc["I"], f, spc["SP HI"], spc["SP LO"])):
        c.wire(src, s8[f"IN{k}"])
    c.wire(i["RB2"], s8["S2"])
    c.wire(i["RB1"], s8["S1"])
    c.wire(b3["OUT"], b4["A"])
    c.wire(s8["OUT"], b4["B"])
    c.wire(i["RB3"], b4["SEL"])
    c.wire(b4["OUT"], ob)
    o_a = c.output("LOAD A", 22.0, -18.0)
    c.wire(spc["LOAD A"], o_a)
    # writing
    for n in data:
        c.wire(data[n], gen[n], ind[n], spc[n])
    c.wire(clk, gen["CLK"], ind["CLK"], spc["CLK"])
    c.wire(run, gen["RUN"], spc["RUN"])
    c.wire(cnt, spc["COUNT R"])
    for n in ("WP2", "WP1", "WP0", "WP ON", "WB3", "WB2", "WB1", "WB0", "WB ON"):
        c.wire(i[n], spc[n])
    for n in ("WP1", "WP0", "WB2", "WB1", "WB0", "RP1", "RP0", "RB2", "RB1", "RB0"):
        c.wire(i[n], gen[n])
    c.wire(i["RB0"], ind["RB0"])
    for n in ("WP2", "WP1", "WP0", "WP ON", "WB3", "WB2", "WB1", "WB0", "WB ON", "RP2", "RP1", "RP0", "RB2", "RB1"):
        c.wire(i[n], ix[n])
    c.wire(i["IX/IY"], ix["IX/IY"])
    c.wire(i["INDEX BYTE"], ix["INDEX BYTE"])
    c.wire(ix["GEN PAIR"], gen["WP ON"])
    c.wire(ix["GEN BYTE"], gen["WB ON"])
    c.wire(ix["W PAIR"], ind["W PAIR"])
    c.wire(ix["W HI"], ind["W HI"])
    c.wire(ix["W LO"], ind["W LO"])
    c.wire(i["IY"], ind["IY"])
    c.wire(i["EX DE,HL"], gen["EX DE,HL"])
    c.wire(i["EXX"], gen["EXX"])
    c.wire(spc["I"], vec["I"])
    c.wire(spc["TEMP"], vec["TEMP"])
    c.wire(i["INT IM2"], vec["INT IM2"])
    c.wire(i["NMI ACTIVE"], vec["NMI"])
    for n in ("D2", "D1", "D0"):
        c.wire(i[n], vec[n])
    return c


# When HL means IX or IY. INDEX BYTE: H and L do too (not in instructions that work on (IX+d)).
INDEX_CONTROL = [
    ("GEN_PAIR", "WPE !WP2 !WP1 | WPE !WP2 !IDX"),
    ("GEN_BYTE", "WBE !WB3 !WB2 | WBE !WB3 !INDEX_BYTE"),
    ("W_PAIR", "WPE !WP2 WP1 !WP0 IDX"),
    ("W_HI", "WBE !WB3 WB2 !WB1 !WB0 INDEX_BYTE"),
    ("W_LO", "WBE !WB3 WB2 !WB1 WB0 INDEX_BYTE"),
    ("READ_PAIR", "!RP2 RP1 !RP0 IDX"),
    ("READ_SP", "RP1 RP0"),
    ("READ_REG", "RB2 !RB1 INDEX_BYTE"),
    ("READ_A/T", "RB2 RB1"),
]


# ---- The address unit ----

def offset(p):
    # What is added to the address: 0, 1, -1, -2 or the displacement d, as 16 bits.
    c = Chip("OFFSET", "arith", pitch=0.25)
    d = c.input("d", -10.0, 2.0, bits=8)
    n = {k: c.input(k, -10.0, -1.0 - i * 0.875, colour="violet") for i, k in enumerate(("+d", "-1", "-2", "+1"))}
    use = c.add(p.descs["FILL 8"], -6.0, -1.0)
    g = c.add(p.descs["AND 8"], -3.0, 1.5)
    s = c.add(p.descs["8-1BIT"], 0.0, 1.5)
    neg = c.add(p.descs["OR"], -4.0, -3.0, label="MINUS")
    b0 = c.add(p.descs["OR"], -4.0, -4.5)
    lo = c.add(p.descs["1-8BIT"], 5.5, 1.5)
    ors = [c.add(p.descs["OR"], 3.0, 3.75 - k * 0.75) for k in range(8)]
    hi_f = c.add(p.descs["FILL 8"], 5.5, 5.5)
    ql = c.output("LO", 8.5, 1.5, bits=8)
    qh = c.output("HI", 8.5, 5.5, bits=8)
    c.wire(d, g["A"])
    c.wire(n["+d"], use["IN"])
    c.wire(use["OUT"], g["B"])
    c.wire(g["OUT"], s["IN"])
    c.wire(n["-1"], neg["A"], b0["A"])
    c.wire(n["-2"], neg["B"])
    c.wire(n["+1"], b0["B"])
    for k, b in enumerate(HI2LO):
        c.wire(s[f"OUT {b}"], ors[k]["A"])
        c.wire(b0["OUT"] if b == "A" else neg["OUT"], ors[k]["B"])
        c.wire(ors[k]["OUT"], lo[f"IN {b}"])
    c.wire(ors[0]["OUT"], hi_f["IN"])
    c.wire(lo["OUT"], ql)
    c.wire(hi_f["OUT"], qh)
    return c


def address_unit(p):
    # Adds a small number to the address pair in the same step the address is used: PC+1,
    # SP-1, HL+1, IX+d. ADDRESS is the pair itself, or the sum when USE SUM is 1.
    c = Chip("ADDRESS UNIT", "arith", pitch=0.375)
    ph = c.input("PAIR HI", -12.0, 5.0, bits=8)
    pl = c.input("PAIR LO", -12.0, 2.0, bits=8)
    din = c.input("DATA", -12.0, -1.0, bits=8)
    ld = c.input("LOAD d", -12.0, -2.5, colour="green")
    clk = c.input("CLK", -12.0, -3.25, colour="yellow")
    n = {k: c.input(k, -12.0, -4.5 - i * 0.75, colour="violet") for i, k in enumerate(("+d", "-1", "PC-2", "+1"))}
    use = c.input("USE SUM", -12.0, -8.5, colour="violet")
    dr = c.add(p.descs["REGISTER 8"], -8.0, -2.0, label="d")
    of = c.add(p.descs["OFFSET"], -4.0, -3.0)
    lo = c.add(p.descs["ADDER 8"], 0.0, 0.0)
    hi = c.add(p.descs["ADDER 8"], 0.0, 4.0)
    mh = c.add(p.descs["MUX 8"], 4.0, 5.0)
    ml = c.add(p.descs["MUX 8"], 4.0, 1.0)
    zh = c.add(p.descs["IS ZERO"], 4.0, -3.0)
    zl = c.add(p.descs["IS ZERO"], 4.0, -5.0)
    nz = c.add(p.descs["NAND"], 6.5, -4.0)
    oah = c.output("ADDRESS HI", 9.0, 5.0, bits=8)
    oal = c.output("ADDRESS LO", 9.0, 1.0, bits=8)
    osh = c.output("SUM HI", 9.0, 3.0, bits=8)
    osl = c.output("SUM LO", 9.0, -1.0, bits=8)
    onz = c.output("SUM<>0", 9.0, -4.0)
    c.wire(din, dr["D"])
    c.wire(ld, dr["LOAD"])
    c.wire(clk, dr["CLK"])
    c.wire(dr["Q"], of["d"])
    for k in n:
        c.wire(n[k], of["-2" if k == "PC-2" else k])
    c.wire(pl, lo["A"], ml["A"])
    c.wire(ph, hi["A"], mh["A"])
    c.wire(of["LO"], lo["B"])
    c.wire(of["HI"], hi["B"])
    c.wire(lo["COUT"], hi["CIN"])
    c.wire(hi["SUM"], mh["B"], osh, zh["A"])
    c.wire(lo["SUM"], ml["B"], osl, zl["A"])
    c.wire(use, mh["SEL"], ml["SEL"])
    c.wire(mh["OUT"], oah)
    c.wire(ml["OUT"], oal)
    c.wire(zh["ZERO"], nz["IN B"])
    c.wire(zl["ZERO"], nz["IN A"])
    c.wire(nz["OUT"], onz)
    return c


# ---- A and F ----

def accumulator(p):
    # A and its twin A'. EX AF,AF' makes them change places in one tick.
    c = Chip("ACCUMULATOR", "memory", pitch=0.5)
    y = c.input("RESULT", -8.0, 1.5, bits=8)
    ld = c.input("LOAD", -8.0, -1.0, colour="green")
    ex = c.input("EX AF", -8.0, -1.75, colour="violet")
    clk = c.input("CLK", -8.0, -2.5, colour="yellow")
    m = c.add(p.descs["MUX 8"], -3.0, 1.0)
    o = c.add(p.descs["OR"], -3.0, -1.25)
    a = c.add(p.descs["REGISTER 8"], 1.0, 0.5, label="A")
    b = c.add(p.descs["REGISTER 8"], 1.0, -2.5, label="A'")
    q = c.output("A", 5.5, 0.5, bits=8)
    c.wire(y, m["A"])
    c.wire(b["Q"], m["B"])
    c.wire(ex, m["SEL"], o["B"], b["LOAD"])
    c.wire(ld, o["A"])
    c.wire(o["OUT"], a["LOAD"])
    c.wire(m["OUT"], a["D"])
    c.wire(a["Q"], q, b["D"])
    c.wire(clk, a["CLK"], b["CLK"])
    return c


def flag_register(p):
    # F: S Z 5 H 3 P/V N C. An instruction changes some of the flags; POP AF and EX AF,AF'
    # change all of them.
    c = Chip("FLAG REGISTER", "memory", pitch=0.25)
    new = c.input("NEW", -13.0, 5.0, bits=8)
    y = c.input("BYTE", -13.0, 3.0, bits=8)
    pop = c.input("POP AF", -13.0, 1.5, colour="violet")
    ex = c.input("EX AF", -13.0, 0.5, colour="violet")
    lds = {n: c.input(n, -13.0, -0.75 - k * 0.875, colour="green") for k, n in enumerate(("S Z", "H N", "P/V", "C"))}
    clk = c.input("CLK", -13.0, -5.0, colour="yellow")
    m1 = c.add(p.descs["MUX 8"], -8.5, 4.0)
    m2 = c.add(p.descs["MUX 8"], -5.0, 4.0)
    s = c.add(p.descs["8-1BIT"], -2.0, 4.0)
    allf = c.add(p.descs["OR"], -9.5, 0.0)
    gates = {}
    for k, n in enumerate(lds):
        o = c.add(p.descs["OR"], -5.0, 0.0 - k * 1.25)
        g = c.add(p.descs["CLOCK GATE"], -2.0, -0.125 - k * 1.25)
        c.wire(lds[n], o["B"])
        c.wire(o["OUT"], g["LOAD"])
        gates[n] = (o, g)
    c.wire(pop, m1["SEL"], allf["A"])
    old = c.add(p.descs["REGISTER 8"], 3.0, -6.0, label="F'")
    c.wire(ex, m2["SEL"], allf["B"], old["LOAD"])
    c.wire(allf["OUT"], *[o["A"] for o, _ in gates.values()])
    ffs = [c.add(p.descs["D FLIP-FLOP"], 3.0, 4.0 - k * 1.0) for k in range(8)]
    m = c.add(p.descs["1-8BIT"], 7.0, 0.5)
    q = c.output("F", 10.0, 0.5, bits=8)
    c.wire(new, m1["A"])
    c.wire(y, m1["B"])
    c.wire(m1["OUT"], m2["A"])
    c.wire(old["Q"], m2["B"])
    c.wire(m2["OUT"], s["IN"])
    group = ["S Z", "S Z", "H N", "H N", "H N", "P/V", "H N", "C"]
    for k, b in enumerate(HI2LO):
        c.wire(s[f"OUT {b}"], ffs[k]["D"])
        c.wire(gates[group[k]][1]["CLK'"], ffs[k]["CLK'"])
        c.wire(ffs[k]["Q"], m[f"IN {b}"])
    c.wire(m["OUT"], q, old["D"])
    c.wire(clk, *[g["CLK"] for _, g in gates.values()], old["CLK"])
    return c


def condition(p):
    # The condition of a jump, call or return: D2 D1 pick the flag (NZ Z NC C PO PE P M),
    # D0 the value it must have. SKIP is 1 when the condition does not hold.
    c = Chip("CONDITION", "decode", pitch=0.375)
    f = c.input("F", -10.0, 2.0, bits=8)
    x3 = c.input("11......", -10.0, -0.75, colour="violet")
    d2, d1, d0 = (c.input(n, -10.0, -1.5 - k * 0.75, colour="blue") for k, n in enumerate(("D2", "D1", "D0")))
    on = c.input("IF cc", -10.0, -4.0, colour="violet")
    s = c.add(p.descs["8-1BIT"], -7.0, 2.0)
    m0 = c.add(p.descs["MUX"], -2.0, 2.5, label="Z/C")
    m1 = c.add(p.descs["MUX"], -2.0, 0.75, label="PV/S")
    g = c.add(p.descs["AND"], -4.5, -1.0)
    m2 = c.add(p.descs["MUX"], 0.5, 1.5)
    x = c.add(p.descs["XOR"], 2.75, 0.5)
    a = c.add(p.descs["AND"], 4.75, -0.5)
    q = c.output("SKIP", 7.25, -0.5)
    c.wire(f, s["IN"])
    c.wire(s["OUT G"], m0["A"])
    c.wire(s["OUT A"], m0["B"])
    c.wire(s["OUT C"], m1["A"])
    c.wire(s["OUT H"], m1["B"])
    c.wire(d1, m0["SEL"], m1["SEL"])
    c.wire(x3, g["A"])
    c.wire(d2, g["B"])
    c.wire(g["OUT"], m2["SEL"])
    c.wire(m0["OUT"], m2["A"])
    c.wire(m1["OUT"], m2["B"])
    c.wire(m2["OUT"], x["A"])
    c.wire(d0, x["B"])
    c.wire(x["OUT"], a["A"])
    c.wire(on, a["B"])
    c.wire(a["OUT"], q)
    return c


# ---- Reading the instruction ----

def opcode_register(p):
    # In step M0 the opcode comes straight from the data bus, and is kept for the steps
    # after it. A halted processor sees NOP (00), an interrupt looks like RST 38 (FF).
    c = Chip("OPCODE", "decode", pitch=0.375)
    d = c.input("DATA", -10.0, 2.5, bits=8)
    m0 = c.input("M0", -10.0, -3.5, colour="green")
    it = c.input("INT", -10.0, 0.5, colour="violet")
    ht = c.input("HALTED", -10.0, -1.5, colour="violet")
    clk = c.input("CLK", -10.0, -4.5, colour="yellow")
    f1 = c.add(p.descs["FILL 8"], -7.0, 0.5)
    inv = c.add(p.descs["NOT"], -7.0, -1.5)
    f2 = c.add(p.descs["FILL 8"], -4.5, -1.5)
    o = c.add(p.descs["OR 8"], -4.0, 2.0)
    a = c.add(p.descs["AND 8"], -1.0, 1.5)
    r = c.add(p.descs["REGISTER 8"], 2.0, -2.5)
    m = c.add(p.descs["MUX 8"], 5.0, 0.0)
    q = c.output("OP", 8.5, 0.0, bits=8)
    c.wire(d, o["A"])
    c.wire(it, f1["IN"])
    c.wire(f1["OUT"], o["B"])
    c.wire(ht, inv["IN"])
    c.wire(inv["OUT"], f2["IN"])
    c.wire(o["OUT"], a["A"])
    c.wire(f2["OUT"], a["B"])
    c.wire(a["OUT"], r["D"], m["B"])
    c.wire(r["Q"], m["A"])
    c.wire(m0, r["LOAD"], m["SEL"])
    c.wire(clk, r["CLK"])
    c.wire(m["OUT"], q)
    return c


def opcode_fields(p):
    # The opcode as xx yyy zzz: each field decoded, and the single bits of yyy and zzz.
    c = Chip("OPCODE FIELDS", "decode", pitch=0.25)
    op = c.input("OP", -13.0, 8.0, bits=8)
    main = c.input("NO PREFIX", -13.0, 11.0, colour="violet")
    ed = c.input("ED", -13.0, 2.0, colour="violet")
    s = c.add(p.descs["8-1BIT"], -10.0, 8.0)
    one = c.add(p.descs["NOT"], -10.0, 5.0, label="1")
    dx = c.add(p.descs["DECODER 2"], -4.0, 11.0, label="xx")
    dg = c.add(p.descs["DECODER 2"], -4.0, 14.0, label="NO PREFIX xx")
    dy = c.add(p.descs["DECODER 3"], -4.0, 3.5, label="yyy")
    dz = c.add(p.descs["DECODER 3"], -4.0, -2.0, label="zzz")
    e1 = c.add(p.descs["AND"], 2.0, 9.0)
    e2 = c.add(p.descs["AND 3"], 2.0, 7.5)
    for a, b in ((dx, "HG"), (dg, "HG")):
        c.wire(s[f"OUT {b[0]}"], a["A1"])
        c.wire(s[f"OUT {b[1]}"], a["A0"])
    for k, b in enumerate("FED"):
        c.wire(s[f"OUT {b}"], dy[f"A{2 - k}"])
    for k, b in enumerate("CBA"):
        c.wire(s[f"OUT {b}"], dz[f"A{2 - k}"])
    c.wire(op, s["IN"])
    c.wire(main, dg["EN"])
    c.wire(one["OUT"], dx["EN"], dy["EN"], dz["EN"])
    c.wire(ed, e1["A"], e2["A"])
    yy = 15.0
    def out(n, ref):
        nonlocal yy
        o = c.output(ctl.NAMES.get(n, n), 7.0, yy)
        yy -= 0.75
        c.wire(ref, o)
    for k in range(4):
        out(f"G{k}", dg[f"Y{k}"])
    out("X0", dx["Y0"])
    out("X1", dx["Y1"])
    c.wire(dx["Y1"], e1["B"])
    c.wire(dx["Y2"], e2["B"])
    c.wire(s["OUT F"], e2["C"])
    out("E1", e1["OUT"])
    out("E2", e2["OUT"])
    for k in range(8):
        out(f"Y{k}", dy[f"Y{k}"])
    for k in range(8):
        out(f"Z{k}", dz[f"Y{k}"])
    for n, b in zip(("D2", "D1", "D0", "S2", "S1", "S0"), "FEDCBA"):
        out(n, s[f"OUT {b}"])
    out("OP7", s["OUT H"])
    out("OP6", s["OUT G"])
    return c


def step_counter(p):
    # One flip-flop for every step an instruction can have; exactly one of them is 1. When
    # nothing asks for another step it is M0 again, which also makes it start there.
    c = Chip("STEPS", "count", pitch=0.375)
    names = ["NEXT D", "NEXT 1", "NEXT 2", "NEXT 3", "NEXT 4", "NEXT 5"]
    ins = [c.input(n, -9.0, 5.0 - k * 1.5, colour="green") for k, n in enumerate(names)]
    run = c.input("RUN", -9.0, -5.0, colour="green")
    clk = c.input("CLK", -9.0, -6.0, colour="yellow")
    pre = c.input("PREFIX", -9.0, 7.5, colour="violet")
    none = c.add(p.descs["NOR 6"], -3.0, 7.0)
    ffs = [c.add(p.descs["STATE"], 1.5, 5.0 - k * 1.5) for k in range(6)]
    first = c.add(p.descs["D FLIP-FLOP"], 1.5, 7.5)
    inv = c.add(p.descs["NOT"], -1.0, 9.0)
    outs = {}
    for k, n in enumerate(("MD", "M1", "M2", "M3", "M4", "M5")):
        outs[n] = c.output(n, 7.0, 4.5 - k * 1.5)
        c.wire(ffs[k]["Q"], outs[n])
    o0 = c.output("M0", 7.0, 7.5)
    m0 = c.add(p.descs["OR"], -0.5, 7.5)
    nr = c.add(p.descs["NOT"], -5.0, -6.5)
    c.wire(run, nr["IN"], *[f["RUN"] for f in ffs])
    c.wire(nr["OUT"], m0["B"])
    c.wire(none["OUT"], m0["A"])
    c.wire(m0["OUT"], first["D"])
    c.wire(clk, inv["IN"], *[f["CLK"] for f in ffs])
    c.wire(inv["OUT"], first["CLK'"])
    # LAST: M0 comes next, and this step was not a prefix (or the d of DD CB d op)
    np = c.add(p.descs["NAND"], 4.0, 10.0)
    nd = c.add(p.descs["NOT"], 4.0, 11.5)
    lst = c.add(p.descs["AND 3"], 6.0, 10.5)
    ol = c.output("LAST", 9.0, 10.5)
    c.wire(first["Q"], o0, np["IN B"])
    c.wire(pre, np["IN A"])
    c.wire(ffs[0]["Q"], nd["IN"])
    c.wire(none["OUT"], lst["A"])
    c.wire(np["OUT"], lst["B"])
    c.wire(nd["OUT"], lst["C"])
    c.wire(lst["OUT"], ol)
    for k in range(6):
        c.wire(ins[k], ffs[k]["D"], none["ABCDEF"[k]])
    return c


def nor6(p):
    c = Chip("NOR 6", "gate2")
    ins = [c.input(n, -4.0, 1.875 - k * 0.75) for k, n in enumerate("ABCDEF")]
    o = [c.add(p.descs["OR"], -1.0, 1.5 - k * 1.5) for k in range(3)]
    n = c.add(p.descs["OR"], 1.0, 0.75)
    e = c.add(p.descs["OR"], 2.75, 0.0)
    v = c.add(p.descs["NOT"], 4.25, 0.0)
    q = c.output("OUT", 6.5, 0.0)
    for k in range(6):
        c.wire(ins[k], o[k // 2]["AB"[k % 2]])
    c.wire(o[0]["OUT"], n["A"])
    c.wire(o[1]["OUT"], n["B"])
    c.wire(n["OUT"], e["A"])
    c.wire(o[2]["OUT"], e["B"])
    c.wire(e["OUT"], v["IN"])
    c.wire(v["OUT"], q)
    return c


# ---- Buses ----

# Control lines travel eight at a time. Every bus has a name, and its lines are listed
# from bit 7 down ("" is a line nobody uses).
BUSES = {
    # from the opcode register and the counters
    "OP": ["OP7", "OP6", "D2", "D1", "D0", "S2", "S1", "S0"],
    "STEP": ["M0", "MD", "M1", "M2", "M3", "M4", "M5", "LAST"],
    "MODE": ["NO PREFIX", "CB", "ED", "IX/IY", "IY", "", "", ""],
    "INTERRUPT": ["INT", "HALTED", "STAY", "INT ACK", "INT IM2", "NMI ACTIVE", "IFF2", ""],
    # which instruction it is, from the decoder
    "LOADS": ["LD r,r", "LD r,n", "LD rr,nn", "LD A,(rr)", "LD A,(nn)", "LD rr,(nn)", "IN A,(n)", "OUT (n),A"],
    "STACK": ["POP", "PUSH", "EX (SP),HL", "RET", "RST", "CALL nn", "JP nn", "nn"],
    "JUMPS": ["JR", "DJNZ", "JP (HL)", "LD SP,HL", "INC rr", "HL+rr", "(HL)", "PREFIX"],
    "BLOCKS": ["BLOCK", "LDIR...", "CPIR...", "BLOCK IO", "INIR...", "OTIR...", "IN r,(C)", "RLD RRD"],
    "SPECIAL": ["LD I,A", "LD R,A", "LD A,I", "LD A,R", "NEG", "OUT (C),r", "Y6", "Y7"],
    "MATHS": ["ALU OP", "ALU n", "10......", "INC r", "DEC r", "A OPS", "X0", "X1"],
    "A OPS": ["RLCA...", "DAA", "CPL", "ADD HL,rr", "ADC HL,rr", "RRD", "", ""],
    "FLAG OPS": ["SCF", "CCF", "DEC r", "X1", "Y4", "BLOCK IO", "IF cc", "11......"],
    "SWAPS": ["EX DE,HL", "EXX", "EX AF", "POP", "INDEX BYTE", "", "", ""],
    "PREFIX OPS": ["CB..", "ED..", "DD..", "FD..", "", "", "", ""],
    "INT OPS": ["HALT", "DI", "EI", "RETN", "IM", "", "", ""],
    # what the registers, the address unit and the ALU do, from the control blocks
    "PAIR CODES": ["RP2", "RP1", "RP0", "WP2", "WP1", "WP0", "WP ON", ""],
    "REG CODES": ["RB3", "RB2", "RB1", "RB0", "WB3", "WB2", "WB1", "WB0"],
    "ADDRESS MODE": ["+1", "-1", "PC-2", "+d", "LOAD d", "USE SUM", "", ""],
    "OPERANDS": ["L=LOW", "L=HIGH", "L=K", "K", "X=DATA", "DAA", "USE C", "SUB"],
    "UNITS": ["ADD", "INC r", "ROTATE", "BITS", "ALU OP", "CPL", "RLD RRD", "RRD"],
    "FLAG LOADS": ["F SZ", "F HN", "F PV", "F C", "ARITH", "IFFX", "HIGH", ""],
    "ALU FLAGS": ["CARRY", "OVER", "HALF", "SHIFTED", "DAA CARRY", "ZERO", "PARITY", ""],
}


def bused(make, ins=(), outs=(), keep=()):
    """The chip with its control pins put together into buses, a splitter for each one that
    comes in and a merger for each one that goes out. keep: outputs that stay as pins too."""
    def make_bused(p):
        c = make(p)
        pin_in = {q.name: q for q in c.ins}
        pin_out = {q.name: q for q in c.outs}
        y_of = {q.id: q.y for q in c.parts}
        net_of = {(s.owner, s.pin_id): (s, t) for s, t, _ in c.nets}
        x0, x1 = round(min(q.x for q in c.parts)) - 6.0, round(max(q.x for q in c.parts)) + 6.0
        swap = {}
        source = {}
        through = {}        # lines that only pass by, from one bus to another
        gone_in, gone_out = set(), set()
        for bus in ins:
            used = [n for n in BUSES[bus] if n in pin_in and n not in swap]
            if not used:
                continue
            ys = [y_of.get(t.owner, 0.0) for n in used for t in net_of[(pin_in[n].id, 0)][1]]
            part = c.add(p.descs["8-1BIT"], x0, round(sum(ys) / len(ys)), label=bus)
            for b, n in zip(HI2LO, BUSES[bus]):
                through.setdefault(n, part[f"OUT {b}"])
            for n in used:
                swap[n] = source[n] = part[f"OUT {HI2LO[BUSES[bus].index(n)]}"]
                gone_in.add(pin_in[n].id)
            c.nets.append((c.input(bus, x0 - 4.0, 0.0, bits=8, colour="violet"), [part["IN"]], {}))
        old = [(s, t, o) for s, t, o in c.nets]
        nets = []
        for s, tg, opt in old:
            name = next((n for n in swap if s.owner == pin_in[n].id), None)
            nets.append([swap[name] if name else s, list(tg), opt])
        for s, tg, _ in nets:
            for t in tg:
                for n, q in pin_out.items():
                    if t.owner == q.id:
                        source[n] = s
        for n, q in pin_in.items():
            source.setdefault(n, q.ref)
        source = {**through, **source}
        inside = {n for bus in outs for n in BUSES[bus] if n in pin_out and n not in keep}
        for net in nets:
            net[1] = [t for t in net[1] if not any(t.owner == pin_out[n].id for n in inside)]
        gone_out = {pin_out[n].id for n in inside}
        c.nets = [tuple(n) for n in nets if n[1]]
        c.ins = [q for q in c.ins if q.id not in gone_in]
        c.outs = [q for q in c.outs if q.id not in gone_out]
        for bus in outs:
            ys = [y_of.get(source[n].owner, 0.0) for n in BUSES[bus] if n]
            part = c.add(p.descs["1-8BIT"], x1, round(sum(ys) / len(ys)), label=bus)
            for b, n in zip(HI2LO, BUSES[bus]):
                if n:
                    c.wire(source[n], part[f"IN {b}"])
            c.wire(part["OUT"], c.output(bus, x1 + 4.0, 0.0, bits=8))
        return c
    return make_bused


# ---- Control ----

def control_block(name, tables, inputs_first=(), hide=()):
    """A chip with several PLAs one after another: `tables` is a list of columns, each a
    list of chip names. Pins with the same name are connected."""
    def make(p):
        c = Chip(name, "decode", pitch=0.25)
        blocks = []
        x = 0.0
        for col in tables:
            y = 0.0
            for n in col:
                blocks.append(c.add(p.descs[n], x, y))
                y -= 10.0
            x += 10.0
        connect(c, blocks, hide)
        return c
    return make


def connect(c, blocks, hide=(), outputs=None, sources=None, bits=None):
    """Connects the blocks by the names of their pins, and gives the chip a pin for
    everything that comes from outside and (outputs: only for these) that goes out."""
    have = dict(sources or {})
    for b in blocks:
        for n, _, _ in b.desc.outs:
            assert n not in have, f"{c.name}: {n} comes from two places"
            have[n] = b[n]
    want = {}
    widths = {}
    for b in blocks:
        for n, _, w in b.desc.ins:
            want.setdefault(n, []).append(b[n])
            widths[n] = w
    y = 0.0
    for n, tg in want.items():
        if n not in have:
            colour = "yellow" if n == "CLK" else "green" if n in ctl.STEPS + ["RUN"] else "blue" if len(n) == 2 and n[1].isdigit() else "red"
            have[n] = c.input(n, -10.0, y, bits=widths[n], colour=colour)
            y -= 1.0
        c.wire(have[n], *tg)
    y = 0.0
    for b in blocks:
        for n, _, w in b.desc.outs:
            if (outputs is None and n not in hide) or (outputs is not None and n in outputs):
                c.wire(b[n], c.output(n, 100.0, y, bits=w))
                y -= 1.0
    return have


def table(name, equations, order=None, **kw):
    return lambda p: pla(p, name, equations, names={**{n: n.replace("_", " ") for eq in [equations] for n in all_names(eq)}, **ctl.NAMES}, order=order, **kw)


def all_names(equations):
    out = {n for n, _ in equations}
    for _, eq in equations:
        out |= {l.lstrip("!") for t in eq.split("|") for l in t.split()}
    return out


def step_and_prefix(p):
    # Which prefix the instruction has had: CB, ED, DD (IX) or FD (IY).
    c = Chip("PREFIXES", "decode", pitch=0.25)
    t = c.add(p.descs["NEXT PREFIX"], 0.0, 0.0)
    ffs = [c.add(p.descs["STATE"], 6.0, 3.0 - k * 1.5, label=n) for k, n in enumerate(("CB", "ED", "IX", "IY"))]
    none = c.add(p.descs["OR"], 11.0, 3.0)
    inv = c.add(p.descs["NOT"], 14.0, 3.0)
    idx = c.add(p.descs["OR"], 11.0, -2.0)
    run = c.input("RUN", -6.0, -4.0, colour="green")
    clk = c.input("CLK", -6.0, -5.0, colour="yellow")
    for k, n in enumerate(("CBP", "EDP", "DDP", "FDP", "LAST")):
        nn = ctl.NAMES.get(n, n)
        c.wire(c.input(nn, -6.0, 3.0 - k, colour="violet"), t[nn])
    for q, n in zip(ffs, ("CB", "ED", "IX", "IY")):
        c.wire(t[f"NEXT {n}"], q["D"])
    c.wire(run, *[q["RUN"] for q in ffs])
    c.wire(clk, *[q["CLK"] for q in ffs])
    c.wire(ffs[0]["Q"], t["CB"], none["A"], c.output("CB", 18.0, 4.0))
    c.wire(ffs[1]["Q"], t["ED"], none["B"], c.output("ED", 18.0, 3.0))
    c.wire(ffs[2]["Q"], t["IX"], idx["A"])
    c.wire(ffs[3]["Q"], t["IY"], idx["B"], c.output("IY", 18.0, -3.0))
    c.wire(none["OUT"], inv["IN"])
    c.wire(inv["OUT"], c.output("NO PREFIX", 18.0, 2.0))
    c.wire(idx["OUT"], c.output("IX/IY", 18.0, -2.0))
    return c


def interrupts(p):
    # INT is taken after an instruction when IFF1 is 1 (never right after EI or DI); NMI
    # always, when its pin goes from 0 to 1. While INT is 1 the opcode is RST 38; mode 2
    # and NMI only change where it goes to.
    c = Chip("INTERRUPTS", "decode", pitch=0.25)
    take = c.add(p.descs["INTERRUPT TAKE"], 0.0, 0.0)
    either = c.add(p.descs["OR"], 5.0, 0.0)
    nxt = c.add(p.descs["INTERRUPT NEXT"], 10.0, 0.0)
    states = (("INT", "INT"), ("NMI ACTIVE", "SERVE"), ("HALTED", "HALT"), ("IFF1", "IFF1"), ("IFF2", "IFF2"),
              ("IM2", "IM2"), ("PENDING", "PEND"))
    ffs = {n: c.add(p.descs["STATE"], 15.0, 6.0 - k * 1.5, label=n) for k, (n, _) in enumerate(states)}
    before = c.add(p.descs["STATE"], 5.0, -6.0, label="BEFORE")
    lines = c.add(p.descs["INTERRUPT LINES"], 20.0, 0.0)
    pins = {n: c.input(n, -6.0, 8.0 - k) for k, n in enumerate(("INT PIN", "NMI", "LAST", "EI", "DI", "RETN", "IM", "HALT", "D1", "D0"))}
    run = c.input("RUN", -6.0, -8.0, colour="green")
    clk = c.input("CLK", -6.0, -9.0, colour="yellow")
    src = {**pins, **{n: f["Q"] for n, f in ffs.items()}, "BEFORE": before["Q"], "TAKE": either["OUT"],
           "TAKE INT": take["TAKE INT"], "TAKE NMI": take["TAKE NMI"]}
    c.wire(take["TAKE INT"], either["A"])
    c.wire(take["TAKE NMI"], either["B"])
    for b in (take, nxt, lines):
        for n, _, _ in b.desc.ins:
            c.wire(src[n], b[n])
    for n, s in states:
        c.wire(nxt[f"NEXT {s}"], ffs[n]["D"])
    c.wire(pins["NMI"], before["D"])
    c.wire(run, before["RUN"], *[f["RUN"] for f in ffs.values()])
    c.wire(clk, before["CLK"], *[f["CLK"] for f in ffs.values()])
    for k, (n, ref) in enumerate((("INT", ffs["INT"]["Q"]), ("NMI ACTIVE", ffs["NMI ACTIVE"]["Q"]), ("HALTED", ffs["HALTED"]["Q"]),
                                  ("IFF2", ffs["IFF2"]["Q"]), ("STAY", lines["STAY"]), ("INT ACK", lines["INT ACK"]),
                                  ("INT IM2", lines["INT IM2"]))):
        c.wire(ref, c.output(n, 26.0, 6.0 - k))
    return c


def address_control(p):
    c = Chip("ADDRESS CONTROL", "decode", pitch=0.25)
    a = c.add(p.descs["ADDRESS STEPS"], 0.0, 0.0)
    b = c.add(p.descs["ADDRESS CODES"], 10.0, 0.0)
    j = c.add(p.descs["STATE"], 5.0, -10.0, label="JUMP")
    run = c.input("RUN", -6.0, -20.0, colour="green")
    clk = c.input("CLK", -6.0, -21.0, colour="yellow")
    c.wire(run, j["RUN"])
    c.wire(clk, j["CLK"])
    c.wire(a["NEXT JUMP"], j["D"])
    connect(c, [a, b], hide={"NEXT JUMP", "NEXT BYTE", "PC+d", "VECTOR", "POP STEP", "PUSH STEP", "SP STEP", "(HL) STEP", "HL STEP",
                             "BLOCK STEP", "WZ STEP", "PORT STEP"}, sources={"JUMP": j["Q"], "RUN": run, "CLK": clk})
    return c


def bus_control(p):
    c = Chip("BUS CONTROL", "decode", pitch=0.25)
    connect(c, [c.add(p.descs["BUS STEPS"], 0.0, 0.0), c.add(p.descs["BUS PINS"], 10.0, 0.0)], hide={"WRITE 1", "WRITE 2"})
    return c


def register_control(p):
    c = Chip("REGISTER CONTROL", "decode", pitch=0.25)
    blocks = [c.add(p.descs[n], x, y) for n, x, y in
              (("READ KIND", 0.0, 10.0), ("WRITE KIND", 0.0, -10.0), ("READ CODE", 10.0, 10.0), ("WRITE CODE", 10.0, 0.0),
               ("WRITE ENABLE", 10.0, -10.0))]
    e = c.add(p.descs["OR 3"], 15.0, -10.0)
    for k in range(3):
        c.wire(blocks[4][f"WBE{k + 1}"], e["ABC"[k]])
    connect(c, blocks, hide={"WBE1", "WBE2", "WBE3"} | {n.replace("_", " ") for n, _ in ctl.READ_KINDS + ctl.WRITE_KINDS})
    c.wire(e["OUT"], c.output("WB ON", 100.0, -50.0))
    return c


def or3(p):
    c = Chip("OR 3", "gate2")
    ins = [c.input(n, -3.5, y) for n, y in zip("ABC", (0.75, 0.0, -0.75))]
    a = c.add(p.descs["OR"], -1.0, 0.375)
    n = c.add(p.descs["OR"], 1.0, 0.0)
    q = c.output("OUT", 3.0, 0.0)
    c.wire(ins[0], a["A"])
    c.wire(ins[1], a["B"])
    c.wire(ins[2], n["B"])
    c.wire(a["OUT"], n["A"])
    c.wire(n["OUT"], q)
    return c


def flags(p):
    # Works out the new flags and keeps them.
    c = Chip("FLAGS", "memory", pitch=0.25)
    lg = c.add(p.descs["NEW FLAGS"], 0.0, 0.0)
    m = c.add(p.descs["1-8BIT"], 6.0, 0.0)
    sy = c.add(p.descs["8-1BIT"], 0.0, 12.0)
    r = c.add(p.descs["FLAG REGISTER"], 12.0, 0.0)
    pop = c.add(p.descs["AND 4"], 6.0, -6.0, label="POP AF")
    sf = c.add(p.descs["8-1BIT"], 18.0, 0.0)
    cond = c.add(p.descs["CONDITION"], 18.0, -5.0)
    y = c.input("RESULT", -6.0, 12.0, bits=8)
    c.wire(y, sy["IN"], r["BYTE"])
    for b in "HFD":
        c.wire(sy[f"OUT {b}"], m[f"IN {b}"])
    for b, n in zip("GECBA", ("NEW Z", "NEW H", "NEW PV", "NEW N", "NEW C")):
        c.wire(lg[n], m[f"IN {b}"])
    c.wire(m["OUT"], r["NEW"])
    c.wire(r["F"], sf["IN"], cond["F"], c.output("F", 26.0, 0.0, bits=8))
    pins = {}
    def inp(n):
        if n not in pins:
            pins[n] = c.input(n, -6.0, 8.0 - len(pins))
        return pins[n]
    c.wire(sf["OUT G"], lg["Z FLAG"], c.output("Z FLAG", 26.0, 4.0))
    c.wire(sf["OUT A"], lg["C FLAG"])
    c.wire(sf["OUT B"], c.output("N FLAG", 26.0, 3.0))
    for n, _, _ in lg.desc.ins:
        if n not in ("Z FLAG", "C FLAG"):
            c.wire(inp(n), lg[n])
    for n in ("S Z", "H N", "P/V", "C"):
        c.wire(inp({"S Z": "F SZ", "H N": "F HN", "P/V": "F PV", "C": "F C"}[n]), r[n])
    c.wire(inp("EX AF"), r["EX AF"])
    c.wire(inp("CLK"), r["CLK"])
    for n, k in zip(("POP", "M1", "D2", "D1"), "ABCD"):
        c.wire(inp(n), pop[k])
    c.wire(pop["OUT"], r["POP AF"])
    for n in ("11......", "D2", "D1", "D0", "IF cc"):
        c.wire(inp(n), cond[n])
    c.wire(cond["SKIP"], c.output("SKIP", 26.0, -5.0))
    return c


def z80(p):
    # The whole processor. Left to right: the opcode is read and decoded, the steps are
    # counted, the control blocks say what happens in this step, and the registers, the
    # ALU and the address unit do it.
    c = Chip("Z80", "top", pitch=0.375, width=3.0)
    add = lambda n, x, y: c.add(p.descs[n], x, y)
    op = add("OPCODE", 0.0, 10.0)
    pre = add("PREFIXES", 0.0, 0.0)
    irq = add("INTERRUPTS", 0.0, -10.0)
    dec = add("DECODER", 10.0, 0.0)
    seq = add("SEQUENCER", 20.0, 20.0)
    ac = add("ADDRESS CONTROL", 20.0, 10.0)
    rc = add("REGISTER CONTROL", 20.0, 0.0)
    al = add("ALU CONTROL", 20.0, -10.0)
    bc = add("BUS CONTROL", 20.0, -20.0)
    regs = add("REGISTERS", 30.0, 0.0)
    au = add("ADDRESS UNIT", 40.0, 10.0)
    alu_ = add("ALU", 40.0, 0.0)
    acc = add("ACCUMULATOR", 50.0, 0.0)
    fl = add("FLAGS", 50.0, -10.0)
    rst = c.input("RESET", -10.0, -20.0, colour="red")
    run = c.add(p.descs["NOT"], 0.0, -20.0, label="RUN")
    c.wire(rst, run["IN"])
    src = {"RUN": run["OUT"], "BYTE": alu_["RESULT"]}
    blocks = [op, pre, irq, dec, seq, ac, rc, al, bc, regs, au, alu_, acc, fl]
    for b in blocks:
        for n, _, _ in b.desc.outs:
            assert n not in src, f"{n} comes from two places"
            src[n] = b[n]
    for k, (n, w) in enumerate((("DATA", 8), ("INT PIN", 1), ("NMI", 1), ("CLK", 1))):
        src[n] = c.input("INT" if n == "INT PIN" else n, -10.0, 20.0 - k, bits=w, colour="yellow" if n == "CLK" else "red")
    alias = {(acc, "LOAD"): "LOAD A"}
    for b in blocks:
        for n, _, _ in b.desc.ins:
            c.wire(src[alias.get((b, n), n)], b[n])
    outs = [("ADDRESS HI", "ADDRESS HI"), ("ADDRESS LO", "ADDRESS LO"), ("DATA OUT", "RESULT"), ("M1", "M0"), ("MREQ", "MREQ"),
            ("IORQ", "IORQ"), ("RD", "READ"), ("WR", "WR"), ("HALT", "HALTED")]
    for k, (n, s) in enumerate(outs):
        c.wire(src[s], c.output(n, 70.0, 20.0 - k, bits=8 if k < 3 else 1))
    return c


# ---- The project ----

STARTUP = "Z80"


def chips():
    """Every chip, parts first: (group, maker)."""
    import parts
    from floorplan import tidy
    t = table
    neat = lambda f, **kw: lambda p: tidy(f(p), **kw)
    wide = lambda *a: neat(wide_gate(*a), keep_pin_order=True)
    gates = [parts.not_gate, parts.and_gate, parts.or_gate, parts.xor_gate, parts.mux, parts.and3, nand3, or3, parts.or4,
             wide("AND 4", "AND", "AND"), wide("NAND 4", "AND", "NAND"), wide("AND 6", "AND 3", "AND"),
             wide("NAND 6", "AND 3", "NAND"), wide("NAND 8", "AND 4", "NAND"),
             wide("NAND 12", "AND 4", "NAND 3"), wide("NAND 16", "AND 4", "NAND 4"), nor6]
    bytes_ = [lambda p: parts.bitwise8(p, "AND 8", "AND"), lambda p: parts.bitwise8(p, "OR 8", "OR"),
              lambda p: parts.bitwise8(p, "XOR 8", "XOR"), fill8, parts.mux8, parts.select4, parts.select8,
              parts.decoder2, parts.decoder3]
    arith = [parts.half_adder, parts.full_adder, parts.adder4, adder8, parts.inc8, parts.is_zero, parity,
             neat(arithmetic), neat(shifter), neat(bit_unit), neat(nibbles), neat(daa), neat(result_select),
             neat(bused(alu, ["OPERANDS", "UNITS", "OP", "STEP"], ["ALU FLAGS"], keep=["ZERO"])),
             neat(offset)]
    memory = [d_latch, d_flip_flop, clock_gate, bit, state_bit, neat(register8, keep_pin_order=True), neat(pair), swap2, neat(bank), neat(general),
              neat(index_registers), neat(refresh), neat(special), neat(vector),
              t("INDEX CONTROL", INDEX_CONTROL), neat(bused(registers, ["PAIR CODES", "REG CODES", "MODE", "SWAPS", "INTERRUPT", "OP"])), neat(accumulator), neat(flag_register), neat(bused(address_unit, ["ADDRESS MODE"]))]
    C = ctl
    control = [neat(bused(opcode_register, ["INTERRUPT"])), neat(opcode_fields),
               t("DECODE LOW", C.DECODE_LOW, C.FIELDS), t("DECODE HIGH", C.DECODE_HIGH, C.FIELDS), t("DECODE ED", C.DECODE_ED, C.FIELDS),
               t("FAMILIES", C.FAMILIES, C.FIELDS), t("INDEX BYTE", C.INDEX_BYTE),
               neat(bused(control_block("DECODER", [["OPCODE FIELDS"], ["DECODE LOW", "DECODE HIGH", "DECODE ED"], ["FAMILIES"], ["INDEX BYTE"]],
                                        hide=HIDE_DECODER),
                          ["MODE"], ["LOADS", "STACK", "JUMPS", "BLOCKS", "SPECIAL", "MATHS", "A OPS", "FLAG OPS", "SWAPS", "PREFIX OPS", "INT OPS"],
                          keep=["EX AF"])),
               t("NEXT PREFIX", C.PREFIX_NEXT), neat(bused(step_and_prefix, ["STEP", "PREFIX OPS"], ["MODE"])),
               t("LENGTHS", C.LENGTHS), t("NEXT STEP", C.NEXT_STEP, C.STEPS), neat(step_counter),
               neat(bused(control_block("SEQUENCER", [["LENGTHS"], ["NEXT STEP"], ["STEPS"]],
                                        hide={"GO1", "GO1B", "END1", "GO3", "GO4"} | {f"NEXT {k}" for k in "D12345"}),
                          CONTROL_IN + ["PREFIX OPS"], ["STEP"], keep=["M0"])),
               t("ADDRESS STEPS", C.CYCLES, C.STEPS), t("ADDRESS CODES", C.ADDRESS_CODES, C.STEPS), neat(bused(address_control, ["STEP"] + CONTROL_IN, ["PAIR CODES", "ADDRESS MODE"])),
               t("READ KIND", C.READ_KINDS, C.STEPS), t("READ CODE", C.READ_CODES), t("WRITE KIND", C.WRITE_KINDS, C.STEPS),
               t("WRITE CODE", C.WRITE_CODES), t("WRITE ENABLE", C.WRITE_ENABLE, C.STEPS), neat(bused(register_control, ["STEP"] + CONTROL_IN, ["REG CODES"])),
               t("ALU STEP", C.ALU_STEP, C.STEPS), t("ALU LINES", C.ALU_CONTROL, C.STEPS), t("FLAG LOADS", C.FLAG_LOADS, C.STEPS),
               t("FLAG LOADS 2", C.FLAG_LOADS2, C.STEPS),
               neat(bused(control_block("ALU CONTROL", [["ALU STEP"], ["ALU LINES"], ["FLAG LOADS"], ["FLAG LOADS 2"]], hide={"NO IN"}),
                          ["STEP"] + CONTROL_IN + ["A OPS"], ["OPERANDS", "UNITS", "FLAG LOADS"], keep=["X=DATA"])),
               t("BUS STEPS", C.BUS_CONTROL, C.STEPS), t("BUS PINS", C.BUS_PINS), neat(bused(bus_control, ["STEP"] + CONTROL_IN)),
               t("INTERRUPT TAKE", C.INTERRUPT_TAKE), t("INTERRUPT NEXT", C.INTERRUPT_NEXT), t("INTERRUPT LINES", C.INTERRUPT_LINES),
               neat(bused(interrupts, ["STEP", "OP", "INT OPS"], ["INTERRUPT"], keep=["HALTED"])), t("NEW FLAGS", C.FLAG_LOGIC), neat(condition), neat(bused(flags, ["ALU FLAGS", "UNITS", "OPERANDS", "FLAG LOADS", "FLAG OPS", "SWAPS", "STEP", "OP", "MODE", "INTERRUPT"])), neat(z80)]
    return [("GATES", gates), ("8 BITS", bytes_), ("ARITHMETIC", arith), ("REGISTERS", memory), ("CONTROL", control)]


CONTROL_IN = ["OP", "MODE", "INTERRUPT", "LOADS", "STACK", "JUMPS", "BLOCKS", "SPECIAL", "MATHS"]
# decoded inside the DECODER only
HIDE_DECODER = {"00......", "01......", "ED 01...", "ED 101..", "OP7", "OP6", "D2", "D1", "D0", "S2", "S1", "S0"} \
    | {f"Y{k}" for k in (0, 1, 2, 3, 5)} | {f"Z{k}" for k in range(8)}


def project():
    import rw
    p = rw.Project("Z80", steps_per_second=4000, startup=STARTUP)
    for group, makers in chips():
        names = []
        for f in makers:
            ch = f(p)
            # Sandwired keeps a table of all results of a chip with up to 24 input bits. These
            # chips only ever run as part of a bigger one, and their tables would take 650 MB.
            if sum(q.bits for q in ch.ins) > 17:
                ch.cache_mode = 1
            p.add(ch)
            names.append(ch.name)
        p.collections.append((group, names))
    return p
