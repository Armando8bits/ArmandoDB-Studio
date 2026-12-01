using System.Text.Json;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>Recuperar los grupos al volver a abrir, también con lo guardado incompleto, viejo o dañado.</summary>
[Collection("Ejecución de consultas")]
public class SessionGroupRestoreTests
{
    /// <summary>Una conexión con nombre irrepetible: así su sesión guardada es solo de la prueba.</summary>
    private static ConnectionProfile Unique(SqliteDb db) =>
        new() { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = "restaurar-" + Guid.NewGuid().ToString("N")[..8] };

    private static SavedSessionGroup Saved(string id, string name = "Reporte", int color = 1, bool collapsed = false) =>
        new() { Id = id, Name = name, Color = color, Collapsed = collapsed };

    private static SessionTab Unsaved(string text, SavedSessionGroup? group, int pane = 0) =>
        new() { Text = text, SessionGroup = group, Group = pane, Database = "main" };

    private static Groups Restore(ConnectionProfile profile, params SessionTab[] tabs)
    {
        SessionStore.Save(new Dictionary<string, List<SessionTab>> { [profile.Name] = tabs.ToList() });
        var groups = new Groups(profile);
        groups.Main.Call("RestoreSession", profile, "main", null);
        return groups;
    }

    [Fact]
    public void Un_grupo_guardado_con_datos_danados_no_impide_abrir_las_pestanas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = Restore(Unique(db),
            Unsaved("SELECT 1;", new SavedSessionGroup { Id = null!, Name = null!, Color = 3 }),     // sin identificador: suelta
            Unsaved("SELECT 2;", Saved("", "Sin id")),
            Unsaved("SELECT 3;", new SavedSessionGroup { Id = "aaa", Name = null!, Color = 99 }),   // sin nombre y color imposible
            Unsaved("SELECT 4;", Saved("bbb", "   ", -4)),
            Unsaved("SELECT 5;", null));

