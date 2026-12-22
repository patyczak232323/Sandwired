"""The computer around the Z80 of z80.py: 4 KB of ROM, 256 bytes of RAM, a colour screen
and keys.

    0000-7FFF  ROM (the 4 KB repeat)
    8000-FFFF  RAM (the 256 bytes repeat)
    port 0-3   see SCREEN and COMPUTER
"""

import os

import maze
import z80asm
from rw import Chip
from z80 import HI2LO

HERE = os.path.dirname(os.path.abspath(__file__))


# ---- RAM ----

def ram_byte(p):
    # Eight latches. While the byte is selected they follow D in the second half of the
    # clock tick (CLK' is 1), when address and data have been still for a while.
    c = Chip("RAM BYTE", "memory")
    d = c.input("D", -8.0, 1.0, bits=8)
    sel = c.input("SELECT", -8.0, -4.0, colour="green")
    clk = c.input("CLK'", -8.0, -4.75, colour="yellow")
    s = c.add(p.descs["8-1BIT"], -5.25, 1.0)
    a = c.add(p.descs["AND"], -5.25, -4.375)
    ls = [c.add(p.descs["D LATCH"], 0.5, 3.5 - i) for i in range(8)]
    m = c.add(p.descs["1-8BIT"], 4.5, 0.0)
    q = c.output("Q", 7.5, 0.0, bits=8)
    c.wire(d, s["IN"])
    c.wire(sel, a["A"])
    c.wire(clk, a["B"])
    c.bundle([(s[f"OUT {b}"], ls[i]["D"]) for i, b in enumerate(HI2LO)], -4.0, -1.75)
    c.wire(a["OUT"], *[l["EN"] for l in ls], rail=-1.0)
    c.bundle([(ls[i]["Q"], m[f"IN {b}"]) for i, b in enumerate(HI2LO)], 1.5, 3.75)
    c.wire(m["OUT"], q)
    return c


def ram8(p):
    # Eight bytes: address bits 2-0 pick the one that is read, and written if WRITE is 1.
    c = Chip("RAM 8", "memory")
    d = c.input("D", -13.0, 7.0, bits=8)
    addr = c.input("ADDRESS", -13.0, -5.5, bits=8)
    we = c.input("WRITE", -13.0, -8.0, colour="red")
    clk = c.input("CLK'", -13.0, -9.0, colour="yellow")
    sa = c.add(p.descs["8-1BIT"], -10.25, -5.5)
    dec = c.add(p.descs["DECODER 3"], -7.0, -6.25)
    bytes_ = [c.add(p.descs["RAM BYTE"], 0.0, 5.25 - k * 1.75, label=f"BYTE {k}") for k in range(8)]
    sel = c.add(p.descs["SELECT 8"], 5.5, -0.75)
    q = c.output("Q", 9.0, -0.75, bits=8)
    c.wire(addr, sa["IN"])
    for i, b in enumerate("CBA"):
        c.wire(sa[f"OUT {b}"], dec[f"A{2 - i}"], sel[f"S{2 - i}"])
    c.wire(we, dec["EN"])
    c.bundle([(dec[f"Y{k}"], bytes_[k]["SELECT"]) for k in range(8)], -5.5, -3.25)
    c.wire(d, *[r["D"] for r in bytes_], rail=-2.25)
    c.wire(clk, *[r["CLK'"] for r in bytes_], rail=-1.75)
    c.bundle([(bytes_[k]["Q"], sel[f"IN{k}"]) for k in range(8)], 1.25, 3.75)
    c.wire(sel["OUT"], q)
    return c


