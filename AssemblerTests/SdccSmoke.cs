using Alex80_IDE.Models;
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
        if (!result.Result.Success || !result.UsesLedOutput)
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

        var inlineInstructions = generated.Values.SelectMany(text => text.Split('\n'));
        if (!inlineInstructions.All(row => System.Text.RegularExpressions.Regex.IsMatch(row, @"^[0-9A-Fa-f]{4} ")) ||
            !result.Result.Listing.Contains("    0100 ", StringComparison.Ordinal) ||
            result.Result.Listing.Contains("    00000100 ", StringComparison.Ordinal))
            throw new InvalidOperationException("Il listato SDCC Z80 deve mostrare indirizzi a quattro cifre.");

        var driver = new BuildSource("io_port.c", Path.Combine(folder, "io_port.c"),
            SdccBuilder.ReadRuntime("io_port.c").Replace("0x10", "0x19", StringComparison.Ordinal));
        var custom = await SdccBuilder.BuildAsync(new BuildRequest
        {
            Sources = new[] { source, header, assembly, driver }
        });
        if (!custom.Result.Success || custom.UsesLedOutput || custom.Result.Bytes.AsSpan().IndexOf(new byte[] { 0xD3, 0x19 }) < 0 ||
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
        var missingMain = await SdccBuilder.BuildAsync(new BuildRequest { Sources = new[] { driver } });
        if (missingMain.Result.Success ||
            !missingMain.Result.Messages.Any(message => message.Text.StartsWith("Manca main()", StringComparison.Ordinal)))
            throw new InvalidOperationException("Il linker deve spiegare come compilare un driver privo di main.");

        var vm = new MainViewModel(new TestDialogs());
        try
        {
            vm.NewCSourceCommand.Execute(null);
            var program = vm.SelectedDocument;
            program.Text = "#include <stdio.h>\nint main(void) { printf(\"%c\", 0xA5); return 0; }\n";
            vm.BottomDock.IsOpen = false;
            await vm.RunAssemblerAsync();
            CheckPreparedMemory(vm, "LED ALEX80µ");

            vm.OpenLedTemplateCommand.Execute(null);
            var ledTemplate = vm.SelectedDocument;
            await vm.RunAssemblerAsync();
            CheckPreparedMemory(vm, "io_led.c");
            if (vm.SelectedDocument != ledTemplate || program.GeneratedAssembly is null || ledTemplate.GeneratedAssembly is null)
                throw new InvalidOperationException("Il modello deve restare modificabile e produrre il listato di entrambi i sorgenti.");

            vm.OpenPortTemplateCommand.Execute(null);
            await vm.RunAssemblerAsync();
            CheckPreparedMemory(vm, "io_port.c");

            vm.CloseTabCommand.Execute(program);
            await vm.RunAssemblerAsync();
            if (vm.AssemblerStatus != "programma C mancante" || vm.DataTable.Count != 0 ||
                vm.SaveArduinoArrayCommand.CanExecute(null))
                throw new InvalidOperationException("Un modello isolato deve spiegare come scegliere il programma.");

            var projectDirectory = Directory.CreateTempSubdirectory("alex80-io-project-");
            try
            {
                var mainPath = Path.Combine(projectDirectory.FullName, "main.c");
                await File.WriteAllTextAsync(mainPath, program.Text);
                var project = new Alex80Project { Files = new List<string> { mainPath } };
                typeof(MainViewModel).GetProperty(nameof(MainViewModel.CurrentProject))!.SetValue(vm, project);
                vm.OpenPortTemplateCommand.Execute(null);
                await vm.RunAssemblerAsync();
                CheckPreparedMemory(vm, "io_port.c");

                var storedDriver = Path.Combine(projectDirectory.FullName, "io_port.c");
                await File.WriteAllTextAsync(storedDriver, vm.SelectedDocument.Text);
                vm.SelectedDocument.MarkSaved(storedDriver);
                project.AddFile(storedDriver);
                await vm.RunAssemblerAsync();
                CheckPreparedMemory(vm, "io_port.c");
            }
            finally
            {
                projectDirectory.Delete(recursive: true);
            }
        }
        finally
        {
            ((System.Timers.Timer)typeof(MainViewModel).GetField("_serialPortCheckTimer",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(vm)!).Dispose();
        }

        Console.WriteLine($"OK SDCC Z80 ({result.Result.Bytes.Length} byte)");
        if (Environment.GetEnvironmentVariable("ALEX80_SDCC_TEST_IMAGE") is { Length: > 0 } path)
        {
            File.WriteAllBytes(path, result.Result.Bytes);
            File.WriteAllBytes(path + ".custom", custom.Result.Bytes);
        }
        return 0;
    }

    private static void CheckPreparedMemory(MainViewModel vm, string driver)
    {
        if (!vm.AssemblerStatus.Contains(driver, StringComparison.Ordinal) || vm.AddressHex != "0000" ||
            int.Parse(vm.NumBytes) <= 0 || vm.DataTable.Count == 0 || !vm.MemoryTool.IsActive ||
            !vm.SaveArduinoArrayCommand.CanExecute(null))
            throw new InvalidOperationException($"Memoria non preparata dopo la compilazione ({vm.AssemblerStatus}).");
    }

    private sealed class TestDialogs : IDialogService
    {
        public Task ShowErrorAsync(string title, string message) => throw new InvalidOperationException(message);
    }
}
