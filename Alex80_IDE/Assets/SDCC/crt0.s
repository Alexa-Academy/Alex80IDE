; Entry point for ALEX80µ programs loaded into SRAM at 0000h.
    .module alex80_crt0
    .globl _main

    .area _HEADER (ABS)
    .org 0
    di
    ld sp,#0x0000

    ; Zero uninitialized globals every time the board resets.
    ld bc,#l__DATA
    ld hl,#s__DATA
clear_data:
    ld a,b
    or a,c
    jr z,copy_initializers
    ld (hl),#0
    inc hl
    dec bc
    jr clear_data

copy_initializers:
    ld bc,#l__INITIALIZER
    ld a,b
    or a,c
    jr z,start
    ld hl,#s__INITIALIZER
    ld de,#s__INITIALIZED
    ldir

start:
    call _main
finished:
    halt
    jr finished

    .area _HOME
    .area _CODE
    .area _INITIALIZER
    .area _GSINIT
    .area _GSFINAL
    .area _DATA
    .area _INITIALIZED
    .area _BSEG
    .area _BSS
    .area _HEAP
