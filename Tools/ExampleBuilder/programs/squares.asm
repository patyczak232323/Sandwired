; Moving squares: the colour of each dot is made from X exclusive-or Y plus the time.
; A mix of what programs do: calls and the stack, tables, 16-bit sums, IX, block moves.
; It also serves as the benchmark: it never waits for anything.
;
; Memory: 0000-0FFF this ROM, 8000-80FF RAM (the stack at its end).
; Ports:  IN 0 keys; OUT 0 X, OUT 1 Y, OUT 2 a dot (then Y goes up), OUT 3 show (1), clear (2)

VARS    EQU 0x8000
TIME    EQU 0
SUM     EQU 1             ; 16 bits: the sum of all the colours of the picture
PALETTE EQU 0x8010        ; 16 colours, copied from the ROM and turned a little each time

        LD SP, 0x8100
        LD A, 2
        OUT (3), A
        LD IX, VARS
        LD (IX+TIME), 0
        LD HL, COLOURS
        LD DE, PALETTE
        LD BC, 16
        LDIR

PICTURE:
        LD HL, 0
        LD (VARS+SUM), HL
        LD D, 0           ; D = X
COLUMN: LD A, D
        OUT (0), A
        XOR A
        OUT (1), A
        LD E, A           ; E = Y
DOTS:   CALL DOT
        OUT (2), A
        CALL COUNT
        INC E
        BIT 6, E
        JR Z, DOTS
        LD A, 1           ; show what there is after each column
        OUT (3), A
        INC D
        BIT 6, D
        JR Z, COLUMN
        INC (IX+TIME)

; every eighth picture the palette moves on by one colour
        LD A, (IX+TIME)
        AND 7
        JR NZ, PICTURE
        LD A, (PALETTE)
        PUSH AF
        LD HL, PALETTE+1
        LD DE, PALETTE
        LD BC, 15
        LDIR
        POP AF
        LD (DE), A
        JR PICTURE

; A = colour of the dot D, E
DOT:    LD A, D
        XOR E
        ADD A, (IX+TIME)
        RRCA
        RRCA
        AND 15
        ADD A, LOW(PALETTE)
        LD L, A
        LD H, HIGH(PALETTE)
        LD A, (HL)
        RET

; SUM = SUM + A. Changes A, BC, HL.
COUNT:  LD C, A
        LD B, 0
        LD HL, (VARS+SUM)
        ADD HL, BC
        LD (VARS+SUM), HL
        RET

COLOURS: DB 0x01, 0x02, 0x03, 0x07, 0x0B, 0x0F, 0x0E, 0x0D, 0x0C, 0x1C, 0x2C, 0x3C, 0x38, 0x34, 0x30, 0x20
