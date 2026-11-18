#include <stdio.h>

unsigned char pattern = 0x5A;
unsigned char mask;

int main(void)
{
    mask ^= 0xFF;
    pattern ^= mask;
    __asm
        nop
    __endasm;
    printf("%c", (int)pattern);
    return 0;
}
