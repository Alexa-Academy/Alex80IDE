using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alex80_IDE.Services;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;

public partial class MainViewModel
{
    private DocumentViewModel? _projectIoTemplate;

    private bool IsCProject => CurrentProject?.Files.Any(SdccBuilder.IsCSource) == true;

    private DocumentViewModel? GetSingleCProgram() => SelectedDocument switch
    {
        { IsIoTemplate: true } driver => OpenDocuments.FirstOrDefault(document => document.IoTemplate == driver),
        { } source when SdccBuilder.IsCSource(source.FileName) => source,
        _ => null
    };

    private DocumentViewModel? ActiveIoTemplate => IsCProject ? _projectIoTemplate : GetSingleCProgram()?.IoTemplate;

    public string IoDriverToolTip => ActiveIoTemplate is { } driver
        ? $"Driver selezionato per la compilazione: {driver.FileName}"
        : "Driver predefinito per printf: LED ALEX80µ";

    private static readonly FilePickerFileType CTemplateFile = new("Modello C") { Patterns = ["*.c"] };

    [RelayCommand]
    private void OpenLedTemplate() => OpenIoTemplate("io_led.c", SdccBuilder.ReadRuntime("leds.c"));

    [RelayCommand]
    private void OpenPortTemplate() => OpenIoTemplate("io_port.c", SdccBuilder.ReadRuntime("io_port.c"));

    private void OpenIoTemplate(string name, string text)
    {
        var document = new DocumentViewModel { FileName = name, Text = text, IsDirty = true, IsIoTemplate = true };
        if (IsCProject)
            _projectIoTemplate = document;
        else if (GetSingleCProgram() is { } program)
            program.IoTemplate = document;

        AssemblerStatus = ActiveIoTemplate == document
            ? $"Driver I/O selezionato: {name}"
            : "Apri un programma C e scegli un modello I/O per usarlo nella compilazione.";
        OpenDocuments.Add(document);
        SelectedDocument = document;
    }

    private void DetachIoTemplate(DocumentViewModel document)
    {
        if (_projectIoTemplate == document)
            _projectIoTemplate = null;
        foreach (var source in OpenDocuments)
        {
            if (source.IoTemplate == document)
                source.IoTemplate = null;
        }
        OnPropertyChanged(nameof(IoDriverToolTip));
    }

    private static IStorageProvider? TemplateStorage =>
        (Alex80_IDE.App.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;

    [RelayCommand]
    private async Task OpenIoTemplateFile()
    {
        if (TemplateStorage is not { } storage)
            return;
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Apri una copia del modello I/O",
                FileTypeFilter = [CTemplateFile]
            });
            if (files.Count == 0)
                return;

            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream);
            OpenIoTemplate(files[0].Name, await reader.ReadToEndAsync());
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Modelli I/O", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveIoTemplate()
    {
        if (SelectedDocument is not { } source || !SdccBuilder.IsCSource(source.FileName))
        {
            await _dialogService.ShowErrorAsync("Modelli I/O", "Seleziona il sorgente C del driver da salvare come modello.");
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
            await _dialogService.ShowErrorAsync("Modelli I/O", ex.Message);
        }
    }
}
