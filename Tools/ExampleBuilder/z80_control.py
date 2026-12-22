"""What the control part of the Z80 does, as equations.

An instruction runs in steps, one per clock tick: M0 fetches (and decodes) the opcode,
M1 to M5 do the rest, MD fetches the displacement of (IX+d). Most instructions that only
use registers are finished in M0.

An opcode is read as three fields, xx yyy zzz. yyy is D2 D1 D0 (the destination register
in most instructions, or the operation), zzz is S2 S1 S0 (the source register).

    register numbers   0-5  B C D E H L    6  TEMP (the low half of WZ, and what an
                       instruction with (HL) works on)   7  A
                       8  W    9  R    10 PC high  11 PC low   12 I   13 F
                       14 SP high   15 SP low
    pair numbers       0 BC   1 DE   2 HL (IX, IY)   3 SP   4 WZ   5 PC
                       6 the restart/interrupt vector   7 A and TEMP (the port address)
"""

# Names shown on the pins.
NAMES = {
    "EXAF": "EX AF", "LDPNN": "LD rr,nn", "ADDHL": "ADD HL,rr", "BCDE": "LD A,(rr)", "LDNNA": "LD A,(nn)",
    "LDNNP": "LD rr,(nn)", "INCRP": "INC rr", "INCR": "INC r", "DECR": "DEC r", "LDRN": "LD r,n",
    "ACC": "A OPS", "ROTA": "RLCA...", "LDRR": "LD r,r", "RETX": "RET", "JPHL": "JP (HL)", "LDSP": "LD SP,HL",
    "JPX": "JP nn", "CALLX": "CALL nn", "COND": "IF cc", "OUTN": "OUT (n),A", "INN": "IN A,(n)",
    "EXSP": "EX (SP),HL", "EXDE": "EX DE,HL", "ALUN": "ALU n", "ALUR": "ALU r", "INRC": "IN r,(C)",
    "OUTRC": "OUT (C),r", "HLRP": "ADC HL,rr", "LDIA": "LD I,A", "LDRA": "LD R,A", "LDAI": "LD A,I",
    "LDAR": "LD A,R", "BLD": "LDIR...", "BCP": "CPIR...", "BIN": "INIR...", "BOUT": "OTIR...",
    "CBP": "CB..", "DDP": "DD..", "EDP": "ED..", "FDP": "FD..", "MEM": "(HL)", "NN": "nn", "ADD16": "HL+rr",
    "RXD": "RLD RRD", "BLK": "BLOCK", "BIO": "BLOCK IO", "IDX": "IX/IY", "ALU": "ALU OP", "ALUX": "ALU NOW",
    "G0": "00......", "G1": "01......", "G2": "10......", "G3": "11......", "E1": "ED 01...", "E2": "ED 101..",
    "PREF": "PREFIX", "IV": "INT IM2", "INTA": "INT ACK", "POPS": "POP STEP", "PUSHS": "PUSH STEP",
    "MEMC": "(HL) STEP", "BSTEP": "BLOCK STEP", "BDEC": "BC-1 STEP", "HLC": "HL STEP", "SPX": "SP STEP",
    "WZC": "WZ STEP", "AZC": "PORT STEP", "IMM": "NEXT BYTE", "REL": "PC+d", "BACK": "PC-2", "VEC": "VECTOR",
    "INT_PIN": "INT PIN", "SERVE": "NMI ACTIVE", "WPE": "WP ON", "WBE": "WB ON", "FZ": "Z FLAG", "FN": "N FLAG", "FCY": "C FLAG", "NZ16": "SUM<>0", "SUM": "USE SUM", "ZERO": "ZERO",
}

STEPS = ["M0", "MD", "M1", "M2", "M3", "M4", "M5"]
FIELDS = ["G0", "G1", "G2", "G3", "E1", "E2"] + [f"Y{i}" for i in range(8)] + [f"Z{i}" for i in range(8)] \
    + ["D2", "D1", "D0", "S2", "S1", "S0"]

# ---- which instruction is it ----

