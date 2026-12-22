"""The program of the Z80 example: programs/maze.asm with its tables worked out."""

import math
import os

import z80asm

HERE = os.path.dirname(os.path.abspath(__file__))
ONE = 106               # the length of a direction in the sine table
VIEW, HALF = 54, 27     # as in maze.asm

# From above, north up; a digit is a wall of that colour. The way in is at the bottom left.
MAP = """
1111111111111111
1......2.......1
1..22..2..444..1
1..2......4....1
1..2..3...4..5.1
1.....3......5.1
16.6..3..11..5.1
1......7.1.....1
1..33..7....22.1
1......7..4....1
1.555.....4..6.1
1...5..22.4....1
1.7......2..33.1
1.7..44......3.1
1..............1
1111111111111111
""".split()

# The round the program walks on its own: squares to go to (x, y; 0, 0 is the bottom left of the
# map), and "F" to fire there.
START = (1, 1)
ROUND = [(3, 1), (3, 3), "F", (6, 3), (6, 5), (8, 5), "F", (8, 10), (11, 10), (12, 12), "F", (14, 12), (14, 8), (10, 8),
         "F", (11, 6), (11, 1), (8, 1), "F", (1, 1)]

# keys, as port 0 gives them
W, A, S, D, F = 1, 2, 4, 8, 16

# 5 x 7 letters, columns from left to right, bit 0 at the top
FONT = {"S": (0x46, 0x49, 0x49, 0x49, 0x31), "A": (0x7E, 0x11, 0x11, 0x11, 0x7E), "N": (0x7F, 0x04, 0x08, 0x10, 0x7F),
        "D": (0x7F, 0x41, 0x41, 0x22, 0x1C), "W": (0x3F, 0x40, 0x38, 0x40, 0x3F), "I": (0x41, 0x7F, 0x41),
        "R": (0x7F, 0x09, 0x19, 0x29, 0x46), "E": (0x7F, 0x49, 0x49, 0x49, 0x41)}


def db(values):
    values = [v & 255 for v in values]
    return "\n".join("        DB " + ", ".join(str(v) for v in values[i:i + 16]) for i in range(0, len(values), 16))


def status():
    columns = []
    for ch in "SANDWIRED":
        columns += list(FONT[ch]) + [0]
    columns = [0] * ((64 - len(columns) + 1) // 2) + columns
    columns += [0] * (64 - len(columns))
    flip = lambda v: sum((v >> i & 1) << (6 - i) for i in range(7))
    return [flip(v) << 1 for v in columns]      # bit 0 is the lowest row of the bar


SINE = [round(ONE * math.sin(2 * math.pi * i / 256)) for i in range(256)]
SQUARES = [[int(ch) if ch != "." else 0 for ch in row] for row in reversed(MAP)]


def walk():
    """The keys of the round, as (keys, for how many pictures): MOVE of maze.asm played ahead."""
    x, y = (v * 256 + 128 for v in START)
    angle, keys = 0, []

    def press(k):
        nonlocal x, y, angle
        angle = (angle + (8 if k & A else 0) - (8 if k & D else 0)) & 255
        if k & W:
            nx, ny = x + SINE[(angle + 64) & 255], y + SINE[angle]
            assert not SQUARES[y >> 8][nx >> 8] and not SQUARES[ny >> 8][nx >> 8], ("into a wall", x / 256, y / 256)
            x, y = nx, ny
        if keys and keys[-1][0] == k:
            keys[-1][1] += 1
        else:
            keys.append([k, 1])

    def turn(towards):
        return int(((towards - angle + 128) % 256 - 128) / 8)    # in steps of one picture, > 0 is left

    for goal in ROUND:
        if goal == "F":
            press(F)
            press(0)
            continue
        gx, gy = (v * 256 + 128 for v in goal)
        while math.hypot(gx - x, gy - y) > 80:
            t = turn(math.atan2(gy - y, gx - x) * 128 / math.pi)
            press((A if t > 0 else D if t < 0 else 0) | (W if abs(t) < 3 else 0))
    while angle:
        press(A if turn(0) > 0 else D)
    return keys


def tables():
    inv = [min(55000, round(256 * 2 * ONE / (i + 0.5))) for i in range(256)]
    flat = [min(55000, round(256 * 2 * ONE * 8 / (i + 0.5))) for i in range(256)]
    height = lambda dist: max(1, min(HALF, round(25.6 / dist)))
    near = [height((i + 0.5) / 64) for i in range(256)]
    far = [height((i + 0.5) / 16) for i in range(256)]
    return "\n".join([
        "        ALIGN 256",
        "SINE:   ; 106 * sine, 256 to the turn", db(SINE),
        "INVLO:  ; 256 * 212 / n: from one line of the map to the next, low bytes", db(v & 255 for v in inv),
        "INVHI:  ; and high bytes", db(v >> 8 for v in inv),
        "FLATLO: ; 256 * 212 / (n / 8), for flat rays", db(v & 255 for v in flat),
        "FLATHI:", db(v >> 8 for v in flat),
        "NEAR:   ; half the height of a wall n / 64 squares away", db(near),
        "DISTANT: ; and n / 16 squares away", db(far),
        "MAP:    ; 16 rows of 16 squares, the southern row first: 0 is free, else a wall", db(v for row in SQUARES for v in row)])


def source():
    with open(os.path.join(HERE, "programs", "maze.asm")) as f:
        text = f.read()
    outs = "\n".join(["        OUT (PIXEL), A"] * VIEW)
    steps = "\n".join(f"        DB {n}, {k}" for k, n in walk())
    for mark, block in ((";@OUTS", outs), (";@WALK", steps), (";@STATUS", db(status())), (";@TABLES", tables())):
        assert mark in text
        text = text.replace(mark, block)
    return text


if __name__ == "__main__":
    import sys
    data, listing = z80asm.assemble(source())
    with open(sys.argv[1], "wb") as f:
        f.write(bytes(data))
    print(len(data), "bytes")