        var tabs = groups.Main.Tabs;
        Assert.Equal(5, tabs.Count);
        Assert.Equal(new[] { false, false, true, true, false }, tabs.Select(t => t.Group != null));
        foreach (var group in new[] { tabs[2].Group!, tabs[3].Group! })
        {
            Assert.False(string.IsNullOrWhiteSpace(group.Name));
            Assert.InRange(group.Color, 0, SessionGroup.ColorNames.Length - 1);
        }
        Assert.NotEqual(tabs[2].Group!.Name, tabs[3].Group!.Name);
        // Los menús y la creación de otro grupo funcionan con lo recuperado.
        groups.Main.Call("FillSessionMenu", new MenuItem(), groups.Entry(tabs[0]));
        Assert.NotNull(groups.Create(tabs[0]));
        groups.CloseAll();
    });

    [Fact]
    public void Una_sesion_con_rutas_nulas_o_pestanas_nulas_no_impide_abrir_las_demas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var profile = Unique(db);
        File.WriteAllText(Path.Combine(App.DataFolder, "sessions.json"), $$"""
            { "{{profile.Name}}": [ null, { "Path": null, "Text": "SELECT 1;", "Database": "main" }, { "Text": "SELECT 2;" }, { "Path": "", "Text": "SELECT 3;" } ] }
            """);
        var groups = new Groups(profile);

        groups.Main.Call("RestoreSession", profile, "main", null);

        Assert.Equal(new[] { "SELECT 1;", "SELECT 2;", "SELECT 3;" }, groups.Main.Tabs.Select(t => t.SqlEditor.Text).ToArray());
        groups.CloseAll();
    });

    [Fact]
    public void Lo_guardado_por_una_version_sin_grupos_se_abre_suelto() => Ui.Run(() =>
    {
        var old = JsonSerializer.Deserialize<SessionTab>("""{ "Path": "", "Text": "SELECT 1;", "Pinned": true, "Group": 0 }""")!;
        Assert.Null(old.SessionGroup);

        using var db = new SqliteDb();
        var groups = Restore(Unique(db), old);
        var tab = Assert.Single(groups.Main.Tabs);
        Assert.Null(tab.Group);
        Assert.True(groups.Main.IsPinned(tab));
        groups.CloseAll();
    });

    [Fact]
    public void Una_pestana_guardada_anclada_y_agrupada_vuelve_agrupada_sin_anclar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var tab = Unsaved("SELECT 1;", Saved("aaa"));
        tab.Pinned = true;
        var groups = Restore(Unique(db), tab);

        var restored = Assert.Single(groups.Main.Tabs);
        Assert.NotNull(restored.Group);
        Assert.False(groups.Main.IsPinned(restored));
        groups.CloseAll();
    });

    [Fact]
    public void Si_falta_el_archivo_de_un_miembro_los_demas_vuelven_agrupados() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        string one = folder.File("uno.sql"), two = folder.File("dos.sql");
        File.WriteAllText(one, "SELECT 1;");
        File.WriteAllText(two, "SELECT 2;");
        var group = Saved("aaa");

        var groups = Restore(Unique(db),
            new SessionTab { Path = folder.File("borrado.sql"), SessionGroup = group },
            new SessionTab { Path = one, SessionGroup = group },
            new SessionTab { Path = two, SessionGroup = group });

        var tabs = groups.Main.Tabs;
        Assert.Equal(new[] { one, two }, tabs.Select(t => t.FilePath));
        Assert.Same(tabs[0].Group, tabs[1].Group);
        Assert.Equal(2, tabs[0].Session.Members.Count);
        groups.CloseAll();
    });

    [Fact]
    public void Un_grupo_plegado_que_es_lo_unico_vuelve_desplegado() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var group = Saved("aaa", collapsed: true);
        var groups = Restore(Unique(db), Unsaved("SELECT 1;", group), Unsaved("SELECT 2;", group));

        Assert.False(groups.Main.Tabs[0].Group!.Collapsed);
        Assert.All(groups.Main.Tabs, tab => Assert.True(groups.Main.IsShown(tab)));
        Assert.NotNull(groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Un_grupo_repartido_en_la_vista_dividida_vuelve_con_una_sola_sesion() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var group = Saved("aaa");
        var groups = Restore(Unique(db),
            Unsaved("SELECT 1;", group, pane: 0), Unsaved("SELECT 2;", null, pane: 0), Unsaved("SELECT 3;", group, pane: 1),
            Unsaved("SELECT 4;", group, pane: 7));   // un panel que no existe cuenta como el último

        var tabs = groups.Main.Tabs;
        var grouped = tabs.Where(t => t.Group != null).ToList();
        Assert.Equal(3, grouped.Count);
        Assert.Single(grouped.Select(t => t.Group).Distinct());
        Assert.Single(grouped.Select(t => t.Session).Distinct());
        groups.CloseAll();
    });

    [Fact]
    public void Restaurar_otra_vez_no_duplica_pestanas_ni_grupos() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        string one = folder.File("uno.sql"), two = folder.File("dos.sql");
        File.WriteAllText(one, "SELECT 1;");
        File.WriteAllText(two, "SELECT 2;");
        var profile = Unique(db);
        var group = Saved("aaa");
        var groups = Restore(profile, new SessionTab { Path = one, SessionGroup = group }, new SessionTab { Path = two, SessionGroup = group });
        var session = groups.Main.Tabs[0].Session;

        groups.Main.Call("RestoreSession", profile, "main", null);

        Assert.Equal(2, groups.Main.Tabs.Count);
        Assert.All(groups.Main.Tabs, tab => Assert.Same(session, tab.Session));
        Assert.Equal(2, session.Members.Count);
        groups.CloseAll();
    });

    [Fact]
    public void El_mismo_identificador_en_dos_conexiones_son_dos_grupos() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var otherDb = new SqliteDb();
        ConnectionProfile first = Unique(db), second = Unique(otherDb);
        SessionStore.Save(new Dictionary<string, List<SessionTab>>
        {
            [first.Name] = new() { Unsaved("SELECT 1;", Saved("aaa")) },
            [second.Name] = new() { Unsaved("SELECT 2;", Saved("aaa")) },
        });
        var groups = new Groups(first);
        groups.Main.AddConnection(second, "main");

        groups.Main.Call("RestoreSession", first, "main", null);
        groups.Main.Call("RestoreSession", second, "main", null);

        var tabs = groups.Main.Tabs;
        Assert.NotSame(tabs[0].Group, tabs[1].Group);
        Assert.NotSame(tabs[0].Session, tabs[1].Session);
        Assert.Equal(new[] { first, second }, tabs.Select(t => t.Session.Profile));
        groups.CloseAll();
    });

    [Fact]
    public void Salir_con_una_consulta_del_grupo_en_marcha_conserva_el_grupo() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var profile = Unique(db);
        var before = new Groups(profile);
        var first = before.NewTab();
        var group = before.Create(first);
        var second = before.NewTab();
        before.Add(second, group);
        second.SqlEditor.Document.Insert(0, "-- pendiente\n");
        var running = await Start(first);
        first.SqlEditor.Document.Insert(0, "-- larga\n");   // se sigue editando mientras ejecuta

        before.Main.Call("Window_Closing", null, new System.ComponentModel.CancelEventArgs());
        await running;
        Assert.Null(group.Session.Connection);

        var after = new Groups(profile);
        after.Main.Call("RestoreSession", profile, "main", null);
        var tabs = after.Main.Tabs;
        Assert.Equal(2, tabs.Count);
        Assert.NotNull(tabs[0].Group);
        Assert.Same(tabs[0].Group, tabs[1].Group);
        after.CloseAll();
    });
}
