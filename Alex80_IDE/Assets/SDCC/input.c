#include "alex80_stdio.h"
#include <ctype.h>
#include <limits.h>
#include <stdarg.h>
#include <stdlib.h>
#include <string.h>

static int (*input_reader)(void);

void alex80_set_input(int (*read_byte)(void))
{
    input_reader = read_byte;
}

static int scan(const char *text, const char *format, va_list arguments)
{
    int assigned = 0;
    while (*format) {
        char specifier = *format++;
        if (isspace((unsigned char)specifier)) {
            while (isspace((unsigned char)*text))
                ++text;
            continue;
        }
        if (specifier != '%' || *format == '%') {
            if (*text != specifier)
                break;
            if (specifier == '%')
                ++format;
            ++text;
            continue;
        }

        unsigned char width = 0;
        while (isdigit((unsigned char)*format)) {
            if (width > 7)
                return assigned;
            width = width * 10 + (*format++ - '0');
        }
        specifier = *format++;
        if (specifier != 'c') {
            while (isspace((unsigned char)*text))
                ++text;
        }
        if (!*text)
            return assigned ? assigned : EOF;

        if (specifier == 's' || specifier == 'c') {
            if (specifier == 's' && width == 0)
                return assigned;
            if (width == 0)
                width = 1;
            unsigned char count = 0;
            while (count < width && text[count] &&
                   (specifier == 'c' || !isspace((unsigned char)text[count])))
                ++count;
            if (specifier == 'c' && count != width)
                return assigned;
            char *destination = va_arg(arguments, char *);
            memcpy(destination, text, count);
            if (specifier == 's')
                destination[count] = '\0';
            text += count;
        } else if (width == 0 && specifier == 'd') {
            char *end;
            long value = strtol(text, &end, 10);
            if (end == text || value < INT_MIN || value > INT_MAX)
                return assigned;
            *va_arg(arguments, int *) = (int)value;
            text = end;
        } else if (width == 0 && (specifier == 'u' || specifier == 'x')) {
            char *end;
            if (*text == '-')
                return assigned;
            unsigned long value = strtoul(text, &end, specifier == 'u' ? 10 : 16);
            if (end == text || value > UINT_MAX)
                return assigned;
            *va_arg(arguments, unsigned int *) = (unsigned int)value;
            text = end;
        } else {
            return assigned;
        }
        ++assigned;
    }
    return assigned;
}

int sscanf(const char *text, const char *format, ...)
{
    va_list arguments;
    va_start(arguments, format);
    int assigned = scan(text, format, arguments);
    va_end(arguments);
    return assigned;
}

int scanf(const char *format, ...)
{
    if (!input_reader)
        return EOF;

    char line[80];
    unsigned char length = 0;
    unsigned char overflow = 0;
    int byte;
    while ((byte = input_reader()) != EOF && byte != '\n') {
        if (length == sizeof(line) - 1)
            overflow = 1;
        else
            line[length++] = (char)byte;
    }
    if (overflow || (byte == EOF && !length))
        return EOF;
    line[length] = '\0';

    va_list arguments;
    va_start(arguments, format);
    int assigned = scan(line, format, arguments);
    va_end(arguments);
    return assigned;
}