def ram64(p):
    # 64 bytes: address bits 5-3 pick one of eight RAM 8, and those look at bits 2-0.
    c = Chip("RAM 64", "memory", pitch=0.75)
    d = c.input("D", -14.0, 10.0, bits=8)
    addr = c.input("ADDRESS", -14.0, -8.25, bits=8)
    we = c.input("WRITE", -14.0, -12.5, colour="red")
    clk = c.input("CLK'", -14.0, -13.5, colour="yellow")
    sa = c.add(p.descs["8-1BIT"], -10.0, -10.5)
    dec = c.add(p.descs["DECODER 3"], -6.5, -11.25)
    rams = [c.add(p.descs["RAM 8"], 1.5, 9.0 - k * 2.5) for k in range(8)]
    sel = c.add(p.descs["SELECT 8"], 7.0, -1.0)
    q = c.output("Q", 10.5, -1.0, bits=8)
    taps = [r["ADDRESS"] for r in rams]
    c.wire(addr, sa["IN"], *taps, rail=-1.75, on_rail=taps)
    for i, b in enumerate("FED"):
        c.wire(sa[f"OUT {b}"], dec[f"A{2 - i}"], sel[f"S{2 - i}"])
    c.wire(we, dec["EN"])
    c.bundle([(dec[f"Y{k}"], rams[k]["WRITE"]) for k in range(8)], -4.75, -2.75)
    c.wire(d, *[r["D"] for r in rams], rail=-2.25)
    c.wire(clk, *[r["CLK'"] for r in rams], rail=-1.25)
    c.bundle([(rams[k]["Q"], sel[f"IN{k}"]) for k in range(8)], 3.0, 5.25)
    c.wire(sel["OUT"], q)
    return c


def hold8(p):
    # Lets a byte through while EN is 1 and holds it while EN is 0.
    c = Chip("HOLD 8", "memory")
    d = c.input("D", -7.0, 0.0, bits=8)
    en = c.input("EN", -7.0, -4.0, colour="blue")
    s = c.add(p.descs["8-1BIT"], -4.25, 0.0)
    ls = [c.add(p.descs["D LATCH"], 0.5, 3.5 - i) for i in range(8)]
    m = c.add(p.descs["1-8BIT"], 4.5, 0.0)
    q = c.output("Q", 7.5, 0.0, bits=8)
    c.wire(d, s["IN"])
    c.bundle([(s[f"OUT {b}"], ls[i]["D"]) for i, b in enumerate(HI2LO)], -3.0, -1.75)
    c.wire(en, *[l["EN"] for l in ls], rail=-1.0)
    c.bundle([(ls[i]["Q"], m[f"IN {b}"]) for i, b in enumerate(HI2LO)], 1.5, 3.75)
    c.wire(m["OUT"], q)
    return c


def ram256(p):
    # 256 bytes: address bits 7-6 pick one of four RAM 64. The data is held through the
    # first half of the tick, so that a byte is closed before the next data arrives.
    c = Chip("RAM 256", "memory", pitch=0.5)
    d = c.input("D", -14.0, 5.0, bits=8)
    addr = c.input("ADDRESS", -14.0, -2.0, bits=8)
    we = c.input("WRITE", -14.0, -7.0, colour="red")
    clk = c.input("CLK", -14.0, 7.0, colour="yellow")
    inv = c.add(p.descs["NOT"], -10.0, 7.0)
    hold = c.add(p.descs["HOLD 8"], -6.5, 5.0)
    sa = c.add(p.descs["8-1BIT"], -10.0, -4.5)
    dec = c.add(p.descs["DECODER 2"], -6.5, -6.0)
    rams = [c.add(p.descs["RAM 64"], 1.0, 4.5 - k * 3.0) for k in range(4)]
    sel = c.add(p.descs["SELECT 4"], 6.0, 0.0)
    q = c.output("Q", 10.0, 0.0, bits=8)
    c.wire(clk, inv["IN"])
    c.wire(inv["OUT"], hold["EN"], *[r["CLK'"] for r in rams])
    c.wire(d, hold["D"])
    c.wire(hold["Q"], *[r["D"] for r in rams])
    c.wire(addr, sa["IN"], *[r["ADDRESS"] for r in rams])
    c.wire(sa["OUT H"], dec["A1"], sel["S1"])
    c.wire(sa["OUT G"], dec["A0"], sel["S0"])
    c.wire(we, dec["EN"])
    for k in range(4):
        c.wire(dec[f"Y{k}"], rams[k]["WRITE"])
        c.wire(rams[k]["Q"], sel[f"IN{k}"])
    c.wire(sel["OUT"], q)
    return c


# ---- ROM ----