DECODE_LOW = [      # opcodes 00...... and 01......
    ("LDRR", "G1 !Y6 | G1 !Z6"),
    ("HALT", "G1 Y6 Z6"),
    ("LDRN", "G0 Z6"),
    ("INCR", "G0 Z4"),
    ("DECR", "G0 Z5"),
    ("ACC", "G0 Z7"),
    ("ROTA", "G0 Z7 !D2"),
    ("DAA", "G0 Z7 Y4"),
    ("CPL", "G0 Z7 Y5"),
    ("SCF", "G0 Z7 Y6"),
    ("CCF", "G0 Z7 Y7"),
    ("LDPNN", "G0 Z1 !D0"),
    ("ADDHL", "G0 Z1 D0"),
    ("INCRP", "G0 Z3"),
    ("BCDE", "G0 Z2 !D2"),
    ("LDNNA", "G0 Z2 D2 D1"),
    ("LDNNP", "G0 Z2 Y4 | G0 Z2 Y5 | E1 Z3"),
    ("EXAF", "G0 Z0 Y1"),
    ("DJNZ", "G0 Z0 Y2"),
    ("JR", "G0 Z0 Y3 | G0 Z0 D2"),
]

DECODE_HIGH = [     # opcodes 11......
    ("ALUN", "G3 Z6"),
    ("POP", "G3 Z1 !D0"),
    ("PUSH", "G3 Z5 !D0"),
    ("RETX", "G3 Z0 | G3 Z1 Y1 | E1 Z5"),
    ("JPX", "G3 Z2 | G3 Z3 Y0"),
    ("CALLX", "G3 Z4 | G3 Z5 Y1"),
    ("RST", "G3 Z7"),
    ("COND", "G3 Z0 | G3 Z2 | G3 Z4 | G0 Z0 D2"),
    ("JPHL", "G3 Z1 Y5"),
    ("LDSP", "G3 Z1 Y7"),
    ("EXSP", "G3 Z3 Y4"),
    ("EXDE", "G3 Z3 Y5"),
    ("EXX", "G3 Z1 Y3"),
    ("OUTN", "G3 Z3 Y2"),
    ("INN", "G3 Z3 Y3"),
    ("DI", "G3 Z3 Y6"),
    ("EI", "G3 Z3 Y7"),
    ("CBP", "G3 Z3 Y1"),
    ("DDP", "G3 Z5 Y3"),
    ("EDP", "G3 Z5 Y5"),
    ("FDP", "G3 Z5 Y7"),
]

DECODE_ED = [       # opcodes after the ED prefix
    ("INRC", "E1 Z0"),
    ("OUTRC", "E1 Z1"),
    ("HLRP", "E1 Z2"),
    ("NEG", "E1 Z4"),
    ("RETN", "E1 Z5"),
    ("IM", "E1 Z6"),
    ("LDIA", "E1 Z7 Y0"),
    ("LDRA", "E1 Z7 Y1"),
    ("LDAI", "E1 Z7 Y2"),
    ("LDAR", "E1 Z7 Y3"),
    ("RRD", "E1 Z7 Y4"),
    ("RXD", "E1 Z7 Y4 | E1 Z7 Y5"),
    ("BLD", "E2 Z0"),
    ("BCP", "E2 Z1"),
    ("BIN", "E2 Z2"),
    ("BOUT", "E2 Z3"),
    ("BIO", "E2 Z2 | E2 Z3"),
    ("BLK", "E2 !S2"),
]

FAMILIES = [        # instructions that have something in common
    ("MEM", "LDRR Z6 | LDRR Y6 | G2 Z6 | LDRN Y6 | INCR Y6 | DECR Y6 | CB Z6 | CB IDX"),
    ("ALU", "G2 | ALUN"),
    ("ADD16", "ADDHL | HLRP"),
    ("NN", "LDNNA | LDNNP | JPX | CALLX"),
    ("PREF", "CBP | DDP | EDP | FDP"),
]

INDEX_BYTE = [("INDEX_BYTE", "IDX !MEM !CB")]     # H and L mean the halves of IX or IY

# ---- how long it takes ----

LENGTHS = [         # GO1: there is a step M1 ... END1: M1 is the last one, and so on
    ("GO1", "MEM | LDRN | LDPNN | ADD16 | INCRP | BCDE | NN | DJNZ | JR | ALUN | POP | PUSH"
            " | RETX !SKIP | RST | JPHL | LDSP"),
    ("GO1B", "EXSP | OUTN | INN | INRC | OUTRC | RXD | BLK | LDAR"),
    ("END1", "LDRR | G2 | CB X1 | LDRN !Y6 | INCRP | BCDE | JR SKIP | DJNZ ZERO | ALUN | JPHL | LDSP | INRC | OUTRC | LDAR"),
    ("GO3", "LDNNA | LDNNP | CALLX !SKIP | RST | EXSP | RXD | BLK"),
    ("GO4", "LDNNP | CALLX | RST IV | EXSP | BLD D1 NZ16 | BCP D1 NZ16 !FZ | BIO D1 !FZ"),
]

