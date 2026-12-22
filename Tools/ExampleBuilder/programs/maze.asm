; A walk through a maze, seen from the inside: the walls are drawn column by column, each
; from one ray that is followed through the map until it hits something.
;
; Keys: W and S walk, A and D turn, F fires. Until a key is pressed the program walks
; a round on its own.
;
; Memory: 0000-0FFF this ROM, 8000-80FF RAM (the stack at its end).
; Ports:  IN 0   keys: bit 0 W, 1 A, 2 S, 3 D, 4 F
;         OUT 0  X of the pen          OUT 1  Y of the pen (0 is the bottom row)
;         OUT 2  a pixel in colour rrggbb at the pen, then the pen goes up one row
;         OUT 3  bit 0: show the picture, bit 1: clear it

KEYS    EQU 0
PENX    EQU 0
PENY    EQU 1
PIXEL   EQU 2
SCREEN  EQU 3

HUD     EQU 10            ; rows of the status bar at the bottom
VIEW    EQU 54            ; rows of the view above it
HALF    EQU VIEW/2

SKY     EQU 0x01
FLOOR   EQU 0x15
BAR     EQU 0x05

POSX    EQU 0x8000        ; where we stand: low byte 1/256 of a square, high byte the square
POSY    EQU 0x8002
ANGLE   EQU 0x8004        ; 256 to a full turn
MANUAL  EQU 0x8005        ; 1 after a key was pressed
ROUTE   EQU 0x8006        ; next step of the walk
ROUTEN  EQU 0x8008        ; how many more frames of this step
RAYX    EQU 0x8009        ; direction of the ray of this column, and how it changes
RAYY    EQU 0x800B
STEPX   EQU 0x800D
STEPY   EQU 0x800F
COLUMN  EQU 0x8011
FIRE    EQU 0x8012
COLOUR  EQU 0x8013
WANT    EQU 0x8014
OLDH    EQU 0x8040        ; for each column: half the height of the wall that is drawn there
OLDC    EQU 0x8080        ; and its colour
STACK   EQU 0x8100

        LD SP, STACK
        JP START

; ---- The interrupt and NMI entries do nothing ----
        ALIGN 0x38
        EI
        RETI
        ALIGN 0x66
        RETN

; ---- Start ----
START:  LD A, 2           ; clear the picture
        OUT (SCREEN), A
        LD HL, 0x8000
        LD B, 0
CLEAR:  LD (HL), 0
        INC L
        DJNZ CLEAR
        CALL HOME
        LD HL, WALK-2     ; the next step is the first
        LD (ROUTE), HL

; every column starts as sky above floor: a wall of height 0
        LD D, 0           ; column
COLS:   LD A, D
        OUT (PENX), A
        CALL GUNTOP       ; A = first row of the column that belongs to the view
        LD E, A
        LD A, D           ; the status bar
        LD HL, STATUS
        ADD A, L
        LD L, A
        XOR A
        OUT (PENY), A
        LD B, HUD
        LD C, (HL)
BARS:   LD A, BAR
        SRL C
        JR NC, DARK
        LD A, 0x34
DARK:   OUT (PIXEL), A
        DJNZ BARS
        LD A, E           ; the gun
        SUB HUD
        JR Z, NOGUN
        LD B, A
        LD A, 0x2A
GUN:    OUT (PIXEL), A
        DJNZ GUN
NOGUN:  LD A, HUD+HALF
        SUB E
        LD B, A
        LD A, FLOOR
FLOORS: OUT (PIXEL), A
        DJNZ FLOORS
        LD B, HALF
        LD A, SKY
SKIES:  OUT (PIXEL), A
        DJNZ SKIES
        LD A, 1
        OUT (SCREEN), A
        INC D
        BIT 6, D
        JR Z, COLS

; ---- One picture after another ----
FRAME:  CALL MOVE
        CALL VIEWALL
        CALL FLASH
        LD A, 1
        OUT (SCREEN), A
        JR FRAME

; ---- Keys and walking ----
MOVE:   IN A, (KEYS)
        AND 0x1F
        LD B, A
        JR Z, NOKEY
        LD A, 1
        LD (MANUAL), A
NOKEY:  LD A, (MANUAL)
        OR A
        JR NZ, KEYED
        LD HL, ROUTEN     ; on its own: the keys come from the WALK table
        LD A, (HL)
        OR A
        JR NZ, SAME
        LD DE, (ROUTE)    ; next step
        INC DE
        INC DE
        LD A, (DE)
        OR A
        JR NZ, MORE
        CALL HOME         ; all round: again from exactly where it began
        LD DE, WALK
        LD A, (DE)
