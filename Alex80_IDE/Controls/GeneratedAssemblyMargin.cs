using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using LogicalDirection = AvaloniaEdit.Document.LogicalDirection;

namespace Alex80_IDE.Controls;

internal sealed class GeneratedAssemblyMargin(ExecutionListingEditor editor) : AbstractMargin
{
    protected override Size MeasureOverride(Size availableSize) => new(19, 0);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView is not null)
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null)
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (TextView is not { VisualLinesValid: true } view)
            return;

        var pen = new Pen(editor.LineNumbersForeground ?? editor.Foreground ?? Brushes.Gray, 1.5);
        foreach (var line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            if (!editor.HasGeneratedAssembly(number))
                continue;

            var y = line.VisualTop - view.VerticalOffset + line.TextLines[0].Height / 2;
            if (editor.IsAssemblyExpanded(number))
            {
                context.DrawLine(pen, new Point(5, y - 2), new Point(9, y + 2));
                context.DrawLine(pen, new Point(9, y + 2), new Point(13, y - 2));
            }
            else
            {
                context.DrawLine(pen, new Point(7, y - 4), new Point(11, y));
                context.DrawLine(pen, new Point(11, y), new Point(7, y + 4));
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            TextView is not { VisualLinesValid: true } view)
            return;

        var y = e.GetPosition(this).Y + view.VerticalOffset;
        var line = view.GetVisualLineFromVisualTop(y);
        if (line is null || y >= line.VisualTop + line.TextLines[0].Height)
            return;

        e.Handled = editor.ToggleGeneratedAssembly(line.FirstDocumentLine.LineNumber);
    }
}

internal sealed class GeneratedAssemblyRows(ExecutionListingEditor editor) : VisualLineElementGenerator
{
    public override int GetFirstInterestedOffset(int startOffset)
    {
        var line = CurrentContext.VisualLine.FirstDocumentLine;
        return line.EndOffset >= startOffset && line.Length <= VisualLine.LENGTH_LIMIT &&
            editor.IsAssemblyExpanded(line.LineNumber) ? line.EndOffset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var line = CurrentContext.VisualLine.FirstDocumentLine;
        var text = editor.GetExpandedAssembly(line.LineNumber);
        return text is null ? null : new PreviewElement(text, editor.LineNumbersForeground ?? editor.Foreground ?? Brushes.Gray);
    }

    private sealed class PreviewElement(string text, IBrush brush) : VisualLineElement(text.Length, 0)
    {
        public override bool HandlesLineBorders => true;

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            var offset = startVisualColumn - VisualColumn;
            if (text[offset] == '\n')
                return new TextEndOfLine(1);
            var end = text.IndexOf('\n', offset);
            TextRunProperties.SetForegroundBrush(brush);
            return new TextCharacters(text.AsMemory(offset, (end < 0 ? text.Length : end) - offset), TextRunProperties);
        }

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) =>
            direction == LogicalDirection.Forward && visualColumn < VisualColumn ||
            direction == LogicalDirection.Backward && visualColumn > VisualColumn ? VisualColumn : -1;
    }
}
