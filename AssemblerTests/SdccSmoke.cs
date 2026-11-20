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
        if (!custom.Result.Success || custom.OutputDriverName != driver.DisplayName || custom.Result.Bytes.AsSpan().IndexOf(new byte[] { 0xD3, 0x19 }) < 0 ||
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

            await vm.SelectLedTemplateCommand.ExecuteAsync(null);
            if (vm.SelectedDocument != program || !vm.IoDriverLabel.Contains("io_led.c", StringComparison.Ordinal))
                throw new InvalidOperationException("La scelta del driver non deve aprire la sua scheda.");
            await vm.OpenActiveIoDriverCommand.ExecuteAsync(null);
            var ledTemplate = vm.SelectedDocument;
            await vm.RunAssemblerAsync();
            CheckPreparedMemory(vm, "io_led.c");
            if (vm.SelectedDocument != ledTemplate || program.GeneratedAssembly is null || ledTemplate.GeneratedAssembly is null)
                throw new InvalidOperationException("Il modello deve restare modificabile e produrre il listato di entrambi i sorgenti.");

            await vm.SelectPortTemplateCommand.ExecuteAsync(null);
            vm.CloseTabCommand.Execute(ledTemplate);
            vm.SelectedDocument = program;
            await vm.RunAssemblerAsync();
            CheckPreparedMemory(vm, "io_port.c");
            var projectDirectory = Directory.CreateTempSubdirectory("alex80-io-project-");
            try
            {
                var mainPath = Path.Combine(projectDirectory.FullName, "main.c");
                await File.WriteAllTextAsync(mainPath, program.Text);
                var projectPath = Path.Combine(projectDirectory.FullName, "demo.a80proj");
                var project = new Alex80Project { ProjectPath = projectPath, Files = new List<string> { mainPath } };
                project.Save();
                var currentProject = typeof(MainViewModel).GetProperty(nameof(MainViewModel.CurrentProject))!;
                currentProject.SetValue(vm, project);
                await vm.SelectPortTemplateCommand.ExecuteAsync(null);
                var reopened = Alex80Project.Load(projectPath);
                if (reopened.IoDriverPath != "io_port.c")
                    throw new InvalidOperationException("Il progetto deve conservare il driver come percorso relativo.");
                currentProject.SetValue(vm, reopened);
                await vm.OpenActiveIoDriverCommand.ExecuteAsync(null);
                vm.CloseTabCommand.Execute(vm.SelectedDocument);
                await vm.RunAssemblerAsync();
                CheckPreparedMemory(vm, "io_port.c");

                reopened.AddFile(reopened.ToAbsolutePath(reopened.IoDriverPath));
                await vm.RunAssemblerAsync();
                CheckPreparedMemory(vm, "io_port.c");

                reopened.RemoveFile(reopened.IoDriverPath);
                await vm.UseDefaultIoDriverCommand.ExecuteAsync(null);
                if (Alex80Project.Load(projectPath).IoDriverPath is not null)
                    throw new InvalidOperationException("Il progetto deve conservare il ripristino del driver predefinito.");
                await vm.RunAssemblerAsync();
                CheckPreparedMemory(vm, "LED ALEX80µ");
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
