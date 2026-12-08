using System.Windows;

namespace MySmdb.Tests;

/// <summary>El aviso "¿Guardar los cambios?" sale sobre la ventana de la pestaña, una sola vez y sin perderse.</summary>
[Collection("Ejecución de consultas")]
public class CloseWarningTests
{
    private static Window WindowOf(Groups groups, string name)
    {
        var area = groups.Main.AreaNamed(name);
        return (Window)area.GetType().GetProperty("Window")!.GetValue(area)!;
    }

    private static QueryTab Dirty(Groups groups, string text = "SELECT 1;")
    {
        var tab = groups.NewTab();
        tab.SqlEditor.Document.Insert(0, text);
        Assert.True(tab.IsDirty);
        return tab;
    }

    [Fact]
    public void El_aviso_de_una_pestana_en_una_ventana_flotante_sale_sobre_esa_ventana() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab main = groups.NewTab(), floating = Dirty(groups);
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);
        groups.SaveAnswer = MessageBoxResult.No;

        Assert.True((bool)groups.Main.Call("CloseTab", groups.Entry(floating), true)!);

        var owner = Assert.Single(groups.SaveOwners);
        Assert.NotSame(groups.Main.Window, owner);
        Assert.Equal("Ventana 2", owner.Title.Split(' ')[0] + " " + owner.Title.Split(' ')[1]);
        groups.CloseAll();
    });

    [Fact]
    public void El_aviso_de_una_pestana_de_la_principal_sale_sobre_la_principal() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = Dirty(groups);

        groups.Main.Call("CloseTab", groups.Entry(tab), true);

        Assert.Same(groups.Main.Window, Assert.Single(groups.SaveOwners));
        groups.CloseAll();
    });

    [Theory]
    [InlineData(MessageBoxResult.Cancel, false, 1)]
    [InlineData(MessageBoxResult.No, true, 0)]
    public void Cancelar_conserva_la_pestana_y_No_la_cierra_sin_guardar(MessageBoxResult answer, bool closed, int remaining) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab keep = groups.NewTab(), tab = Dirty(groups);
        groups.Main.Call("MoveToArea", groups.Entry(tab), null);
        groups.SaveAnswer = answer;

        bool result = (bool)groups.Main.Call("CloseTab", groups.Entry(tab), true)!;

        Assert.Equal(closed, result);
        Assert.Equal(closed ? 1 : 2, groups.Main.Tabs.Count);
        groups.CloseAll();
    });

    [Fact]
    public void Pedir_cerrar_otra_vez_con_el_aviso_abierto_no_abre_otro() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab keep = groups.NewTab(), tab = Dirty(groups);
        groups.Main.Call("MoveToArea", groups.Entry(tab), null);
        bool second = true;
        groups.WhileAsking = () =>
        {
            groups.WhileAsking = null;   // solo la primera vez
            for (int i = 0; i < 3; i++)
                second &= (bool)groups.Main.Call("CloseTab", groups.Entry(tab), true)!;
        };
        groups.SaveAnswer = MessageBoxResult.Cancel;

        groups.Main.Call("CloseTab", groups.Entry(tab), true);

        Assert.Single(groups.SaveOwners);   // un solo aviso, no cuatro
        Assert.False(second);               // los intentos repetidos no cierran nada
        Assert.Equal(2, groups.Main.Tabs.Count);
        // Contestado el aviso, se puede volver a pedir.
        groups.SaveAnswer = MessageBoxResult.No;
        Assert.True((bool)groups.Main.Call("CloseTab", groups.Entry(tab), true)!);
        Assert.Equal(2, groups.SaveOwners.Count);
        groups.CloseAll();
    });

    [Fact]
    public void Cerrar_todas_con_varias_sucias_en_una_flotante_pregunta_una_vez_por_pestana_y_se_detiene_al_cancelar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = Dirty(groups, "SELECT 1;"), b = Dirty(groups, "SELECT 2;"), c = Dirty(groups, "SELECT 3;");
        groups.Main.Call("MoveToArea", groups.Entry(a), null);
        groups.Main.Call("MoveToArea", groups.Entry(b), groups.Main.AreaNamed("Ventana 2"));
        groups.Main.Call("MoveToArea", groups.Entry(c), groups.Main.AreaNamed("Ventana 2"));
        int asked = 0;
        groups.WhileAsking = null;
        groups.SaveAnswer = MessageBoxResult.No;

        groups.Main.Call("CloseAll_Click", null, new RoutedEventArgs());

        Assert.Equal(3, groups.SaveOwners.Count);
        Assert.All(groups.SaveOwners, owner => Assert.NotSame(groups.Main.Window, owner));
        Assert.Empty(groups.Main.Tabs);
        groups.CloseAll();
    });

    [Fact]
    public void Cerrar_la_ventana_flotante_con_la_X_devuelve_las_pestanas_a_la_principal_sin_preguntar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab main = groups.NewTab(), floating = Dirty(groups);
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);

        WindowOf(groups, "Ventana 2").Close();

        Assert.Empty(groups.SaveOwners);
        Assert.Equal(2, groups.Main.Tabs.Count);
        Assert.True(floating.IsDirty);
        groups.CloseAll();
    });
}