MORE:   LD (ROUTE), DE
SAME:   DEC A
        LD (HL), A
        LD HL, (ROUTE)
        INC HL
        LD B, (HL)

KEYED:  LD A, B           ; B = keys
        AND 0x10
        LD (FIRE), A
        LD A, (ANGLE)
        BIT 1, B
        JR Z, NOLEFT
        ADD A, 8
NOLEFT: BIT 3, B
        JR Z, NORITE
        SUB 8
NORITE: LD (ANGLE), A
        LD L, A
        LD H, HIGH(SINE)
        LD E, (HL)        ; E = sine
        ADD A, 64
        LD L, A
        LD D, (HL)        ; D = cosine, both 106 for 1
        BIT 0, B
        JR NZ, WALKIT
        BIT 2, B
        RET Z
        XOR A             ; backwards
        SUB D
        LD D, A
        XOR A
        SUB E
        LD E, A
WALKIT: LD HL, (POSX)     ; first along x, if there is no wall, and then along y
        LD A, D
        CALL AHEAD
        LD A, (POSY+1)
        CALL WALL
        JR NZ, NOTX
        LD (POSX), HL
NOTX:   LD HL, (POSY)
        LD A, E
        CALL AHEAD
        LD A, (POSX+1)
        LD C, A           ; the map wants x in L and y in A
        LD A, H
        PUSH HL
        LD H, C
        CALL WALL
        POP HL
        RET NZ
        LD (POSY), HL
        RET

; To the middle of square 1, 1. Changes DE.
HOME:   LD DE, 0x0180
        LD (POSX), DE
        LD (POSY), DE
        RET

; HL = HL + A (signed): a step of up to 0.4 squares
AHEAD:  LD C, A
        RLA
        SBC A, A
        LD B, A
        ADD HL, BC
        RET

; Is square x = H, y = A a wall? NZ if so. Changes A, BC.
WALL:   ADD A, A
        ADD A, A
        ADD A, A
        ADD A, A
        ADD A, H
        LD C, A
        LD B, HIGH(MAP)
        LD A, (BC)
        OR A
        RET

; ---- The view ----
; The ray of column c has the direction (cos, sin) + (sin, -cos) * (c - 32) / 51: that is
; 64 degrees from edge to edge, and lengths come out straight, without a fish eye.
VIEWALL:
        LD A, (ANGLE)
        LD L, A
        LD H, HIGH(SINE)
        LD E, (HL)        ; sine
        ADD A, 64
        LD L, A
        LD D, (HL)        ; cosine
        PUSH DE
        LD A, E
        CALL TIMES5       ; HL = 5 sin: how x changes from column to column
        LD (STEPX), HL
        CALL TIMES32      ; HL = 32 * 5 sin
        POP DE
        PUSH DE
        LD B, D           ; BC = 256 cos
        LD C, 0
        EX DE, HL
        LD H, B
        LD L, C
        OR A
        SBC HL, DE
        LD (RAYX), HL
        POP DE
        PUSH DE
        XOR A
        SUB D
        CALL TIMES5       ; -5 cos
        LD (STEPY), HL
        CALL TIMES32
        POP DE
        LD D, E           ; 256 sin
        LD E, 0
        EX DE, HL
        OR A
        SBC HL, DE
        LD (RAYY), HL
        XOR A
        LD (COLUMN), A

; One column. First how far the ray goes from one line of the map to the next: along x
; that is 1 / |RAYX| and along y 1 / |RAYY|, in 1/256 of a square.
NEXTCOL:
        LD HL, (RAYY)
        LD DE, (STEPY)
        LD B, H           ; B = the sign of the ray along y
        ADD HL, DE
        LD (RAYY), HL
        OR A
        SBC HL, DE
        CALL INVERT
        LD IXH, D         ; IX = from line to line along y
        LD IXL, E
        LD A, (POSY)
        LD C, 16          ; next row of the map
        BIT 7, B
        JR Z, UPWARDS
        LD C, 0F0h
        CPL
UPWARDS:
        CPL               ; A = how much of the square is left
        CALL PART         ; HL = way to the first line
        PUSH HL
        LD A, C
        EXX
        LD D, A           ; D' = step in the map along y
        EXX

        LD HL, (RAYX)
        LD DE, (STEPX)
        LD B, H
        ADD HL, DE
        LD (RAYX), HL
        OR A
        SBC HL, DE
        CALL INVERT
        LD A, (POSX)
        LD C, 1
        BIT 7, B
        JR Z, RIGHTWARDS
        LD C, 0FFh
        CPL
