using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Alex80_IDE.Services;

internal sealed record SdccBuild(
    BuildResult Result,
    IReadOnlyDictionary<BuildSource, IReadOnlyDictionary<int, string>> SourceListings,
    string? OutputDriverName = null,
    string? OutputDriverPath = null)
{
    internal const string LedOutputName = "LED ALEX80µ";
    public bool UsesLedOutput => OutputDriverName == LedOutputName;
}

internal static class SdccBuilder
{
    private const int DataStart = 0x8000;
    private const int StackStart = 0xF000;
    private static readonly Regex SourceLine = new(@";\s*(?<file>.+?):(?<line>\d+):\s",
        RegexOptions.Compiled);
    private static readonly Regex Diagnostic = new(@"^(?<file>.+?):(?<line>\d+):\s*(?<text>.+)$",
        RegexOptions.Compiled);
    private static readonly Regex Instruction = new(
        @"^\s*(?<address>[0-9A-Fa-f]{4,8})\s+[0-9A-Fa-f]{2}(?=.*\[\s*\d+\])",
        RegexOptions.Compiled);

    private static readonly Regex PutcharSymbol = new(
        @"(?m)^ +(?<address>[0-9A-Fa-f]{4,8}) +_putchar(?=\s|$)", RegexOptions.Compiled);
    private static readonly Regex PutcharDefinition = new(
        @"^ +(?<address>[0-9A-Fa-f]{4,8}) +\d+[ 	]+_putchar(?:::?|[ 	]*=)", RegexOptions.Compiled);

    // The SDAS listing reserves eight columns for the address, even with -mz80.
    // Narrow that field and its empty padding together so the other columns stay aligned.
    private static readonly Regex Z80AddressPadding = new(
        @"^ {4}(?:0000(?=[0-9A-Fa-f]{4}\s)| {4}(?= {4}))", RegexOptions.Compiled);

    public static bool IsCSource(string fileName) =>
        Path.GetExtension(fileName).Equals(".c", StringComparison.OrdinalIgnoreCase);

    public static async Task<SdccBuild> BuildAsync(BuildRequest request)
    {
        var toolchain = Path.Combine(AppContext.BaseDirectory, "toolchain", "sdcc");
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var toolchainData = OperatingSystem.IsWindows() ? toolchain : Path.Combine(toolchain, "share", "sdcc");
        var standardHeaders = Path.Combine(toolchainData, "include");
        var standardLibrary = Path.Combine(toolchainData, "lib", "z80");
        var compiler = Path.Combine(toolchain, "bin", "sdcc" + suffix);
        if (!File.Exists(compiler))
            throw new InvalidOperationException("Questa distribuzione di Alex80IDE non include SDCC. Usa il pacchetto con supporto C per la tua piattaforma.");

        var work = Directory.CreateTempSubdirectory("alex80-sdcc-");
        try
        {
            var staging = Path.Combine(work.FullName, "sources");
            var volumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sources = request.Sources.Select((source, sourceIndex) =>
            {
                var path = Path.GetFullPath(source.FilePath ?? source.DisplayName);
                if (source.FilePath is null)
                {
                    var unsaved = Path.Combine(staging, "unsaved", sourceIndex.ToString(CultureInfo.InvariantCulture), source.DisplayName);
                    return (Source: source, Path: unsaved, Original: path);
                }
                var volume = Path.GetPathRoot(path)!;
                if (!volumes.TryGetValue(volume, out var index))
                    volumes.Add(volume, index = volumes.Count);
                var snapshot = Path.Combine(staging, index.ToString(CultureInfo.InvariantCulture), path[volume.Length..]);
                return (Source: source, Path: snapshot, Original: path);
            }).ToArray();

            foreach (var source in sources)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(source.Path)!);
                await File.WriteAllTextAsync(source.Path, source.Source.Text);
            }

            var linkerInputs = new List<string>();
            var messages = new List<BuildMessage>();
            var listingInputs = new Dictionary<BuildSource, (string Path, string Object)>();
            var includes = sources.Select(s => Path.GetDirectoryName(s.Path)!)
                .Concat(sources.Where(s => s.Source.FilePath is not null).Select(s => Path.GetDirectoryName(s.Original)!))
                .Concat(request.IncludeDirectories).Append(work.FullName).Distinct().Select(dir => "-I" + dir).ToArray();

            var crt = CopyRuntime(work.FullName, "crt0.s");
            var leds = CopyRuntime(work.FullName, "leds.c");
            CopyRuntime(work.FullName, "alex80_stdio.h");

            var assembler = Path.Combine(toolchain, "bin", "sdasz80" + suffix);

