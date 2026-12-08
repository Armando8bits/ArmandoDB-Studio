using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;

namespace MySmdb.Tests;

/// <summary>El panel de mensajes: "Consulta OK" en verde (solo eso), las líneas de error en rojo, lo demás normal.</summary>
[Collection("Ejecución de consultas")]
public class MessageColorsTests
{
    /// <summary>Colores de primer plano, en orden, de los tramos de la línea indicada (1 = primera).</summary>
    private static List<(string Text, Brush? Brush)> Runs(string text, int lineNumber)
    {
        var editor = new TextEditor { Text = text, FontFamily = new FontFamily("Consolas"), FontSize = 12 };
        editor.TextArea.TextView.LineTransformers.Add(new ErrorLineColorizer());
        var window = new Window { Content = editor, Width = 900, Height = 300 };   // sin mostrar: basta para tener plantilla y diseño
        window.Measure(new Size(900, 300));
        window.Arrange(new Rect(0, 0, 900, 300));
        window.UpdateLayout();
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var line = view.GetOrConstructVisualLine(view.Document.GetLineByNumber(lineNumber));
        return line.Elements
            .Where(e => e.VisualLength > 0)
            .Select(e => (text.Substring(line.FirstDocumentLine.Offset + e.RelativeTextOffset, e.DocumentLength), e.TextRunProperties?.ForegroundBrush))
            .ToList();
    }

    private static Brush? Ok => Theme.Brush("Brush.OkText");
    private static Brush? Err => Theme.Brush("Brush.ErrorText");

    private static string Color(Brush? b) => ((SolidColorBrush)b!).Color.ToString();

    [Fact]
    public void Consulta_OK_va_en_verde_y_el_resto_de_la_linea_en_color_normal() => Ui.Run(() =>
    {
        var runs = Runs("Consulta OK, 3 filas afectadas (0.01 s)\nsiguiente", 1);

        var green = runs.Where(r => r.Brush != null && Color(r.Brush) == Color(Ok)).ToList();
        Assert.Equal("Consulta OK", string.Concat(green.Select(r => r.Text)));
        Assert.Contains(runs, r => r.Text.Contains("3 filas") && (r.Brush == null || Color(r.Brush) != Color(Ok)));
    });

    [Fact]
    public void Una_linea_de_error_va_entera_en_rojo() => Ui.Run(() =>
    {
        var runs = Runs("Consulta OK (0.01 s)\nError 1064, línea 2: sintaxis", 2);

        Assert.All(runs, r => Assert.Equal(Color(Err), Color(r.Brush)));
        Assert.Equal("Error 1064, línea 2: sintaxis", string.Concat(runs.Select(r => r.Text)));
    });

    [Fact]
    public void Otras_lineas_no_se_pintan_ni_aunque_contengan_las_palabras() => Ui.Run(() =>
    {
        var runs = Runs("5 filas en el conjunto\nlo dijo: Consulta OK y Error", 2);

        Assert.DoesNotContain(runs, r => r.Brush != null && (Color(r.Brush) == Color(Ok) || Color(r.Brush) == Color(Err)));
    });
}
