"""A small Z80 assembler: assemble(source) gives the bytes and a listing.

    label:  LD A, (IX+5)      ; the usual Zilog names, in capitals or not
            DB 1, 2, "text"   ; bytes          DW 1234h  words
            DS 10             ; ten zeros      ALIGN 256
    name    EQU 5

Numbers are 12, 0x0C, 0Ch, %1100 or 'c'; expressions may use + - * / & | ^ << >> ( ) and
names, HIGH(x) and LOW(x), and $ for the address of the instruction.
"""

import re

R8 = ["B", "C", "D", "E", "H", "L", "(HL)", "A"]
R16 = ["BC", "DE", "HL", "SP"]
R16S = ["BC", "DE", "HL", "AF"]
CC = ["NZ", "Z", "NC", "C", "PO", "PE", "P", "M"]
ALU = ["ADD", "ADC", "SUB", "SBC", "AND", "XOR", "OR", "CP"]
ROT = ["RLC", "RRC", "RL", "RR", "SLA", "SRA", "SLL", "SRL"]
PLAIN = {
    "NOP": "00", "HALT": "76", "DI": "F3", "EI": "FB", "RLCA": "07", "RRCA": "0F", "RLA": "17", "RRA": "1F",
    "DAA": "27", "CPL": "2F", "SCF": "37", "CCF": "3F", "EXX": "D9", "RET": "C9", "NEG": "ED44", "RETN": "ED45", "RETI": "ED4D",
    "RRD": "ED67", "RLD": "ED6F", "LDI": "EDA0", "CPI": "EDA1", "INI": "EDA2", "OUTI": "EDA3", "LDD": "EDA8", "CPD": "EDA9",
    "IND": "EDAA", "OUTD": "EDAB", "LDIR": "EDB0", "CPIR": "EDB1", "INIR": "EDB2", "OTIR": "EDB3", "LDDR": "EDB8",
    "CPDR": "EDB9", "INDR": "EDBA", "OTDR": "EDBB"}
FIXED = {
    "EX DE,HL": "EB", "EX AF,AF'": "08", "EX (SP),HL": "E3", "LD SP,HL": "F9", "JP (HL)": "E9",
    "LD A,(BC)": "0A", "LD A,(DE)": "1A", "LD (BC),A": "02", "LD (DE),A": "12",
    "LD I,A": "ED47", "LD R,A": "ED4F", "LD A,I": "ED57", "LD A,R": "ED5F", "IM 0": "ED46", "IM 1": "ED56", "IM 2": "ED5E"}


class Error(Exception):
    pass


def _split(text):
    """Operands: split at commas outside brackets and quotes."""
    out, depth, quote, cur = [], 0, None, ""
    for ch in text:
        if quote:
            quote = None if ch == quote else quote
        elif ch in "\"'" and not cur.strip().upper().endswith("AF"):
            quote = ch
        elif ch == "(":
            depth += 1
        elif ch == ")":
            depth -= 1
        elif ch == "," and depth == 0:
            out.append(cur.strip())
            cur = ""
            continue
        cur += ch
    return out + [cur.strip()] if cur.strip() else out


def _strip_comment(line):
    quote = None
    for i, ch in enumerate(line):
        if quote:
            quote = None if ch == quote else quote
        elif ch == ";":
            return line[:i]
        elif ch == '"' or ch == "'" and line[i + 2:i + 3] == "'":
            quote = ch
    return line