RIGHTWARDS:
        CPL
        PUSH DE
        CALL PART
        LD A, C
        EXX
        LD C, A           ; C' = step in the map along x
        LD A, (POSY+1)
        ADD A, A
        ADD A, A
        ADD A, A
        ADD A, A
        LD HL, POSX+1
        ADD A, (HL)
        LD L, A
        LD H, HIGH(MAP)   ; HL' = where we are in the map
        EXX
        POP BC            ; BC = from line to line along x
        POP DE            ; HL = way to the next line along x, DE = along y

; From square to square: always over the line that is nearer.
RAY:    LD A, L
        CP E
        LD A, H
        SBC A, D
        JR NC, RAYUP
        EXX
        LD A, L
        ADD A, C
        LD L, A
        LD A, (HL)
        EXX
        OR A
        JR NZ, HITX
        ADD HL, BC
        JR RAY
RAYUP:  EXX
        LD A, L
        ADD A, D
        LD L, A
        LD A, (HL)
        EXX
        OR A
        JR NZ, HITY
        LD A, E
        ADD A, IXL
        LD E, A
        LD A, D
        ADC A, IXH
        LD D, A
        JR RAY

HITY:   EX DE, HL         ; HL = how far away the wall is
        ADD A, 8          ; walls along y are darker
HITX:   LD B, A           ; B = which wall
        LD A, H           ; far or near?
        CP 4
        JR NC, FAR
        ADD HL, HL        ; less than 4 squares: in steps of 1/64
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        LD L, H
        LD H, HIGH(NEAR)
        LD D, (HL)        ; D = half the height
        JR SHADE
FAR:    ADD HL, HL        ; else 1/16
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        LD L, H
        LD H, HIGH(DISTANT)
        LD D, (HL)
        LD A, B
        ADD A, 16         ; and darker
        LD B, A
SHADE:  LD A, LOW(PAINT)
        ADD A, B
        LD L, A
        LD H, HIGH(PAINT)
        LD E, (HL)        ; E = the colour

; Draw the column, but only the rows that change.
        LD A, (COLUMN)
        OUT (PENX), A
        ADD A, LOW(OLDH)
        LD L, A
        LD H, HIGH(OLDH)
        LD C, (HL)        ; C = the old height
        LD (HL), D
        ADD A, LOW(OLDC-OLDH)
        LD L, A
        LD A, (HL)
        LD (HL), E
        CP E
        JR Z, SAMECOL
        CALL REPAINT
        JR DRAWN
SAMECOL:
        LD A, C
        CP D
        JR Z, DRAWN
        JR C, GROWS

        SUB D             ; lower than before: floor and sky appear
        LD B, A           ; B = how many rows
        LD A, HUD+HALF
        SUB C
        CALL FLOORUP
        LD A, HUD+HALF
        ADD A, D
        OUT (PENY), A
        LD A, B
        LD C, SKY
        CALL FILL
        JR DRAWN

GROWS:  LD A, D           ; higher: more wall at both ends
        SUB C
        LD B, A
        LD A, HUD+HALF
        SUB D
        PUSH BC
        LD C, E
        CALL CLIPPED
        POP BC
        LD A, HUD+HALF
        ADD A, C
        OUT (PENY), A
        LD A, B
        LD C, E
        CALL FILL

DRAWN:  LD A, 1           ; show what there is after each column
        OUT (SCREEN), A
        LD HL, COLUMN
        INC (HL)
        BIT 6, (HL)
        JP Z, NEXTCOL
        RET

; The whole wall in a new colour, and the floor and sky the old one leaves.
REPAINT:
        LD A, C
        SUB D
        JR C, TALLER
        JR Z, TALLER
        LD B, A
        PUSH BC
        LD A, HUD+HALF
        SUB C
        CALL FLOORUP
        LD A, HUD+HALF
        ADD A, D
        OUT (PENY), A
        LD A, B
        LD C, SKY
        CALL FILL
        POP BC
TALLER: LD A, D
        ADD A, A
        RET Z
        LD B, A
        LD A, HUD+HALF
        SUB D
        LD C, E
        JR CLIPPED

; B rows of floor from row A up.
FLOORUP:
        LD C, FLOOR