def rom4k(p, words):
    # 4096 bytes in eight ROM chips, two bytes to a word: address bits 11-9 pick the chip,
    # bits 8-1 the word and bit 0 the byte (0 is the low one).
    c = Chip("ROM 4K", "memory", pitch=0.5)
    hi = c.input("ADDRESS HI", -16.0, 5.0, bits=8)
    lo = c.input("ADDRESS LO", -16.0, -5.0, bits=8)
    sh = c.add(p.descs["8-1BIT"], -12.0, 5.0)
    sl = c.add(p.descs["8-1BIT"], -12.0, -5.0)
    word = c.add(p.descs["1-8BIT"], -7.5, 0.0, label="WORD")
    roms = []
    for k in range(8):
        r = c.add(p.descs["ROM 256\u00d716"], 0.0, 8.75 - 2.5 * k)
        part = list(words[256 * k:256 * k + 256])
        r.internal = part + [0] * (256 - len(part))
        r.rom_file, r.rom_start = PROGRAM_FILE, 256 * k
        roms.append(r)
    high = c.add(p.descs["SELECT 8"], 7.0, 4.0, label="HIGH BYTE")
    low = c.add(p.descs["SELECT 8"], 7.0, -4.0, label="LOW BYTE")
    pick = c.add(p.descs["MUX 8"], 12.0, 0.0)
    q = c.output("DATA", 16.0, 0.0, bits=8)
    c.wire(hi, sh["IN"])
    c.wire(lo, sl["IN"])
    c.wire(sh["OUT A"], word["IN H"])
    for a, b in zip("HGFEDCB", "GFEDCBA"):
        c.wire(sl[f"OUT {a}"], word[f"IN {b}"])
    c.wire(word["OUT"], *[r["ADDRESS"] for r in roms])
    for k in range(8):
        c.wire(roms[k]["OUT B"], high[f"IN{k}"])
        c.wire(roms[k]["OUT A"], low[f"IN{k}"])
    for i, b in enumerate("DCB"):
        c.wire(sh[f"OUT {b}"], high[f"S{2 - i}"], low[f"S{2 - i}"])
    c.wire(low["OUT"], pick["A"])
    c.wire(high["OUT"], pick["B"])
    c.wire(sl["OUT A"], pick["SEL"])
    c.wire(pick["OUT"], q)
    return c


# ---- Screen ----

def counter8(p):
    # A register that also counts: LOAD takes D, COUNT adds one.
    c = Chip("COUNTER 8", "count")
    d = c.input("D", -8.0, 2.0, bits=8)
    ld = c.input("LOAD", -8.0, 0.0, colour="green")
    cnt = c.input("COUNT", -8.0, -1.0, colour="green")
    clk = c.input("CLK", -8.0, -2.0, colour="yellow")
    plus = c.add(p.descs["INC 8"], -4.0, 3.0)
    m = c.add(p.descs["MUX 8"], 0.0, 2.0)
    o = c.add(p.descs["OR"], 0.0, -0.5)
    r = c.add(p.descs["REGISTER 8"], 4.0, 1.0)
    q = c.output("Q", 8.0, 1.0, bits=8)
    c.wire(d, m["B"])
    c.wire(ld, m["SEL"], o["A"])
    c.wire(cnt, o["B"])
    c.wire(plus.out(), m["A"])
    c.wire(m["OUT"], r["D"])
    c.wire(o["OUT"], r["LOAD"])
    c.wire(clk, r["CLK"])
    c.wire(r["Q"], q, plus.inp())
    return c


