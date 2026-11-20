#include <stdio.h>

/* ALEX80µ latches the byte from any Z80 OUT on its eight LEDs. */
__sfr __at (0x00) alex80_led_port;

/* SDCC printf calls putchar once for every formatted character. */
int putchar(int value) {
    unsigned char output = (unsigned char)value;
    alex80_led_port = output; /* SDCC generates OUT for an __sfr write. */
    return output;
}