NEXT_STEP = [
    ("NEXT_D", "M0 IDX MEM !CB | M0 IDX CBP"),
    ("NEXT_1", "M0 GO1 !IDX | M0 GO1 !MEM | M0 GO1 CB | M0 GO1B | MD !CB"),
    ("NEXT_2", "M1 !END1"),
    ("NEXT_3", "M2 GO3"),
    ("NEXT_4", "M3 GO4"),
    ("NEXT_5", "M4 EXSP"),
]

PREFIX_NEXT = [
    ("NEXT_CB", "CBP | CB !LAST"),
    ("NEXT_ED", "EDP | ED !LAST"),
    ("NEXT_IX", "DDP | IX !LAST !FDP !EDP"),
    ("NEXT_IY", "FDP | IY !LAST !DDP !EDP"),
]

# ---- where the address comes from ----

CYCLES = [          # what kind of step it is, as far as the address goes
    ("IMM", "MD | M1 LDPNN | M1 LDRN | M1 JR | M1 DJNZ | M1 NN | M1 INN | M1 OUTN | M1 ALUN"
            " | M2 LDPNN | M2 NN | M4 RST"),
    ("REL", "M2 JR | M2 DJNZ"),
    ("BACK", "M4 BLK"),
    ("VEC", "M3 RST"),
    ("POPS", "M1 POP | M1 RETX | M1 EXSP | M2 POP | M2 RETX"),
    ("PUSHS", "M1 PUSH | M1 RST | M2 PUSH | M2 RST | M3 CALLX | M4 CALLX"),
    ("SPX", "M2 EXSP | M3 EXSP | M4 EXSP"),
    ("MEMC", "M1 MEM !LDRN | M2 MEM"),
    ("HLC", "M1 ADD16 | M2 ADD16 | M1 JPHL | M1 LDSP | M1 RXD | M2 RXD | M1 BLD | M1 BCP | M1 BOUT | M3 BIN"),
    ("BSTEP", "M1 BLD | M1 BCP | M1 BOUT | M2 BLD | M3 BIN"),
    ("BDEC", "M3 BLD | M3 BCP"),
    ("WZC", "M3 LDNNA | M3 LDNNP | M4 LDNNP | M5"),
    ("AZC", "M2 INN | M2 OUTN"),
    ("IDLE", "M1 INCRP | M1 JPHL | M1 LDSP"),
    ("NEXT_JUMP", "M2 JPX !SKIP | M2 RETX | M4 CALLX | M4 RST"),
    ("LOAD_d", "MD | M1 JR | M1 DJNZ"),
]

ADDRESS_CODES = [   # which pair is the address, what is added to it, where the sum goes
    ("RP2", "M0 | IMM | REL | BACK | VEC | WZC | AZC"),
    ("RP1", "VEC | POPS | PUSHS | SPX | MEMC | HLC | AZC | M1 INCRP D2"),
    ("RP0", "M0 !JUMP | IMM | REL | BACK | POPS | PUSHS | SPX | AZC | M2 BLD | M1 INCRP D1 | M1 BCDE D1"),
    ("+1", "M0 !STAY | IMM | VEC IV | POPS | BSTEP !D0 | M3 LDNNP | M1 INCRP !D0"),
    ("-1", "PUSHS | BSTEP D0 | BDEC | M3 EXSP | M1 INCRP D0"),
    ("+d", "REL | MEMC IDX"),
    ("SUM", "PUSHS | MEMC"),
    ("WP2", "M0 | IMM | REL | BACK | VEC | M3 LDNNP | M1 JPHL"),
    ("WP1", "POPS | PUSHS | M1 BSTEP | M3 BSTEP | M5 | M3 EXSP | M1 INCRP D2 | M1 LDSP"),
    ("WP0", "M0 | IMM | REL | BACK | VEC | POPS | PUSHS | M2 BSTEP | M3 EXSP | M1 INCRP D1 | M1 JPHL | M1 LDSP"),
    ("WPE", "M0 | IMM | REL | BACK | VEC | POPS | PUSHS | BSTEP | BDEC | M5 | M3 EXSP | M3 LDNNP"
            " | M1 INCRP | M1 JPHL | M1 LDSP"),
]

# ---- which register is read, and which one is written ----

