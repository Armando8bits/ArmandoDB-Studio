using System.Windows;

namespace MySmdb.Tests;

/// <summary>Recordar la disposición: tamaño de la ventana y reparto de cada pestaña.</summary>
public class LayoutTests
{
    private static readonly Rect OneScreen = new(0, 0, 1920, 1080);

    [Fact]
    public void Una_ventana_guardada_que_cabe_se_restaura_tal_cual()
    {
        Assert.Equal(new Rect(100, 50, 1200, 800), WindowPlacement.Fit(new double[] { 100, 50, 1200, 800 }, OneScreen));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(new double[] { 100, 100 })]                          // incompleto
    [InlineData(new double[] { 100, 100, 200, 150 })]                // demasiado pequeña
    [InlineData(new double[] { 2500, 100, 1200, 800 })]              // en un monitor que ya no está
    [InlineData(new double[] { 1880, 100, 1200, 800 })]              // casi toda fuera: no se podría agarrar
    [InlineData(new double[] { double.NaN, 100, 1200, 800 })]
    public void Si_no_cabe_o_no_es_valida_no_se_usa(double[]? bounds)
    {
        Assert.Null(WindowPlacement.Fit(bounds, OneScreen));
    }

    [Fact]
    public void Mas_grande_que_la_pantalla_se_ajusta_y_la_barra_de_titulo_queda_a_la_vista()
    {
        Assert.Equal(new Rect(0, 0, 1920, 1080), WindowPlacement.Fit(new double[] { 0, -40, 2400, 1300 }, OneScreen));
    }

    [Fact]
    public void Con_dos_monitores_vale_cualquiera_de_los_dos()
    {
        var two = new Rect(-1920, 0, 3840, 1080);   // un monitor a la izquierda del principal
        Assert.Equal(new Rect(-1800, 100, 1200, 800), WindowPlacement.Fit(new double[] { -1800, 100, 1200, 800 }, two));
    }

    [Fact]
    public void El_reparto_y_el_panel_de_resultados_de_cada_pestana_vuelven_al_restaurar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var profile = new ConnectionProfile { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = "disposicion-" + Guid.NewGuid().ToString("N")[..8] };
        using var folder = new TempFolder();
        string first = folder.File("a.sql"), second = folder.File("b.sql");
        File.WriteAllText(first, "SELECT 1;");
        File.WriteAllText(second, "SELECT 2;");

        var before = new MainWindowHarness();
        before.AddConnection(profile, "main");
        var a = (QueryTab)before.Call("AddTab", profile, "main", null)!;
        a.LoadFile(first);
        a.ApplyEditorShare(0.3);
        a.SetResultsPane(QueryTab.ResultsPaneState.Minimized);
        var b = (QueryTab)before.Call("AddTab", profile, "main", null)!;
        b.LoadFile(second);
        b.ApplyEditorShare(0.75);
        before.Call("SaveSessions", false);
        foreach (var tab in before.Tabs) tab.Close();

        var after = new MainWindowHarness();
        after.AddConnection(profile, "main");
        after.Call("RestoreSession", profile, "main", null);
        var restored = after.Tabs;
        Assert.Equal((QueryTab.ResultsPaneState.Minimized, 0.3), (restored[0].ResultsPane, Math.Round(restored[0].EditorShare, 2)));
        Assert.Equal((QueryTab.ResultsPaneState.Normal, 0.75), (restored[1].ResultsPane, Math.Round(restored[1].EditorShare, 2)));

        // Al volver a su estado normal, el panel minimizado recupera el reparto que tenía.
        restored[0].SetResultsPane(QueryTab.ResultsPaneState.Normal);
        Assert.Equal(0.3, Math.Round(restored[0].EditorShare, 2));
        foreach (var tab in restored) tab.Close();
    });

    [Fact]
    public void El_reparto_se_mantiene_entre_limites_razonables() => Ui.Run(() =>
    {
        var tab = new QueryTab(ConnectionProfile.Offline, null, "Consulta1.sql");
        tab.ApplyEditorShare(0.01);
        Assert.Equal(0.1, Math.Round(tab.EditorShare, 2));
        tab.ApplyEditorShare(double.NaN);
        Assert.Equal(0.5, Math.Round(tab.EditorShare, 2));
        tab.Close();
    });
}
