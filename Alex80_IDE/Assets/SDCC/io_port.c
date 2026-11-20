#include <stdio.h>

/* Set this address to your device's output port. */
#define DEVICE_PORT 0x10
__sfr __at (DEVICE_PORT) device_output;

int putchar(int value) {
    unsigned char byte = (unsigned char)value;

    /* Add device-specific operations here, including inline assembler if needed. */
    device_output = byte;
    return byte;
}