READ_KINDS = [
    ("RD_S", "LDRR | G2 | M0 CB"),
    ("RD_D", "INCR | DECR | OUTRC"),
    ("RD_LOW", "M1 ADD16 | M3 LDNNP | M4 EXSP | M2 PUSH"),
    ("RD_HIGH", "M2 ADD16 | M4 LDNNP | M3 EXSP | M1 PUSH"),
    ("RD_A", "ACC | NEG | BCDE | LDNNA | OUTN | LDIA | LDRA"),
    ("RD_T", "LDRN | M2 CB | M2 BLD | M3 BIO | RXD"),
    ("RD_PCH", "M1 RST | M3 CALLX"),
    ("RD_PCL", "M2 RST | M4 CALLX"),
]
READ_CODES = [
    ("RB3", "RD_PCH | RD_PCL | LDAI | LDAR | ADD16 D2 D1 | LDNNP D2 D1 | M2 PUSH D2 D1"),
    ("RB2", "RD_S S2 | RD_D D2 | RD_HIGH D2 | RD_LOW D2 | RD_A | RD_T | LDAI"),
    ("RB1", "RD_S S1 | RD_D D1 | RD_HIGH D1 | RD_LOW D1 !PUSH | RD_LOW D1 !D2 | RD_A | RD_T | RD_PCH | RD_PCL"),
    ("RB0", "RD_S S0 | RD_D D0 | RD_LOW | RD_A | RD_PCL | LDAR | M1 PUSH D2 D1"),
]

WRITE_KINDS = [
    ("WR_D", "LDRR | LDRN | INCR | DECR | INRC"),
    ("WR_S", "CB !M1"),
    ("WR_A", "ALU | ACC | BCDE | NEG | LDAI | LDAR | M2 INN | M3 LDNNA | M3 RXD"),
    ("WR_T", "M1 NN | M1 INN | M1 OUTN | M1 RETX | M1 EXSP | M1 CB | M1 BLK | M1 RXD | M0 INT | M3 RST"),
    ("WR_W", "M2 NN | M2 RETX | M2 EXSP | M4 RST"),
    ("WR_LOW", "M1 LDPNN | M1 POP | M3 LDNNP"),
    ("WR_HIGH", "M2 LDPNN | M2 POP | M4 LDNNP"),
]
WRITE_CODES = [
    ("WB3", "WR_W | LDIA | LDRA | LDPNN D2 D1 | M1 POP D2 D1 | M3 LDNNP D2 D1 | M4 LDNNP D2 D1"),
    ("WB2", "WR_D D2 | WR_S S2 | WR_A | WR_T | WR_LOW D2 | WR_HIGH D2 | ADD16 | LDIA"),
    ("WB1", "WR_D D1 | WR_S S1 | WR_A | WR_T | WR_HIGH D1 | WR_LOW D1 !POP | WR_LOW D1 !D2"),
    ("WB0", "WR_D D0 | WR_S S0 | WR_A | WR_LOW | M1 ADD16 | LDRA | M2 POP D2 D1"),
]
WRITE_ENABLE = [
    ("WBE1", "WR_T | WR_W | LDRR EXEC | M1 LDRN | INCR | DECR | CB EXEC !X1 | ALUX !Y7 | ACC | NEG"
             " | M1 INRC | M2 INN"),
    ("WBE2", "M1 LDPNN | M2 LDPNN | M1 POP | M2 POP | M1 ADD16 | M2 ADD16 | M1 BCDE D0 | M3 LDNNA D0"
             " | M3 LDNNP D0 | M4 LDNNP D0 | M3 RXD | LDAI | M1 LDAR"),
    ("WBE3", "LDIA | LDRA | M0 DJNZ | M2 BIO"),
]

# ---- the ALU ----

ALU_STEP = [        # when the operation itself happens, and whether it works on the data bus
    ("EXEC", "M0 !MEM | M1 LDRR | M1 G2 | M1 CB X1 | M2"),
    ("NO_IN", "LDRR Y6 | ADD16 | DJNZ | PUSH | RST | BCDE !D0 | OUTRC | LDAR"),
]
ALU_CONTROL = [
    ("X=DATA", "M1 !NO_IN | M2 LDPNN | M2 NN | M2 POP | M2 RETX | M2 EXSP | M2 INN | M3 LDNNA D0 | M3 LDNNP D0"
               " | M3 RST | M4 LDNNP D0 | M4 RST | M0 INT"),
    ("ALUX", "G2 EXEC | M1 ALUN"),
    ("SUB", "ALU D1 !D2 | ALU Y7 | HLRP !D0 | NEG | DAA FN | M1 BCP"),
    ("USE_C", "ALU D0 !D2 | HLRP | M2 ADDHL"),
    ("L=LOW", "M1 ADD16"),
    ("L=HIGH", "M2 ADD16"),
    ("L=K", "INCR | DECR | NEG | M0 DJNZ | CPL | M2 BIO"),
    ("K", "DECR | DJNZ | CPL | BIO"),
    ("ADD", "ALU !D2 | ALU Y7 | INCR EXEC | DECR EXEC | M1 ADD16 | M2 ADD16 | M0 DJNZ | NEG | DAA | M1 BCP | M2 BIO"),
    ("ROTATE", "ROTA | CB X0 EXEC"),
    ("BITS", "CB !X0 EXEC"),
]