def screen(p):
    # The 64 x 64 colour screen, on four ports: 0 sets the column (X), 1 the row (Y, from
    # the bottom), 2 draws a dot of colour rrggbb there and goes one row up, 3 shows the
    # picture (bit 0) or clears it (bit 1). What is drawn is only seen after "show".
    c = Chip("SCREEN", "io", size=(8.5, 8.5), name_loc=2, pitch=0.5)
    data = c.input("DATA", -20.0, 4.0, bits=8)
    port = c.input("PORT", -20.0, -4.0, bits=8)
    wr = c.input("WRITE", -20.0, -6.0, colour="green")
    rst = c.input("RESET", -20.0, -7.0, colour="red")
    clk = c.input("CLK", -20.0, -8.0, colour="yellow")
    sd = c.add(p.descs["8-1BIT"], -16.0, 4.0)
    sp = c.add(p.descs["8-1BIT"], -16.0, -4.0)
    dec = c.add(p.descs["DECODER 2"], -12.0, -4.5, label="PORTS")
    xreg = c.add(p.descs["REGISTER 8"], -7.0, 7.0, label="X")
    yreg = c.add(p.descs["COUNTER 8"], -7.0, 4.0, label="Y")
    reds = c.add(p.descs["1-4BIT"], -7.0, 1.0)
    greens = c.add(p.descs["1-4BIT"], -7.0, -1.0)
    blues = c.add(p.descs["1-4BIT"], -7.0, -3.0)
    show = c.add(p.descs["AND"], -7.0, -5.0, label="SHOW")
    wipe = c.add(p.descs["AND"], -7.0, -6.5, label="CLEAR")
    either = c.add(p.descs["OR"], -4.0, -6.5)
    disp = c.add(p.descs["RGB DISPLAY 64"], 3.0, 0.0)
    c.wire(data, sd["IN"], xreg["D"], yreg["D"])
    c.wire(port, sp["IN"])
    c.wire(sp["OUT B"], dec["A1"])
    c.wire(sp["OUT A"], dec["A0"])
    c.wire(wr, dec["EN"])
    c.wire(dec["Y0"], xreg["LOAD"])
    c.wire(dec["Y1"], yreg["LOAD"])
    c.wire(dec["Y2"], yreg["COUNT"], disp["WRITE"])
    c.wire(dec["Y3"], show["A"], wipe["A"])
    c.wire(clk, xreg["CLK"], yreg["CLK"], disp["CLOCK"])
    for merge, hi, lo in ((reds, "OUT F", "OUT E"), (greens, "OUT D", "OUT C"), (blues, "OUT B", "OUT A")):
        c.wire(sd[hi], merge["IN D"], merge["IN B"])
        c.wire(sd[lo], *([merge["IN C"], merge["IN A"]] + ([show["B"]] if lo == "OUT A" else [])))
    c.nets = [n if n[0].name != sd["OUT B"].name or n[0].owner != sd.id else (n[0], list(n[1]) + [wipe["B"]], n[2]) for n in c.nets]
    c.wire(wipe["OUT"], either["A"])
    c.wire(rst, either["B"])
    c.wire(xreg["Q"], disp["X"])
    c.wire(yreg["Q"], disp["Y"])
    c.wire(reds["OUT"], disp["RED"])
    c.wire(greens["OUT"], disp["GREEN"])
    c.wire(blues["OUT"], disp["BLUE"])
    c.wire(either["OUT"], disp["RESET"])
    c.wire(show["OUT"], disp["REFRESH"])
    c.display(disp, 0.0, 0.0, 1.62)
    return c


# ---- The whole computer ----

def bus(p):
    # Who answers when the processor reads: the keys on a port (IORQ), the RAM in the upper
    # half of the memory (address bit 15), or else the ROM. The same two lines decide where a
    # write goes: into the RAM or to the screen.
    c = Chip("BUS", "decode", pitch=0.375)
    rom = c.input("ROM", -9.0, 5.0, bits=8)
    ram = c.input("RAM", -9.0, 3.5, bits=8)
    keys = c.input("KEYS", -9.0, 2.0, bits=8)
    hi = c.input("ADDRESS HI", -9.0, 0.0, bits=8)
    mreq = c.input("MREQ", -9.0, -2.0, colour="green")
    iorq = c.input("IORQ", -9.0, -3.0, colour="green")
    wr = c.input("WR", -9.0, -4.0, colour="green")
    sa = c.add(p.descs["8-1BIT"], -5.0, 0.0)
    m1 = c.add(p.descs["MUX 8"], 0.0, 4.0)
    m2 = c.add(p.descs["MUX 8"], 5.0, 3.0)
    a1 = c.add(p.descs["AND 3"], 0.0, -2.0)
    a2 = c.add(p.descs["AND"], 0.0, -4.0)
    q = c.output("DATA", 9.0, 3.0, bits=8)
    w1 = c.output("WRITE RAM", 9.0, -2.0)
    w2 = c.output("WRITE PORT", 9.0, -4.0)
    c.wire(rom, m1["A"])
    c.wire(ram, m1["B"])
    c.wire(hi, sa["IN"])
    c.wire(sa["OUT H"], m1["SEL"], a1["A"])
    c.wire(m1["OUT"], m2["A"])
    c.wire(keys, m2["B"])
    c.wire(iorq, m2["SEL"], a2["A"])
    c.wire(mreq, a1["B"])
    c.wire(wr, a1["C"], a2["B"])
    c.wire(m2["OUT"], q)
    c.wire(a1["OUT"], w1)
    c.wire(a2["OUT"], w2)
    return c