; B rows of colour C from row A up, but not where the gun is. Keeps B, D, E.
CLIPPED:
        LD L, A
        PUSH DE
        LD A, (COLUMN)
        LD D, A
        LD H, L
        CALL GUNTOP       ; A = first free row
        POP DE
        CP H
        JR C, ALLFREE
        JR Z, ALLFREE
        LD L, A           ; some of it is behind the gun
        SUB H
        LD H, A
        LD A, B
        SUB H
        RET C
        RET Z
        LD H, A
        LD A, L
        OUT (PENY), A
        LD A, H
        JR FILL
ALLFREE:
        LD A, H
        OUT (PENY), A
        LD A, B
; A rows of colour C from the pen up: jumps into a long row of OUTs. Keeps B, D, E.
FILL:   ADD A, A
        NEG
        ADD A, LOW(OUTS)+2*VIEW
        LD L, A
        LD H, HIGH(OUTS)
        LD A, C
        JP (HL)

; A = the first row above the status bar and the gun in column D. Changes L.
GUNTOP: LD A, D
        SUB 28
        CP 8
        LD A, HUD
        RET NC
        LD A, D
        ADD A, LOW(GUNS)-28
        LD L, A
        PUSH HL
        LD H, HIGH(GUNS)
        LD A, (HL)
        POP HL
        RET

; ---- The shot: the end of the gun lights up ----
FLASH:  LD A, 31
        CALL GLOW
        LD A, 32
GLOW:   OUT (PENX), A
        LD A, HUD+9
        OUT (PENY), A
        LD A, (FIRE)
        OR A
        LD A, 0x3F
        JR Z, COLD
        LD A, 0x3C
COLD:   OUT (PIXEL), A
        OUT (PIXEL), A
        OUT (PIXEL), A
        RET

; ---- Arithmetic ----
; DE = way from line to line for a ray that goes HL/32768 along the axis. Changes A, HL.
INVERT: LD A, H
        OR A
        JP P, FORWARD
        XOR A
        SUB L
        LD L, A
        LD A, 0
        SBC A, H
        LD H, A
FORWARD:
        LD A, H
        CP 16             ; flat rays need more digits: they have a table of their own
        LD A, HIGH(INVLO)
        JR NC, STEEP
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        LD A, HIGH(FLATLO)
STEEP:  ADD HL, HL        ; H = 0..255
        LD L, H
        LD H, A
        LD E, (HL)
        INC H
        LD D, (HL)
        RET

; HL = DE * A / 256. Changes A.
PART:   LD HL, 0
        RRA
        JR NC, P0
        ADD HL, DE
P0:     RR H
        RR L
        RRA
        JR NC, P1
        ADD HL, DE
P1:     RR H
        RR L
        RRA
        JR NC, P2
        ADD HL, DE
P2:     RR H
        RR L
        RRA
        JR NC, P3
        ADD HL, DE
P3:     RR H
        RR L
        RRA
        JR NC, P4
        ADD HL, DE
P4:     RR H
        RR L
        RRA
        JR NC, P5
        ADD HL, DE
P5:     RR H
        RR L
        RRA
        JR NC, P6
        ADD HL, DE
P6:     RR H
        RR L
        RRA
        JR NC, P7
        ADD HL, DE
P7:     RR H
        RR L
        RET

; HL = 5 * A (signed)
TIMES5: LD L, A
        RLA
        SBC A, A
        LD H, A
        LD D, H
        LD E, L
        ADD HL, HL
        ADD HL, HL
        ADD HL, DE
        RET
TIMES32:
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        ADD HL, HL
        RET

; ---- Tables ----
; the walk: for how many pictures which keys
WALK:
;@WALK
        DB 0, 0
GUNS:   DB 14, 16, 19, 22, 22, 19, 16, 14

; the status bar, column by column, bit 0 is the lowest row
        ALIGN 64
STATUS:
;@STATUS

; colours: walls 1-7 seen along x, then along y, then both again from far away
        ALIGN 32
PAINT:  DB 0, 0x30, 0x38, 0x0C, 0x0F, 0x33, 0x3F, 0x25
        DB 0, 0x20, 0x24, 0x08, 0x0A, 0x22, 0x2A, 0x14
        DB 0, 0x20, 0x24, 0x08, 0x0A, 0x22, 0x2A, 0x14
        DB 0, 0x10, 0x14, 0x04, 0x05, 0x11, 0x15, 0x10

        ALIGN 256
OUTS:
;@OUTS
        RET

;@TABLES
