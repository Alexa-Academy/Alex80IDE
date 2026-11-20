using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alex80_IDE.Models;
using Alex80_IDE.Services;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;

public partial class MainViewModel
{
    private string? _linkedProjectIoDriverPath;

    private bool IsCProject => CurrentProject?.Files.Any(SdccBuilder.IsCSource) == true;

    private DocumentViewModel? GetSingleCProgram() => SelectedDocument switch
    {
        { IsReadOnly: true, IoPreviewProgram: { } program } when OpenDocuments.Contains(program) => program,
        { IsIoTemplate: true } driver => OpenDocuments.FirstOrDefault(document =>
            document.IoTemplate == driver || (driver.FilePath is not null && string.Equals(
                document.IoTemplate?.FilePath, driver.FilePath, StringComparison.OrdinalIgnoreCase))),
        { } source when SdccBuilder.IsCSource(source.FileName) => source,
        _ => null
    };

    private string? ProjectIoDriverPath => IsCProject && CurrentProject is { IoDriverPath: { Length: > 0 } path } project
        ? project.ToAbsolutePath(path) : null;

    private string? LinkedIoDriverPath => IsCProject ? _linkedProjectIoDriverPath : GetSingleCProgram()?.LinkedIoDriverPath;

    public string IoDriverLabel
    {
        get
        {
            var driver = ProjectIoDriverPath is { } path ? Path.GetFileName(path)
                : GetSingleCProgram()?.IoTemplate?.FileName ?? Path.GetFileName(LinkedIoDriverPath);
            return driver is null ? "I/O · LED ALEX80µ (predefinito)" : $"I/O · {driver}";
        }
    }

    private static readonly FilePickerFileType CTemplateFile = new("Sorgente C") { Patterns = ["*.c"] };

    private static IStorageProvider? TemplateStorage =>
        (Alex80_IDE.App.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;

    [RelayCommand]
    private Task SelectLedTemplate() => SelectBundledIoTemplateAsync("io_led.c", "leds.c");

    [RelayCommand]
    private Task SelectPortTemplate() => SelectBundledIoTemplateAsync("io_port.c", "io_port.c");

    private async Task SelectBundledIoTemplateAsync(string name, string resource)
    {
        try
        {
            var text = SdccBuilder.ReadRuntime(resource);
            if (IsCProject && CurrentProject is { ProjectDirectory: { } directory } project)
            {
                var path = await SaveIoTemplateCopyAsync(directory, name, text);
                SetProjectIoDriver(project, path);
            }
            else if (!IsCProject && GetSingleCProgram() is { } program)
            {
                SelectStandaloneIoDriver(program, CreateIoDocument(name, text));
            }
            else
            {
                await _dialogService.ShowErrorAsync("Uscita I/O", "Apri prima un programma o un progetto C con un percorso di salvataggio.");
                return;
            }
            NotifyBuildActionChanged();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", ex.Message);
        }
    }

    private static async Task<string> SaveIoTemplateCopyAsync(string directory, string name, string text)
    {
        var path = Path.Combine(directory, name);
        for (var suffix = 2; File.Exists(path); suffix++)
            path = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}_{suffix}.c");

        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text);
        return path;
    }

    private static DocumentViewModel CreateIoDocument(string name, string text, string? path = null, bool readOnly = false) =>
        new() { FileName = name, Text = text, FilePath = path, IsIoTemplate = true, IsReadOnly = readOnly };

    private void SelectStandaloneIoDriver(DocumentViewModel program, DocumentViewModel? driver)
    {
        program.IoTemplate = driver;
        program.LinkedIoDriverPath = null;
        if (SelectedDocument is { IsIoTemplate: true })
            SelectedDocument = program;
    }

    private static void SetProjectIoDriver(Alex80Project project, string? path)
    {
        var previous = project.IoDriverPath;
        project.IoDriverPath = path is null ? null : project.ToProjectPath(path);
        try
        {
            project.Save();
        }
        catch
        {
            project.IoDriverPath = previous;
            throw;
        }
    }

    [RelayCommand]
    private async Task UseDefaultIoDriver()
    {
        try
        {
            if (IsCProject && CurrentProject is { } project)
            {
                if (project.IoDriverPath is not null)
                    SetProjectIoDriver(project, null);
                _linkedProjectIoDriverPath = null;
            }
            else if (GetSingleCProgram() is { } program)
            {
                SelectStandaloneIoDriver(program, null);
            }
            NotifyBuildActionChanged();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SelectIoDriverFile()
    {
        if (TemplateStorage is not { } storage)
            return;
        var project = IsCProject ? CurrentProject : null;
        var program = project is null ? GetSingleCProgram() : null;
        if (project is null && program is null)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", "Apri prima un programma o un progetto C.");
            return;
        }
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Scegli il sorgente del driver I/O",
                FileTypeFilter = [CTemplateFile]
            });
            if (files.Count == 0)
                return;
            var path = files[0].TryGetLocalPath()
                ?? throw new IOException("Scegli un file C disponibile sul disco.");
            if (project is not null)
                SetProjectIoDriver(project, path);
            else if (program is not null)
            {
                if (string.Equals(program.FilePath, path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Scegli un driver separato dal programma principale.");
                var driver = FindOpenDocument(path) ??
                    CreateIoDocument(Path.GetFileName(path), await File.ReadAllTextAsync(path), path);
                SelectStandaloneIoDriver(program, driver);
            }
            NotifyBuildActionChanged();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", ex.Message);
        }
    }

    [RelayCommand]
    private async Task OpenActiveIoDriver()
    {
        try
        {
            var program = IsCProject ? null : GetSingleCProgram();
            var driver = program?.IoTemplate;
            var chosen = ProjectIoDriverPath ?? driver?.FilePath;
            var path = chosen ?? LinkedIoDriverPath;
            if (path is not null)
            {
                var open = FindOpenDocument(path);
                if (open is not null)
                    driver = open;
                else if (driver is not { IsDirty: true })
                    driver = CreateIoDocument(Path.GetFileName(path), await File.ReadAllTextAsync(path), path);
            }
            driver ??= OpenDocuments.FirstOrDefault(document => document.IsReadOnly && document.IsIoTemplate) ??
                CreateIoDocument("io_led.c", SdccBuilder.ReadRuntime("leds.c"), readOnly: true);
            if (driver.IsReadOnly)
                driver.IoPreviewProgram = program;
            else if (driver != program)
            {
                driver.IsIoTemplate = true;
                if (program?.IoTemplate is not null)
                    program.IoTemplate = driver;
            }
            if (!OpenDocuments.Contains(driver))
            {
                OpenDocuments.Add(driver);
                StartWatchingDocument(driver);
            }
            SelectedDocument = driver;
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveIoTemplate()
    {
        if (SelectedDocument is not { } source || !SdccBuilder.IsCSource(source.FileName))
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", "Seleziona il sorgente C del driver da salvare come modello.");
            return;
        }
        if (TemplateStorage is not { } storage)
            return;
        try
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Salva una copia come modello I/O",
                SuggestedFileName = source.FileName,
                DefaultExtension = "c",
                FileTypeChoices = [CTemplateFile],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;

            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
                stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(source.Text);
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Uscita I/O", ex.Message);
        }
    }
}
