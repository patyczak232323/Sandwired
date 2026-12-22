"""The example projects: which chips each one has, in the order they build on
each other."""

import os

import c8
import parts
import rw
import z80_computer

HERE = os.path.dirname(os.path.abspath(__file__))


def basics():
    p = rw.Project("Basics", steps_per_second=4, startup="BASICS")
    for f in [parts.not_gate, parts.and_gate, parts.or_gate, parts.xor_gate, parts.mux,
              parts.half_adder, parts.full_adder, parts.adder4,
              parts.sr_latch, parts.d_latch, parts.d_flip_flop,
              parts.counter_bit, parts.counter4, lambda p: parts.counter_mod(p, "DECADE COUNTER", 9),
              parts.or4, parts.and3, parts.seven_seg_decoder, parts.basics_demo]:
        p.add(f(p))
    p.collections = [
        ("GATES", ["NOT", "AND", "OR", "XOR", "MUX", "AND 3", "OR 4"]),
        ("ADDING", ["HALF ADDER", "FULL ADDER", "ADDER 4"]),
        ("FLIP-FLOPS", ["SR LATCH", "D LATCH", "D FLIP-FLOP"]),
        ("COUNTING", ["COUNTER BIT", "COUNTER 4", "DECADE COUNTER", "7-SEG DECODER"]),
    ]
    return p


def clock():
    # 2 steps per second: the clock ticks once a second.
    p = rw.Project("Clock", steps_per_second=2, startup="DIGITAL CLOCK")
    for f in [parts.not_gate, parts.and_gate, parts.or_gate, parts.xor_gate, parts.d_latch, parts.d_flip_flop,
              parts.counter_bit, parts.counter4,
              lambda p: parts.counter_mod(p, "DECADE COUNTER", 9), lambda p: parts.counter_mod(p, "MOD 6 COUNTER", 5),
              parts.or4, parts.and3, parts.seven_seg_decoder, parts.digit, parts.counter60, parts.counter24,
              parts.digital_clock]:
        p.add(f(p))
    p.collections = [
        ("GATES", ["NOT", "AND", "OR", "XOR", "AND 3", "OR 4"]),
        ("FLIP-FLOPS", ["D LATCH", "D FLIP-FLOP"]),
        ("COUNTING", ["COUNTER BIT", "COUNTER 4", "DECADE COUNTER", "MOD 6 COUNTER", "COUNTER 60", "COUNTER 24"]),
        ("DIGITS", ["7-SEG DECODER", "DIGIT"]),
    ]
    return p


def snake_source():
    with open(os.path.join(HERE, "programs", "snake.asm")) as f:
        return f.read()


def computer():
    words = c8.assemble(snake_source())
    p = rw.Project("Computer", steps_per_second=4000, startup="COMPUTER")
    for f in [parts.not_gate, parts.and_gate, parts.or_gate, parts.xor_gate, parts.mux, parts.and3, parts.or4,
              parts.half_adder, parts.full_adder, parts.adder4, parts.d_latch, parts.d_flip_flop, parts.bit,
              lambda p: parts.bitwise8(p, "AND 8", "AND"), lambda p: parts.bitwise8(p, "OR 8", "OR"),
              lambda p: parts.bitwise8(p, "XOR 8", "XOR"),
              parts.mux8, parts.register8, parts.adder8, parts.inc8, parts.is_zero,
              parts.decoder2, parts.decoder3, parts.decoder4, parts.select4, parts.select8, parts.ram8, parts.ram64,
              parts.alu, parts.program_counter, parts.control_unit, parts.cpu,
              parts.random8, parts.seven_seg_decoder, parts.digit, parts.screen, parts.score,
              lambda p: parts.computer(p, words)]:
        p.add(f(p))
    p.collections = [
        ("GATES", ["NOT", "AND", "OR", "XOR", "MUX", "AND 3", "OR 4"]),
        ("8 BITS", ["AND 8", "OR 8", "XOR 8", "MUX 8", "SELECT 4", "SELECT 8"]),
        ("ARITHMETIC", ["HALF ADDER", "FULL ADDER", "ADDER 4", "ADDER 8", "INC 8", "IS ZERO", "ALU"]),
        ("REGISTERS", ["D LATCH", "D FLIP-FLOP", "BIT", "REGISTER 8", "RAM 8", "RAM 64"]),
        ("CPU", ["DECODER 2", "DECODER 3", "DECODER 4", "CONTROL UNIT", "PROGRAM COUNTER", "CPU"]),
        ("DEVICES", ["RANDOM", "7-SEG DECODER", "DIGIT", "SCREEN", "SCORE"]),
    ]
    p.programs = {"snake.txt": c8.listing(snake_source())}
    return p


ALL = [basics, clock, computer, z80_computer.project]
