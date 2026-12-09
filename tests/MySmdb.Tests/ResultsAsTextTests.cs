using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit;

namespace MySmdb.Tests;

/// <summary>Ver todos los resultados como texto en un solo cuadro (para copiarlos de una vez) y volver a las cuadrículas.</summary>
[Collection("Ejecución de consultas")]
public class ResultsAsTextTests
{
    private static ResultSet Set(string[] columns, params object?[][] rows)
    {
        var set = new ResultSet { Columns = columns };
        set.Rows.AddRange(rows);
        return set;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    [Fact]
    public void Un_resultado_sale_con_columnas_separadas_por_tabuladores_y_total()
    {
        var text = ResultText.Format(new[] { Set(new[] { "id", "nombre" }, new object?[] { 1, "Ana" }, new object?[] { 20, "Beto" }) });

        Assert.Equal(new[] { "id	nombre", "1	Ana", "20	Beto", "", "(2 filas)" }, Lines(text));
    }

    [Fact]
    public void Varios_resultados_van_uno_tras_otro_separados_por_una_linea_en_blanco()
    {
        var text = ResultText.Format(new[]
        {
            Set(new[] { "a" }, new object?[] { 1 }),
            Set(new[] { "b" }, new object?[] { "x" }, new object?[] { "y" }),
        });

        Assert.Equal(new[] { "a", "1", "", "(1 fila)", "", "b", "x", "y", "", "(2 filas)" }, Lines(text));
    }

    [Fact]
    public void Nulos_saltos_de_linea_y_tabuladores_no_rompen_las_filas()
    {
        var text = ResultText.Format(new[] { Set(new[] { "c", "d" }, new object?[] { null, "uno\r\ndos\ttres" }) });

        Assert.Equal(new[] { "c	d", "NULL	uno dos tres", "", "(1 fila)" }, Lines(text));
    }

    [Fact]
    public void Sin_filas_muestra_solo_los_encabezados_y_cero_filas_y_un_truncado_se_avisa()
    {
        var empty = Set(new[] { "id" });
        var cut = Set(new[] { "id" }, new object?[] { 1 });
        cut.Truncated = true;

        Assert.Equal(new[] { "id", "", "(0 filas)" }, Lines(ResultText.Format(new[] { empty })));
        Assert.Contains("se truncó", ResultText.Format(new[] { cut }));
        Assert.Equal("", ResultText.Format(Array.Empty<ResultSet>()));
    }

    [Fact]
    public void Una_fila_mas_corta_que_las_columnas_no_falla()
    {
        var text = ResultText.Format(new[] { Set(new[] { "a", "b" }, new object?[] { 1 }) });

        Assert.Equal(new[] { "a	b", "1	NULL", "", "(1 fila)" }, Lines(text));
    }

    private static object Field(QueryTab tab, string name) =>
        typeof(QueryTab).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;

    [Fact]
    public void Alternar_cambia_entre_cuadriculas_y_un_solo_texto_con_todos_los_resultados() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var owner = Ui.HiddenOwner();
        var tab = new QueryTab(db.Profile, "main", "C.sql");
        owner.Content = tab;
        tab.SetText("SELECT 1 AS uno; SELECT 'dos' AS segundo;");
        await tab.ExecuteAsync();
        await Ui.Settle();
        var host = (ContentControl)Field(tab, "ResultsHost");
        Assert.IsNotType<TextEditor>(host.Content);
        Assert.Equal(2, ((System.Collections.ICollection)Field(tab, "_grids")).Count);

        tab.ToggleResultsAsText();
        var text = Assert.IsType<TextEditor>(host.Content);
        Assert.Contains("uno", text.Text);
        Assert.Contains("segundo", text.Text);
        Assert.Contains("dos", text.Text);
        Assert.True(tab.ResultsAsText);
        Assert.Equal("Ver cuadrículas", ((Button)Field(tab, "ResultsViewButton")).Content);

        tab.ToggleResultsAsText();
        Assert.False(tab.ResultsAsText);
        Assert.IsNotType<TextEditor>(host.Content);
        Assert.Equal("Ver como texto", ((Button)Field(tab, "ResultsViewButton")).Content);

        // El modo se mantiene con resultados nuevos.
        tab.ToggleResultsAsText();
        tab.SetText("SELECT 7 AS siete;");
        await tab.ExecuteAsync();
        await Ui.Settle();
        Assert.Contains("siete", Assert.IsType<TextEditor>(host.Content).Text);
        tab.Close();
    });
}
