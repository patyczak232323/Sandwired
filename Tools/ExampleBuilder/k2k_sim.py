"""Gate-level check of the K2K CPU: every NAND is simulated, memory is played by Python,
and the result is compared with a model of the instruction set."""
import random, sys
import k2k, netlist, rw

T = rw.ChipType
p = k2k.project("HLT")
f = netlist.Flat(p, "CPU")
print("CPU NAND gates:", len(f.nands))
assert not f.devices
val = [0] * f.n
readers = [[] for _ in range(f.n)]
for i, (a, b, o) in enumerate(f.nands):
    readers[a].append(i)
    if b != a:
        readers[b].append(i)
rng = random.Random(1)
for i in range(f.n):
    val[i] = rng.getrandbits(1)
driven = {o for _, _, o in f.nands}
ins = {n for k in ("MEM", "PORT", "RESET", "CLK") for n in f.pins[k]}
for i in range(f.n):
    if i not in driven and i not in ins:
        val[i] = 0

def settle(start):
    queue = list(start)
    queued = set(queue)
    steps = 0
    k = 0
    while k < len(queue):
        g = queue[k]; k += 1
        queued.discard(g)
        a, b, o = f.nands[g]
        v = 0 if val[a] and val[b] else 1
        if v != val[o]:
            val[o] = v
            for r in readers[o]:
                if r not in queued:
                    queued.add(r); queue.append(r)
        steps += 1
        assert steps < 3_000_000, "does not settle"

def set_(name, v):
    changed = []
    for i, n in enumerate(f.pins[name]):
        bit = v >> i & 1
        if val[n] != bit:
            val[n] = bit
            changed += readers[n]
    settle(changed)

def get(name):
    return sum(val[n] << i for i, n in enumerate(f.pins[name]))


class Model:
    def __init__(self, mem):
        self.m = list(mem); self.pc = self.a = self.x = self.z = self.c = self.sp = self.out = 0
        self.port = 0; self.halt = False

    def rd(self, a):
        return self.m[a & 0xFFF]

    def wr(self, a, v):
        if a & 0x800:
            self.m[a & 0xFFF] = v

    def step(self):
        if self.halt:
            return
        hi, lo = self.rd(self.pc), self.rd(self.pc + 1)
        self.pc = (self.pc + 2) & 0xFFF
        op, n = hi >> 4, (hi & 15) << 8 | lo

        def alu(kind, b):
            if kind == "add":
                r = self.a + b; self.c = r >> 8
            elif kind == "sub":
                r = self.a + (b ^ 255) + 1; self.c = r >> 8
            else:
                r = {"and": self.a & b, "or": self.a | b, "xor": self.a ^ b, "ld": b}[kind]
            r &= 255
            self.z = int(r == 0)
            return r
        if op == 0:
            s = k2k.SUBS[hi & 15]
            if s == "LDI": self.a = alu("ld", lo)
            elif s in ("ADDI", "SUBI", "ANDI", "ORI", "XORI"): self.a = alu(s[:-1].lower(), lo)
            elif s == "CMPI": alu("sub", lo)
            elif s == "INP": self.a = alu("ld", self.port)
            elif s == "OUTP": self.out = self.a
            elif s == "TAX": self.x = self.a
            elif s == "TXA": self.a = alu("ld", self.x)
            elif s == "INX": self.x = (self.x + 1) & 255
            elif s == "SHR":
                c = self.a & 1; self.a = alu("ld", self.a >> 1); self.c = c
            elif s == "RET":
                h = self.rd(0xF00 | self.sp); self.sp = (self.sp + 1) & 255
                l = self.rd(0xF00 | self.sp); self.sp = (self.sp + 1) & 255
                self.pc = (h & 15) << 8 | l
            elif s == "HLT": self.halt = True
            return
        name = k2k.OPS[op]
        ea = n if name not in ("LDAX", "STAX") else (n & 0xF00) | ((n + self.x) & 255)
        if name in ("LDA", "LDAX"): self.a = alu("ld", self.rd(ea))
        elif name in ("STA", "STAX"): self.wr(ea, self.a)
        elif name in ("ADD", "SUB", "AND", "OR", "XOR"): self.a = alu(name.lower(), self.rd(ea))
        elif name == "CMP": alu("sub", self.rd(ea))
        elif name == "JMP" or (name == "JZ" and self.z) or (name == "JNZ" and not self.z) or (name == "JC" and self.c):
            self.pc = n
        elif name == "CALL":
            for byte in (self.pc & 255, self.pc >> 8):
                self.sp = (self.sp - 1) & 255
                self.wr(0xF00 | self.sp, byte)
            self.pc = n