class Assembler:
    def __init__(self, source):
        self.lines = source.split("\n")
        self.names = {}

    def value(self, text, must=True):
        def number(m):
            t = m.group(0)
            if t[0] == "'":
                return str(ord(t[1]))
            if t[0] == "%":
                return str(int(t[1:], 2))
            if t.lower().startswith("0x"):
                return str(int(t, 16))
            if t[-1] in "hH":
                return str(int(t[:-1], 16))
            return str(int(t))
        def name(m):
            t = m.group(0).upper()
            if t == "HIGH":
                return "_hi"
            if t == "LOW":
                return "_lo"
            if t in self.names:
                return str(self.names[t])
            if must and self.final:
                raise Error(f"unknown name {m.group(0)}")
            return "0"
        parts = re.split(r"('.'|(?<![\w%])%[01]+|\b0[xX][0-9A-Fa-f]+|\b\d[0-9A-Fa-f]*[hH]\b|\b\d+\b)", text)
        out = ""
        for i, part in enumerate(parts):
            if i % 2:
                out += number(re.match(".*", part))
            else:
                out += re.sub(r"[A-Za-z_][\w.]*", name, part.replace("$", f"({self.pc})").replace("/", "//"))
        try:
            return eval(out, {"__builtins__": {}}, {"_hi": lambda v: v >> 8 & 255, "_lo": lambda v: v & 255})
        except Error:
            raise
        except Exception:
            raise Error(f"cannot work out {text!r}")

    def byte(self, text):
        v = self.value(text)
        if self.final and not -128 <= v <= 255:
            raise Error(f"{text} = {v} does not fit in a byte")
        return v & 255

    def word(self, text):
        v = self.value(text) & 0xFFFF
        return [v & 255, v >> 8]

    def run(self):
        for self.final in (False, False, True):
            self.pc, self.out, self.listing = 0, [], []
            for number, raw in enumerate(self.lines, 1):
                try:
                    start = self.pc
                    data = self.line(_strip_comment(raw).strip())
                except Error as e:
                    raise Error(f"line {number}: {raw.strip()}\n  {e}")
                self.out += data
                self.pc += len(data)
                self.listing.append((start, data, raw.rstrip()))
        return self.out, self.listing

    def line(self, text):
        m = re.match(r"([A-Za-z_]\w*)\s+EQU\s+(.*)$", text, re.I)
        if m:
            self.names[m.group(1).upper()] = self.value(m.group(2))
            return []
        m = re.match(r"([A-Za-z_]\w*):\s*", text)
        if m:
            self.names[m.group(1).upper()] = self.pc
            text = text[m.end():]
        if not text:
            return []
        op, _, rest = text.partition(" ")
        op = op.upper()
        args = _split(rest)
        if op == "DB":
            out = []
            for a in args:
                out += [ord(ch) for ch in a[1:-1]] if a[0] == '"' else [self.byte(a)]
            return out
        if op == "DW":
            return [b for a in args for b in self.word(a)]
        if op == "DS":
            return [self.byte(args[1]) if len(args) > 1 else 0] * self.value(args[0])
        if op == "ALIGN":
            return [0] * (-self.pc % self.value(args[0]))
        # names of registers in capitals, without spaces; other operands as they are
        norm = []
        for a in args:
            u = re.sub(r"\s+", "", a).upper()
            norm.append(u if u in REGISTERS or re.match(r"\((IX|IY)[+-]", u) or u in ("(IX)", "(IY)") else a)
        return self.encode(op, norm)

    def encode(self, op, a):
        key = f"{op} {','.join(a)}".strip()
        if key in PLAIN or key in FIXED:
            return list(bytes.fromhex(PLAIN.get(key) or FIXED[key]))
        # IX and IY: like HL with a prefix
        for prefix, name in ((0xDD, "IX"), (0xFD, "IY")):
            if any(x.startswith((name, f"({name}")) for x in a):
                return self.indexed(prefix, name, op, a)
        return self.main(op, a)

    def indexed(self, prefix, name, op, a):
        disp = None
        b = []
        for x in a:
            m = re.match(rf"\({name}([+-].*)?\)$", x)
            if m and op != "JP":
                disp = self.value("0" + (m.group(1) or "+0"))
                if self.final and not -128 <= disp <= 127:
                    raise Error("the distance does not fit in a byte")
                b.append("(HL)")
            else:
                b.append({name: "HL", name + "H": "H", name + "L": "L", f"({name})": "(HL)"}.get(x, x))
        code = self.encode(op, b)
        if disp is None:
            return [prefix] + code
        if code[0] == 0xCB:
            return [prefix, 0xCB, disp & 255, code[1]]
        return [prefix, code[0], disp & 255] + code[1:]

    def main(self, op, a):
        n = len(a)
        mem = lambda x: x.startswith("(") and x.endswith(")")
        if op == "LD" and n == 2:
            d, s = a
            if d in R8 and s in R8 and (d, s) != ("(HL)", "(HL)"):
                return [0x40 | R8.index(d) << 3 | R8.index(s)]
            if d == "A" and mem(s):
                return [0x3A] + self.word(s)
            if s == "A" and mem(d):
                return [0x32] + self.word(d)
            if d in R16 and mem(s):
                return ([0x2A] if d == "HL" else [0xED, 0x4B | R16.index(d) << 4]) + self.word(s)
            if s in R16 and mem(d):
                return ([0x22] if s == "HL" else [0xED, 0x43 | R16.index(s) << 4]) + self.word(d)
            if d in R16:
                return [0x01 | R16.index(d) << 4] + self.word(s)
            if d in R8 and s not in REGISTERS:
                return [0x06 | R8.index(d) << 3, self.byte(s)]
        if op in ALU:
            if n == 2 and a[0] == "HL" and a[1] in R16 and op in ("ADD", "ADC", "SBC"):
                r = R16.index(a[1]) << 4
                return {"ADD": [0x09 | r], "ADC": [0xED, 0x4A | r], "SBC": [0xED, 0x42 | r]}[op]
            s = a[-1]
            if n == 1 or a[0] == "A":
                k = ALU.index(op) << 3
                return [0x80 | k | R8.index(s)] if s in R8 else [0xC6 | k, self.byte(s)]
        if op in ("INC", "DEC"):
            if a[0] in R8:
                return [(0x04 if op == "INC" else 0x05) | R8.index(a[0]) << 3]
            if a[0] in R16:
                return [(0x03 if op == "INC" else 0x0B) | R16.index(a[0]) << 4]
        if op in ROT and a[0] in R8:
            return [0xCB, ROT.index(op) << 3 | R8.index(a[0])]
        if op in ("BIT", "RES", "SET") and a[1] in R8:
            return [0xCB, 0x40 * (1 + ("BIT", "RES", "SET").index(op)) | (self.value(a[0]) & 7) << 3 | R8.index(a[1])]
        if op in ("PUSH", "POP") and a[0] in R16S:
            return [(0xC5 if op == "PUSH" else 0xC1) | R16S.index(a[0]) << 4]
        if op in ("JP", "CALL"):
            if n == 1:
                return [0xC3 if op == "JP" else 0xCD] + self.word(a[0])
            return [(0xC2 if op == "JP" else 0xC4) | CC.index(a[0]) << 3] + self.word(a[1])
        if op == "RET" and n == 1:
            return [0xC0 | CC.index(a[0]) << 3]
        if op in ("JR", "DJNZ"):
            d = self.value(a[-1]) - self.pc - 2
            if self.final and not -128 <= d <= 127:
                raise Error(f"{d} is too far for {op}")
            return [0x10 if op == "DJNZ" else 0x18 if n == 1 else 0x20 | CC.index(a[0]) << 3, d & 255]
        if op == "RST":
            return [0xC7 | self.value(a[0])]
        if op == "IN" and n == 2:
            return [0xED, 0x40 | R8.index(a[0]) << 3] if a[1] == "(C)" else [0xDB, self.byte(a[1])]
        if op == "OUT" and n == 2:
            return [0xED, 0x41 | R8.index(a[1]) << 3] if a[0] == "(C)" else [0xD3, self.byte(a[0])]
        raise Error("no such instruction")


