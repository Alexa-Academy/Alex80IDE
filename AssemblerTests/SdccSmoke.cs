using Alex80_IDE.Services;

internal static class SdccSmoke
{
    public static async Task<int> RunAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Progetto con spazi");
        var source = new BuildSource("main.c", Path.Combine(folder, "main.c"), """
            #include <stdio.h>
            #include "values.h"
            #include "alex80_stdio.h"
            extern void pulse(void);
            static const char *input = "165\n";
            static int read_byte(void) {
                return *input ? *input++ : EOF;
            }
            int main(void) {
                unsigned int value;
                if (sscanf("A5", "%x", &value) != 1 || value != EXPECTED)
                    return 1;
                alex80_set_input(read_byte);
                if (scanf("%u", &value) != 1 || value != EXPECTED)
                    return 2;
                __asm
                    nop
                __endasm;
                pulse();
                printf("%c", (int)value);
                return 0;
            }
            """);
        var header = new BuildSource("values.h", Path.Combine(folder, "values.h"), "#define EXPECTED 0xA5");
        var assembly = new BuildSource("pulse.s", Path.Combine(folder, "pulse.s"), """
            .area _CODE
            .globl _pulse
            _pulse::
                ret
            """);
        var result = await SdccBuilder.BuildAsync(new BuildRequest { Sources = new[] { source, header, assembly } });
        if (!result.Result.Success)
        {
            Console.Error.WriteLine(string.Join(Environment.NewLine, result.Result.Messages));
            return 1;
        }

        var generated = result.SourceListings[source];
        var printfLine = Array.FindIndex(source.Text.Split('\n'), line => line.Contains("printf(")) + 1;
        if (result.Result.FirstAddress != 0 || result.Result.Bytes[0] != 0xF3 ||
            !generated.Any(line => line.Value.Contains("nop", StringComparison.OrdinalIgnoreCase)) ||
            !generated.TryGetValue(printfLine, out var printf) || !printf.Contains("_printf", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Immagine o associazione sorgente/listato SDCC inattesa.");
            return 1;
        }

        var driver = new BuildSource("io_port.c", Path.Combine(folder, "io_port.c"),
            SdccBuilder.ReadRuntime("io_port.c").Replace("0x10", "0x19", StringComparison.Ordinal));
        var custom = await SdccBuilder.BuildAsync(new BuildRequest
        {
            Sources = new[] { source, header, assembly, driver }
        });
        if (!custom.Result.Success || custom.Result.Bytes.AsSpan().IndexOf(new byte[] { 0xD3, 0x19 }) < 0 ||
            custom.Result.Bytes.AsSpan().IndexOf(new byte[] { 0xD3, 0x00 }) >= 0)
        {
            Console.Error.WriteLine("Il driver I/O del progetto deve sostituire quello dei LED.");
            Console.Error.WriteLine(string.Join(Environment.NewLine, custom.Result.Messages));
            return 1;
        }

        var error = await SdccBuilder.BuildAsync(new BuildRequest
        {
            Sources = new[] { source with { Text = "int main(void) { invalid token; }" } }
        });
        if (error.Result.Success || !error.Result.Messages.Any(message => !message.IsWarning && message.LineNumber == 1))
        {
            Console.Error.WriteLine("Il sorgente C non valido deve produrre un errore.");
            return 1;
        }
        Console.WriteLine($"OK SDCC Z80 ({result.Result.Bytes.Length} byte)");
        if (Environment.GetEnvironmentVariable("ALEX80_SDCC_TEST_IMAGE") is { Length: > 0 } path)
        {
            File.WriteAllBytes(path, result.Result.Bytes);
            File.WriteAllBytes(path + ".custom", custom.Result.Bytes);
        }
        return 0;
    }
}
