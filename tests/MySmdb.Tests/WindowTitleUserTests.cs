using System.Windows;

namespace MySmdb.Tests;

/// <summary>El título de la ventana muestra la conexión de la pestaña activa y el usuario conectado.</summary>
[Collection("Ejecución de consultas")]
public class WindowTitleUserTests
{
    private static ConnectionProfile MySql(string alias, string user) =>
        new() { Kind = DbKind.MySql, Host = "servidor.local", Port = 3306, User = user, Alias = alias, Database = "app" };

    [Theory]
    [InlineData(DbKind.MySql, "ana", false, "ana")]
    [InlineData(DbKind.Sybase, "sa", false, "sa")]
    [InlineData(DbKind.SqlServer, "sa", false, "sa")]
    [InlineData(DbKind.SqlServer, "sa", true, "Windows")]
    [InlineData(DbKind.Sqlite, "root", false, null)]
    [InlineData(DbKind.MySql, "", false, null)]
    [InlineData(DbKind.MySql, "  ", false, null)]
    public void El_usuario_mostrado_segun_el_motor(DbKind kind, string user, bool integrated, string? expected)
    {
        var profile = new ConnectionProfile { Kind = kind, User = user, IntegratedSecurity = integrated, Alias = "x" };

        Assert.Equal(expected, profile.UserLabel);
    }

    [Fact]
    public void El_titulo_sigue_a_la_pestana_activa_con_su_usuario() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var plain = groups.NewTab();                              // SQLite: sin usuario
        var prod = groups.NewTab(MySql("produccion", "ana"), "app");
        var test = groups.NewTab(MySql("pruebas", "beto"), "app");

        groups.Select(prod);
        Assert.Contains("produccion (ana)", groups.Main.Window.Title);
        Assert.DoesNotContain("beto", groups.Main.Window.Title);

        groups.Select(test);
        Assert.Contains("pruebas (beto)", groups.Main.Window.Title);
        Assert.DoesNotContain("ana", groups.Main.Window.Title);

        groups.Select(plain);
        Assert.Contains(" - prueba - ", groups.Main.Window.Title);
        Assert.DoesNotContain("(", groups.Main.Window.Title);
        groups.CloseAll();
    });

    [Fact]
    public void La_ventana_flotante_tambien_muestra_el_usuario_de_su_pestana() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(MySql("produccion", "ana"), "app");
        groups.Main.Call("MoveToArea", groups.Entry(b), null);

        var area = groups.Main.AreaNamed("Ventana 2");
        var window = (Window)area.GetType().GetProperty("Window")!.GetValue(area)!;

        Assert.Contains("produccion (ana)", window.Title);
        Assert.DoesNotContain("produccion", groups.Main.Window.Title);
        groups.CloseAll();
    });
}