class Board:
    def __init__(self, mem):
        self.mem = list(mem)
        settle(range(len(f.nands)))
        set_("CLK", 0); set_("RESET", 1)
        for _ in range(3):
            self.tick()
        set_("RESET", 0)
        self.mem = list(mem)  # before the reset the CPU may write anywhere

    def addr(self):
        return (get("HIGH") & 15) << 8 | get("ADDRESS")

    def tick(self):
        set_("MEM", self.mem[self.addr()])
        if get("WRITE"):
            a = self.addr()
            if a & 0x800:
                self.mem[a] = get("DATA")
        set_("CLK", 1)
        set_("CLK", 0)
        set_("MEM", self.mem[self.addr()])

    def t(self):
        ks = [k for k, v in f.names.items() if "SEQUENCER" in k and k.rsplit(".", 1)[1][0] == "T" and k.count("/") == 2]
        return ks


def length(model):
    hi = model.rd(model.pc); op = hi >> 4
    if op == 0:
        return {14: 8}.get(hi & 15, 5)
    name = k2k.OPS[op]
    if name in ("JMP", "JZ", "JNZ", "JC"): return 5
    if name in ("STA", "STAX"): return 7
    if name == "CALL": return 11
    return 6


def lockstep(program, count, port=0, label=""):
    mem = program + [0] * (4096 - len(program))
    b, m = Board(mem), Model(mem)
    m.port = port
    set_("PORT", port)
    for i in range(count):
        at = m.pc
        for _ in range(length(m)):
            b.tick()
        m.step()
        got = (get("A"), get("OUT"), b.mem[0x800:])
        exp = (m.a, m.out, m.m[0x800:])
        assert got[0] == exp[0], f"{label} instr {i} @{at:03X}: A={got[0]} expected {exp[0]}"
        assert got[1] == exp[1], f"{label} instr {i} @{at:03X}: OUT={got[1]} expected {exp[1]}"
        diff = [(hex(0x800 + j), x, y) for j, (x, y) in enumerate(zip(got[2], exp[2])) if x != y]
        assert not diff, f"{label} instr {i} @{at:03X}: RAM {diff[:5]}"
    print("OK", label, count, "instructions")
    return m


ALL = """
.equ V 0x800
        LDI 200
        ADDI 100
        JC c1
        HLT
c1:     STA V
        SUBI 44
        JZ z1
        HLT
z1:     LDI 5
        SUBI 9
        JC bad
        STA 0x9AB
        LDI 0xF0
        ANDI 0x3C
        ORI 1
        XORI 0xFF
        STA 0x801
        CMPI 0xCE
        JNZ bad
        LDI 9
        ADD 0x801
        SUB 0x800
        AND 0x801
        OR 0x9AB
        XOR 0x801
        CMP 0x801
        LDA 0x9AB
        SHR
        SHR
        SHR
        LDI 3
        TAX
        INX
        TXA
        LDI 0x77
        STA 0x810,X
        LDI 0
        LDA 0x810,X
        OUT
        CALL sub1
        ADDI 1
        IN
        OUT
        LDI 0
        STA 0x100
        LDA 0x000
        HLT
bad:    HLT
sub1:   CALL sub2
        ADDI 2
        RET
sub2:   LDI 40
        OUT
        RET
"""

if __name__ == "__main__":
    lockstep(k2k.assemble(ALL), 56, port=0x5A, label="all instructions")
    m = lockstep(k2k.assemble(open("programs/k2k_demo.asm").read()), 260, port=0, label="fibonacci")
    lockstep(k2k.assemble(open("programs/k2k_demo.asm").read()), 30, port=0xA7, label="echo")
    for seed in range(4):
        r = random.Random(seed)
        src = ["LDI 0", "TAX", "ADDI 0"]
        for _ in range(60):
            src.append(r.choice(["LDI %d", "ADDI %d", "SUBI %d", "ANDI %d", "ORI %d", "XORI %d", "CMPI %d"]) % r.randrange(256))
            src.append(r.choice(["STA", "ADD", "SUB", "AND", "OR", "XOR", "CMP", "LDA"]) + " %d" % r.randrange(0x800, 0x810))
            src.append(r.choice(["SHR", "TAX", "TXA", "INX", "OUT", "NOP"]))
        lockstep(k2k.assemble("\n".join(src)), 183, label=f"random {seed}")