FLAG_LOADS = [      # which flags change
    ("F_SZ", "ALUX | INCR EXEC | DECR EXEC | CB EXEC X0 | CB EXEC X1 | DAA | NEG | M1 INRC | M1 HLRP | M2 HLRP"
             " | LDAI | M1 LDAR | M3 RXD | M1 BCP | M2 BIO"),
    ("F_C", "ALUX | M1 ADD16 | M2 ADD16 | NEG | CB EXEC X0 | ACC !CPL"),
]
FLAG_LOADS2 = [
    ("F_HN", "F_SZ | ACC | M1 ADDHL | M2 ADDHL | M3 BLD"),
    ("F_PV", "F_SZ | M3 BLD | M3 BCP"),
    ("ARITH", "ADD !DAA"),
    ("IFFX", "LDAI | LDAR"),
    ("HIGH", "M2 HLRP"),
]

FLAG_LOGIC = [      # what they change to
    ("NEW_Z", "ZERO !HIGH | ZERO FZ"),
    ("NEW_H", "ADD HALF !DECR | DECR !HALF | CCF FCY | ALU Y4 | CB X1 | CPL"),
    ("NEW_PV", "ARITH OVER | IFFX IFF2 | BDEC NZ16 | PARITY !ARITH !IFFX !BDEC"),
    ("NEW_N", "SUB | DECR | CPL | BIO"),
    ("NEW_C", "ARITH CARRY | ROTATE SHIFTED | SCF | CCF !FCY | DAA DAA_CARRY"),
]

# ---- the pins of the processor ----

BUS_CONTROL = [
    ("WRITE_1", "M1 LDRR Y6 | M1 BCDE !D0 | M1 OUTRC | M1 PUSH | M1 RST | M2 MEM | M2 PUSH | M2 RST"
                " | M2 OUTN | M2 BLD | M2 RXD"),
    ("WRITE_2", "M3 LDNNA !D0 | M3 LDNNP !D0 | M3 CALLX | M3 EXSP | M3 BIO | M4 LDNNP !D0 | M4 CALLX | M4 EXSP"),
    ("READ", "M0 !INT | MD | M1 DJNZ | X=DATA !IDLE !M0"),
    ("IORQ", "M0 INTA | M1 INRC | M1 OUTRC | M1 BIN | M2 INN | M2 OUTN | M3 BOUT"),
    ("COUNT_R", "M0 !CB | M0 !IDX"),
]
BUS_PINS = [
    ("WR", "WRITE_1 | WRITE_2"),
    ("MREQ", "WRITE_1 !IORQ | WRITE_2 !IORQ | READ !IORQ"),
]

INTERRUPT_TAKE = [
    ("TAKE_INT", "LAST INT_PIN IFF1 !EI !DI !PENDING"),
    ("TAKE_NMI", "LAST PENDING"),
]
INTERRUPT_NEXT = [
    ("NEXT_INT", "TAKE | INT !LAST"),
    ("NEXT_SERVE", "TAKE_NMI | SERVE !LAST"),
    ("NEXT_HALT", "HALT !TAKE | HALTED !TAKE"),
    ("NEXT_IFF1", "EI !TAKE | RETN IFF2 !TAKE | IFF1 !DI !RETN !TAKE"),
    ("NEXT_IFF2", "EI | IFF2 !DI !TAKE_INT"),
    ("NEXT_IM2", "IM D1 D0 | IM2 !IM"),
    ("NEXT_PEND", "NMI !BEFORE | PENDING !TAKE_NMI"),
]
INTERRUPT_LINES = [
    ("STAY", "INT | HALTED"),
    ("INTA", "INT !SERVE"),
    ("IV", "INT IM2 !SERVE"),
]
