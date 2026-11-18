using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using AvaloniaEdit.Highlighting;
using Alex80_IDE.Services;
using Alex80_IDE.ViewModels;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Avalonia.VisualTree;

namespace Alex80_IDE.Controls;

/// <summary>Evidenzia una riga senza spostare il cursore o modificare il documento.</summary>
public class ExecutionListingEditor : TextEditor
{
    protected override Type StyleKeyOverride => typeof(TextEditor);

    public static readonly StyledProperty<int> ExecutionLineProperty =
        AvaloniaProperty.Register<ExecutionListingEditor, int>(nameof(ExecutionLine));
    public static readonly StyledProperty<IBrush> ExecutionBrushProperty =
        AvaloniaProperty.Register<ExecutionListingEditor, IBrush>(nameof(ExecutionBrush), Brushes.Goldenrod);

    public int ExecutionLine
    {
        get => GetValue(ExecutionLineProperty);
        set => SetValue(ExecutionLineProperty, value);
    }

    public IBrush ExecutionBrush
    {
        get => GetValue(ExecutionBrushProperty);
        set => SetValue(ExecutionBrushProperty, value);
    }

    private readonly GeneratedAssemblyMargin _assemblyMargin;
    private readonly MenuItem _toggleAssemblyItem;
    private readonly ContextMenu _sourceMenu;
    private readonly Dictionary<int, string> _expandedAssembly = new();
    private DocumentViewModel? _source;

    public ExecutionListingEditor()
    {
        var view = TextArea.TextView;
        view.BackgroundRenderers.Add(new ExecutionRenderer(this));
        view.ElementGenerators.Add(new GeneratedAssemblyRows(this));
        Options.InheritWordWrapIndentation = false;
        Options.WordWrapIndentation = 0;
        _assemblyMargin = new GeneratedAssemblyMargin(this) { IsVisible = false };
        ToolTip.SetTip(_assemblyMargin, "Espandi o richiudi l’assembler generato");
        TextArea.LeftMargins.Add(_assemblyMargin);

        _toggleAssemblyItem = new MenuItem { Header = "Espandi o richiudi assembler generato" };
        _toggleAssemblyItem.Click += (_, _) => ToggleGeneratedAssembly(TextArea.Caret.Line);
        _sourceMenu = new ContextMenu { Items = { _toggleAssemblyItem } };
        _sourceMenu.Opening += (_, _) => _toggleAssemblyItem.IsEnabled = HasGeneratedAssembly(TextArea.Caret.Line);
        DoubleTapped += (_, _) =>
        {
            if (DataContext is DocumentViewModel { ActivateDiagnostic: { } activate })
                activate(TextArea.Caret.Line);
        };
        DataContextChanged += (_, _) => UpdateSource(this.IsAttachedToVisualTree() ? DataContext as DocumentViewModel : null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateSource(DataContext as DocumentViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UpdateSource(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateSource(DocumentViewModel? source)
    {
        if (ReferenceEquals(_source, source))
            return;
        if (_source is not null)
            _source.PropertyChanged -= OnSourceChanged;
        _source = source;
        if (_source is not null)
            _source.PropertyChanged += OnSourceChanged;
        UpdateLanguage();
        RefreshAssembly();
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(DocumentViewModel.FileName))
            UpdateLanguage();
        if (args.PropertyName is nameof(DocumentViewModel.GeneratedAssembly) or nameof(DocumentViewModel.FileName))
            RefreshAssembly();
    }

    private void UpdateLanguage()
    {
        var isC = _source is not null && SdccBuilder.IsCSource(_source.FileName);
        ContextMenu = isC ? _sourceMenu : null;
        SyntaxHighlighting = HighlightingManager.Instance.GetDefinition(isC ? "C++" : "Z80");
    }

    private void RefreshAssembly()
    {
        _expandedAssembly.Clear();
        _assemblyMargin.IsVisible = _source?.GeneratedAssembly is { Count: > 0 };
        _assemblyMargin.InvalidateVisual();
        TextArea.TextView.Redraw();
    }

    internal bool HasGeneratedAssembly(int line) =>
        Document is { } document && line > 0 && line <= document.LineCount &&
        document.GetLineByNumber(line).Length <= VisualLine.LENGTH_LIMIT &&
        _source?.GeneratedAssembly?.ContainsKey(line) == true;

    internal bool IsAssemblyExpanded(int line) => _expandedAssembly.ContainsKey(line);

    internal string? GetExpandedAssembly(int line) => _expandedAssembly.GetValueOrDefault(line);

    internal bool ToggleGeneratedAssembly(int line)
    {
        if (!HasGeneratedAssembly(line))
            return false;
        if (!_expandedAssembly.Remove(line))
        {
            var instructions = _source!.GeneratedAssembly![line];
            var rows = instructions.ReplaceLineEndings("\n").Split('\n');
            _expandedAssembly.Add(line, "\n" + string.Join("\n", rows.Select(row => "    " + row.Replace("\t", "    "))));
        }
        var documentLine = Document.GetLineByNumber(line);
        TextArea.TextView.Redraw(documentLine.Offset, documentLine.TotalLength);
        _assemblyMargin.InvalidateVisual();
        return true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ExecutionLineProperty || change.Property == ExecutionBrushProperty)
        {
            TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            if (Document is { } document && ExecutionLine > 0 && ExecutionLine <= document.LineCount)
                ScrollToLine(ExecutionLine);
        }
    }

    private sealed class ExecutionRenderer(ExecutionListingEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid || textView.Document is not { } document ||
                editor.ExecutionLine <= 0 || editor.ExecutionLine > document.LineCount) return;

            var line = document.GetLineByNumber(editor.ExecutionLine);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, line))
            {
                using (drawingContext.PushOpacity(0.22))
                    drawingContext.FillRectangle(editor.ExecutionBrush,
                        new Rect(0, rect.Y, textView.Bounds.Width, rect.Height));
                drawingContext.FillRectangle(editor.ExecutionBrush, new Rect(0, rect.Y, 3, rect.Height));
            }
        }
    }
}
