using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace MySmdb;

/// <summary>
/// Fondo bajo la sentencia que se está ejecutando con Ctrl+Intro: muestra qué se ejecuta sin tocar la selección
/// ni el cursor. El tramo se ancla al documento, así que acompaña al texto si se escribe mientras tanto.
/// </summary>
public sealed class StatementHighlighter : IBackgroundRenderer
{
    private readonly TextView _view;
    private TextSegment? _segment;

    public StatementHighlighter(TextView view)
    {
        _view = view;
        view.BackgroundRenderers.Add(this);
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Show(TextDocument document, int start, int length)
    {
        var segments = new TextSegmentCollection<TextSegment>(document);
        _segment = new TextSegment { StartOffset = start, Length = length };
        segments.Add(_segment);   // así se mueve con las ediciones del documento
        _view.InvalidateLayer(Layer);
    }

    public void Hide()
    {
        if (_segment == null) return;
        _segment = null;
        _view.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_segment is not { Length: > 0 } segment || textView.Document == null) return;
        var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2 };
        builder.AddSegment(textView, segment);
        if (builder.CreateGeometry() is not { } geometry) return;

        // El color de la selección del editor, más suave: se distingue de una selección de verdad.
        var brush = (Application.Current?.TryFindResource("Brush.EditorSelection") as SolidColorBrush)?.Color ?? Colors.SteelBlue;
        var fill = new SolidColorBrush(Color.FromArgb(70, brush.R, brush.G, brush.B));
        fill.Freeze();
        drawingContext.DrawGeometry(fill, null, geometry);
    }
}