def computer(p):
    c = Chip("COMPUTER", "top", pitch=0.5)
    d = p.descs
    clock = c.add(d["CLOCK"], -20.0, -9.0)
    one = c.add(d["NOT"], -23.5, -6.5, label="1")
    pulse = c.add(d["PULSE"], -20.0, -6.5, label="POWER ON")
    pulse.internal = [6, 0, 0]
    keys = [c.key(-20.0, 6.0 - k * 1.0, ch) for k, ch in enumerate("FDSAW")]
    key_r = c.key(-20.0, -4.5, "R")
    reset = c.add(d["OR"], -15.0, -5.5, label="RESET")
    km = c.add(d["1-8BIT"], -15.0, 4.0, label="KEYS")
    sel = c.add(d["BUS"], -9.0, 1.0)
    cpu = c.add(d["Z80"], -2.0, 0.0)
    rom = c.add(d["ROM 4K"], 6.0, 5.0, label="PROGRAM")
    ram = c.add(d["RAM 256"], 6.0, 0.0)
    scr = c.add(d["SCREEN"], 15.0, 0.0)
    led = c.add(d["LED"], 6.0, -6.0, label="HALT")
    led.internal = [0]  # its colour
    c.wire(one["OUT"], pulse["IN"])
    c.wire(pulse["PULSE"], reset["A"])
    c.wire(key_r["OUT"], reset["B"])
    c.wire(reset["OUT"], cpu["RESET"], scr["RESET"])
    c.wire(clock["CLK"], cpu["CLK"], ram["CLK"], scr["CLK"])
    for k, b in enumerate("EDCBA"):
        c.wire(keys[k]["OUT"], km[f"IN {b}"])
    c.wire(km["OUT"], sel["KEYS"])
    c.wire(sel["DATA"], cpu["DATA"])
    c.wire(cpu["ADDRESS HI"], rom["ADDRESS HI"], sel["ADDRESS HI"])
    c.wire(cpu["ADDRESS LO"], rom["ADDRESS LO"], ram["ADDRESS"], scr["PORT"])
    c.wire(cpu["DATA OUT"], ram["D"], scr["DATA"])
    for n in ("MREQ", "IORQ", "WR"):
        c.wire(cpu[n], sel[n])
    c.wire(cpu["HALT"], led["IN"])
    c.wire(rom["DATA"], sel["ROM"])
    c.wire(ram["Q"], sel["RAM"])
    c.wire(sel["WRITE RAM"], ram["WRITE"])
    c.wire(sel["WRITE PORT"], scr["WRITE"])
    return c


PROGRAM_FILE = "maze.txt"
OTHER_FILE = "squares.txt"


def squares():
    with open(os.path.join(HERE, "programs", "squares.asm")) as f:
        return f.read()


def build(source):
    """The words of a program (the first byte of a word is the low one, as in .bin and Intel
    HEX files), and the text of its program file."""
    data, listing = z80asm.assemble(source)
    assert len(data) <= 4096, len(data)
    data = data + [0] * (len(data) % 2)
    words = [data[i + 1] << 8 | data[i] for i in range(0, len(data), 2)]
    out = [" ".join(f"{w:04X}" for w in words[i:i + 8]) + f"   ; {2 * i:04X}" for i in range(0, len(words), 8)]
    out += ["", "; address  bytes          assembly"]
    for start, code, raw in listing:
        dump = " ".join(f"{b:02X}" for b in code[:4]) + (" .." if len(code) > 4 else "")
        out.append((f"; {start:04X}     {dump:<14} {raw}" if code else f"; {'':23}{raw}").rstrip())
    return words, "\n".join(out) + "\n"


def project():
    """The Z80 project: the processor and the computer around it."""
    import z80
    from floorplan import tidy
    words, text = build(maze.source())
    p = z80.project()
    p.startup = "COMPUTER"
    p.steps_per_second = 100000
    p.programs[PROGRAM_FILE] = text
    p.programs[OTHER_FILE] = build(squares())[1]
    p.collections.append(("COMPUTER", []))
    for f in (ram_byte, ram8, ram64, hold8, lambda p: tidy(ram256(p)), lambda p: tidy(rom4k(p, words)), lambda p: tidy(counter8(p)),
              lambda p: tidy(screen(p)), lambda p: tidy(bus(p)), computer):
        ch = f(p)
        p.add(ch)
        p.collections[-1][1].append(ch.name)
    return p

