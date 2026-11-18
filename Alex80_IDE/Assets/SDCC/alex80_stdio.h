#ifndef ALEX80_STDIO_H
#define ALEX80_STDIO_H

#include <stdio.h>

/* The reader returns an unsigned byte or EOF. NULL detaches the reader. */
void alex80_set_input(int (*read_byte)(void));

/* Line input, up to 79 characters. Formats: %d, %u, %x, %c, %Ns and %%. */
int scanf(const char *format, ...);
int sscanf(const char *text, const char *format, ...);

#endif
