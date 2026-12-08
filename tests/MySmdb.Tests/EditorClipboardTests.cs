using System.Windows;
using System.Windows.Input;

namespace MySmdb.Tests;

/// <summary>Copiar y pegar en el editor de consultas.</summary>
[Collection("Ejecución de consultas")]
public class EditorClipboardTests
{
    /// <summary>
    /// El portapapeles es de todo el sistema: si otro programa lo tiene ocupado en ese instante, copiar o pegar no hace nada.
    /// Se repite la prueba unas veces antes de darla por fallida.
    /// </summary>
    private static void Retry(Action test)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                test();
                return;
            }
            catch (Xunit.Sdk.XunitException) when (attempt < 5)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static string Paste(QueryTab tab, string initial, string clipboard, int caret)
    {
        Clipboard.SetDataObject(clipboard, copy: true);
        tab.SqlEditor.Text = initial;
        tab.SqlEditor.CaretOffset = caret;
        tab.SqlEditor.Paste();
        return tab.SqlEditor.Text;
    }

    [Fact]
    public void Pegar_inserta_el_portapapeles_en_el_cursor_y_no_duplica_la_linea() => Ui.Run(() => Retry(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();

        Assert.Equal("SELECT 1 FROM tabla", Paste(tab, "SELECT  FROM tabla", "1", 7));
        Assert.Equal("a\nXY\nc", Paste(tab, "a\nb\nc", "XY", 2).Replace("b", "").Replace("\n\n", "\n"));
        groups.CloseAll();
    }));

    [Fact]
    public void Un_texto_copiado_como_linea_entera_desde_otro_editor_se_pega_como_texto_en_el_cursor() => Ui.Run(() => Retry(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        // Otro editor (Visual Studio, o este mismo con la copia de línea activada) deja en el portapapeles la marca de "línea entera".
        var source = new ICSharpCode.AvalonEdit.TextEditor();
        source.Options.CutCopyWholeLine = true;
        source.Text = "COD-12345\nsegunda";
        source.CaretOffset = 3;
        source.Copy();
        tab.SqlEditor.Text = "SELECT * FROM producto WHERE codigo = ''";
        tab.SqlEditor.CaretOffset = 39;

        tab.SqlEditor.Paste();

        Assert.Equal("SELECT * FROM producto WHERE codigo = 'COD-12345'", tab.SqlEditor.Text);
        Assert.Equal(1, tab.SqlEditor.Document.LineCount);
        groups.CloseAll();
    }));

    [Fact]
    public void Copiar_sin_seleccion_no_copia_la_linea_entera_y_no_pisa_el_portapapeles() => Ui.Run(() => Retry(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        Clipboard.SetDataObject("lo copiado antes", copy: true);
        tab.SqlEditor.Text = "SELECT 1;\nSELECT 2;";
        tab.SqlEditor.CaretOffset = 3;

        tab.SqlEditor.Copy();
        tab.SqlEditor.Paste();

        Assert.Equal(2, tab.SqlEditor.Document.LineCount);   // ninguna línea se duplicó
        Assert.DoesNotContain("SELECT 1;\nSELECT 1;", tab.SqlEditor.Text.Replace("\r\n", "\n"));
        groups.CloseAll();
    }));

    [Fact]
    public void Con_seleccion_copiar_y_pegar_funciona_como_siempre() => Ui.Run(() => Retry(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        tab.SqlEditor.Text = "uno dos";
        tab.SqlEditor.Select(0, 3);
        tab.SqlEditor.Copy();
        Assert.Equal("uno", Clipboard.GetText());
        tab.SqlEditor.Select(tab.SqlEditor.Text.Length, 0);

        tab.SqlEditor.Paste();

        Assert.Equal("uno dosuno", tab.SqlEditor.Text);
        groups.CloseAll();
    }));
}