REGISTERS = set(R8 + R16 + R16S + CC) | {"IX", "IY", "IXH", "IXL", "IYH", "IYL", "I", "R", "AF'", "(BC)", "(DE)", "(SP)", "(C)"}


def assemble(source):
    return Assembler(source).run()


def words(data):
    """The bytes as the 16-bit words of the program ROM: the first byte is the high one."""
    data = list(data) + [0] * (len(data) % 2)
    return [data[i] << 8 | data[i + 1] for i in range(0, len(data), 2)]


def rom_text(source, header):
    """The program file: the words of the ROM, and next to them the assembly."""
    data, listing = assemble(source)
    out = [f"; {l}".rstrip() for l in header.strip("\n").split("\n")]
    out.append("")
    pending, line_words = [], []
    text_of = {}
    for start, code, raw in listing:
        text_of.setdefault(start if code else ("note", start), []).append((code, raw))
    # one row of words per instruction would split words in half, so: rows of 8 words, and
    # the assembly afterwards
    ws = words(data)
    for i in range(0, len(ws), 8):
        out.append(" ".join(f"{w:04X}" for w in ws[i:i + 8]) + f"   ; {2 * i:04X}")
    out += ["", ";", "; The assembly this was made from, with the address and the bytes of each instruction:", ";"]
    for start, code, raw in listing:
        dump = " ".join(f"{b:02X}" for b in code[:4]) + (" .." if len(code) > 4 else "")
        out.append(f"; {start:04X}  {dump:<14} {raw}".rstrip() if code else f";                      {raw}".rstrip())
    return "\n".join(out) + "\n"
