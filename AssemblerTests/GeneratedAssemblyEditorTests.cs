using Alex80_IDE;
using Alex80_IDE.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;

internal static class GeneratedAssemblyEditorTests
{
    public static int Run()
    {
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();

        const string source = "int x = 1;\nx++;\n";
        var document = new DocumentViewModel { Text = source, FileName = "demo.c" };
        document.GeneratedAssembly = new Dictionary<int, string>
        {
            [1] = "0100 3E 01   ld a,#1\n0102 32 00 80   ld (0x8000),a",
            [2] = "0105 34   inc (hl)"
        };
        var editor = new ExecutionListingEditor { Document = document.EditorDocument, DataContext = document, ShowLineNumbers = true };
        var window = new Window { Width = 640, Height = 400, Content = editor };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var view = editor.TextArea.TextView;
        var margin = editor.TextArea.LeftMargins.OfType<GeneratedAssemblyMargin>().Single();

        void ClickArrow(int line)
        {
            var visual = view.GetVisualLine(line);
            var point = new Point(9, visual.VisualTop - view.VerticalOffset + visual.TextLines[0].Height / 2);
            var clientPoint = margin.TranslatePoint(point, window)
                ?? throw new InvalidOperationException("Il margine non è visibile.");
            window.MouseDown(clientPoint, MouseButton.Left);
            window.MouseUp(clientPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        var initialTop = view.GetVisualLine(2).VisualTop;
        ClickArrow(1);
        var expanded = view.GetVisualLine(1);
        if (expanded.TextLines.Count != 3 || view.GetVisualLine(2).VisualTop <= initialTop ||
            document.Text != source || document.IsDirty)
            throw new InvalidOperationException("Le righe assembler devono stare sotto il C senza modificare il sorgente.");

        editor.TextArea.Focus();
        editor.TextArea.Caret.Offset = document.EditorDocument.GetLineByNumber(1).EndOffset;
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        if (editor.TextArea.Caret.Offset != document.EditorDocument.GetLineByNumber(2).Offset)
            throw new InvalidOperationException("Il cursore deve saltare le righe virtuali del listato.");

        ClickArrow(2);
        ClickArrow(1);
        if (view.GetVisualLine(1).TextLines.Count != 1 || view.GetVisualLine(2).TextLines.Count != 2)
            throw new InvalidOperationException("Ogni freccia deve controllare solo la propria riga.");

        document.EditorDocument.Insert(0, " ");
        Dispatcher.UIThread.RunJobs();
        if (margin.IsVisible || view.GetVisualLine(2).TextLines.Count != 1)
            throw new InvalidOperationException("Una modifica al C deve invalidare il listato precedente.");
        window.Close();
        Console.WriteLine("OK espansione assembler nell’editor");
        return 0;
    }
}
