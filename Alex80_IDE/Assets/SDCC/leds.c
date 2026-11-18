#include <stdio.h>

__sfr __at (0x00) alex80_led_port;

int putchar(int value)
{
    unsigned char output = (unsigned char)value;
    alex80_led_port = output;
    return output;
}