            async Task<bool> Run(string binary, IEnumerable<string> arguments, string label)
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo(binary)
                    {
                        WorkingDirectory = work.FullName,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };
                process.StartInfo.Environment["SDCC_HOME"] = toolchain;
                process.StartInfo.Environment.Remove("GCC_EXEC_PREFIX");
                process.StartInfo.Environment.Remove("COMPILER_PATH");
                process.StartInfo.Environment.Remove("SDCC_INCLUDE");
                process.StartInfo.Environment.Remove("SDCC_LIB");
                process.StartInfo.Environment["PATH"] = Path.Combine(toolchain, "bin");
                foreach (var argument in arguments)
                    process.StartInfo.ArgumentList.Add(argument);
                process.Start();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                var diagnostics = string.Join(Environment.NewLine, await output, await error).Trim();
                foreach (var source in sources)
                    diagnostics = diagnostics.Replace(source.Path, source.Original, StringComparison.Ordinal);
                using var reader = new StringReader(diagnostics);
                while (reader.ReadLine() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (line.Contains("Undefined Global _main ", StringComparison.Ordinal))
                    {
                        messages.Add(new BuildMessage(label, null, false,
                            "Manca main(). Compila un programma C che definisce main insieme all’eventuale driver I/O."));
                        continue;
                    }
                    var match = Diagnostic.Match(line);
                    messages.Add(match.Success
                        ? new BuildMessage(match.Groups["file"].Value,
                            int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture),
                            match.Groups["text"].Value.StartsWith("warning", StringComparison.OrdinalIgnoreCase),
                            match.Groups["text"].Value)
                        : new BuildMessage(label, null, process.ExitCode == 0, line));
                }
                if (diagnostics.Length == 0 && process.ExitCode != 0)
                    messages.Add(new BuildMessage(label, null, false, $"SDCC terminato con codice {process.ExitCode}."));
                return process.ExitCode == 0;
            }

            SdccBuild Failed() => new(new BuildResult { Messages = messages },
                new Dictionary<BuildSource, IReadOnlyDictionary<int, string>>());

            if (!await Run(assembler, new[] { "-plosgff", "crt0.rel", crt }, "ALEX80µ") ||
                !await Run(compiler, new[] { "-mz80", "--nostdinc", "-I", standardHeaders, "-c", "-o", "leds.rel", leds }, "ALEX80µ"))
                return Failed();
            linkerInputs.Add("crt0.rel");
            // ASlink pulls in the default driver only when putchar is still unresolved.
            await File.WriteAllTextAsync(Path.Combine(work.FullName, "alex80_leds.lib"), "leds.rel\n");

            foreach (var source in sources)
            {
                var extension = Path.GetExtension(source.Path).ToLowerInvariant();
                if (extension is ".h" or ".inc")
                    continue;
                var objectFile = $"unit{linkerInputs.Count}.rel";
                bool success;
                if (extension == ".c")
                {
                    success = await Run(compiler, new[] { "-mz80", "--nostdinc", "-I", standardHeaders, "-c", "-o", objectFile }
                        .Concat(includes).Append(source.Path), source.Source.DisplayName);
                }
                else if (extension is ".asm" or ".s")
                {
                    success = await Run(assembler, new[] { "-plosgff" }
                        .Concat(includes).Concat(new[] { objectFile, source.Path }), source.Source.DisplayName);
                }
                else
                {
                    messages.Add(new BuildMessage(source.Source.DisplayName, null, false,
                        "Estensione non supportata nel progetto SDCC. Per i moduli assembler usa la sintassi SDAS."));
                    return Failed();
                }
                if (!success)
                    return Failed();
                listingInputs.Add(source.Source, (source.Path, objectFile));
                linkerInputs.Add(objectFile);
            }

            if (!await Run(compiler, new[] { "-mz80", "--no-std-crt0", "--nostdlib", "--code-loc", "0x0100",
                    "--data-loc", "0x8000", "-Wl-u", "-o", "program.ihx" }.Concat(linkerInputs)
                    .Concat(new[] { "-L.", "-lalex80_leds", "-L", toolchain, "-lalex80_io", "-L", standardLibrary, "-lz80" }), "Linker SDCC"))
                return Failed();

            var map = await File.ReadAllTextAsync(Path.Combine(work.FullName, "program.map"));
            ValidateMemoryMap(map);
            var bytes = ReadImage(await File.ReadAllLinesAsync(Path.Combine(work.FullName, "program.ihx")), request.FillByte);
            var listing = new StringBuilder();
            var sourceListings = new Dictionary<BuildSource, IReadOnlyDictionary<int, string>>();
            var usesLed = map.Contains("alex80_leds.lib", StringComparison.Ordinal);
            var putchar = PutcharSymbol.Match(map);
            BuildSource? outputDriver = null;
            foreach (var (source, (path, objectFile)) in listingInputs)
            {
                if (!IsCSource(source.DisplayName) && (!putchar.Success || usesLed || outputDriver is not null))
                    continue;
                var relocated = await File.ReadAllLinesAsync(Path.Combine(work.FullName, Path.ChangeExtension(objectFile, ".rst")));
                if (!usesLed && putchar.Success && outputDriver is null && relocated.Any(row =>
                {
                    var definition = PutcharDefinition.Match(row);
                    return definition.Success && definition.Groups["address"].Value.Equals(
                        putchar.Groups["address"].Value, StringComparison.OrdinalIgnoreCase);
                }))
                    outputDriver = source;

                if (IsCSource(source.DisplayName))
                {
                    var formatted = relocated.Select(row => Z80AddressPadding.Replace(row, "    ")).ToArray();
                    sourceListings.Add(source, ReadSourceListing(formatted, path));
                    listing.AppendLine($"; {source.DisplayName}");
                    listing.AppendLine(string.Join(Environment.NewLine, formatted).Replace(path, source.DisplayName, StringComparison.Ordinal));
                }
            }
            var driverName = usesLed ? SdccBuild.LedOutputName :
                outputDriver?.DisplayName ?? (putchar.Success ? "putchar del programma" : null);
            return new SdccBuild(new BuildResult { Bytes = bytes, Listing = listing.ToString(), Messages = messages },
                sourceListings, driverName, outputDriver?.FilePath);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    internal static string ReadRuntime(string name)
    {
        using var resource = typeof(SdccBuilder).Assembly.GetManifestResourceStream($"Alex80_IDE.Assets.SDCC.{name}")
            ?? throw new InvalidOperationException($"Risorsa SDCC mancante ({name}).");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }

    private static string CopyRuntime(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, ReadRuntime(name));
        return path;
    }

    private static void ValidateMemoryMap(string map)
    {
        foreach (Match area in Regex.Matches(map,
                     @"^\s*_[A-Z0-9_]+\s+(?<address>[A-Fa-f0-9]{8})\s+(?<size>[A-Fa-f0-9]{8})\s+=",
                     RegexOptions.Multiline))
        {
            var address = Convert.ToInt32(area.Groups["address"].Value, 16);
            var size = Convert.ToInt32(area.Groups["size"].Value, 16);
            if (address < DataStart ? address + size > DataStart : address + size > StackStart)
                throw new InvalidDataException("Il programma supera la memoria riservata a codice o dati su ALEX80µ.");
        }
    }

    internal static byte[] ReadImage(IEnumerable<string> records, byte fill)
    {
        var image = new byte[DataStart];
        Array.Fill(image, fill);
        var occupied = new bool[image.Length];
        var end = 0;
        foreach (var line in records.Where(line => line.Length > 0))
        {
            if (line[0] != ':')
                throw new InvalidDataException("SDCC ha prodotto un record Intel HEX non valido.");
            var record = Convert.FromHexString(line.AsSpan(1));
            if (record.Length < 5 || record[0] + 5 != record.Length || (record.Sum(b => (int)b) & 255) != 0)
                throw new InvalidDataException("Lunghezza o checksum Intel HEX non validi.");
            if (record[3] == 1 && record[0] == 0 && occupied[0])
                return image[..end];
            var address = (record[1] << 8) | record[2];
            var count = record[0];
            if (record[3] != 0 || address + count > image.Length)
                throw new InvalidDataException("Indirizzo Intel HEX al di fuori dell'area codice ALEX80µ.");
            for (var offset = 0; offset < count; offset++)
            {
                if (occupied[address + offset])
                    throw new InvalidDataException("Il file Intel HEX contiene indirizzi sovrapposti.");
                occupied[address + offset] = true;
                image[address + offset] = record[4 + offset];
            }
            end = Math.Max(end, address + count);
        }
        throw new InvalidDataException("L'immagine SDCC deve iniziare dal vettore di reset e terminare con un record EOF.");
    }

    internal static IReadOnlyDictionary<int, string> ReadSourceListing(IEnumerable<string> listing, string path)
    {
        var lines = new Dictionary<int, List<string>>();
        var lineNumber = 0;
        foreach (var row in listing)
        {
            var source = SourceLine.Match(row);
            if (source.Success)
            {
                var name = source.Groups["file"].Value;
                lineNumber = name == path || name == Path.GetFileName(path)
                    ? int.Parse(source.Groups["line"].Value, CultureInfo.InvariantCulture) : 0;
                continue;
            }
            if (lineNumber == 0 || !Instruction.IsMatch(row))
                continue;
            if (!lines.TryGetValue(lineNumber, out var instructions))
                lines.Add(lineNumber, instructions = new List<string>());
            instructions.Add(row.TrimStart());
        }
        return lines.ToDictionary(row => row.Key, row => string.Join(Environment.NewLine, row.Value));
    }
}
