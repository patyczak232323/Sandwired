; K2K demo. IN PORT = 0: Fibonacci numbers on OUT PORT (0 1 1 2 ... 233, again).
; IN PORT <> 0: OUT PORT shows IN PORT.
.equ A0 0x800
.equ B0 0x801
.equ T0 0x802
start:  LDI 0
        STA A0
        LDI 1
        STA B0
loop:   IN
        CMPI 0
        JZ fib
        OUT
        JMP loop
fib:    CALL show
        LDA A0
        ADD B0
        JC last
        STA T0
        LDA B0
        STA A0
        LDA T0
        STA B0
        JMP loop
last:   LDA B0
        OUT
        JMP start
show:   LDA A0
        OUT
        RET
