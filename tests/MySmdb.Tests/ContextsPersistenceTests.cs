using System.IO;
using System.Reflection;

namespace MySmdb.Tests;

/// <summary>Recordar los contextos y las pestañas de cada uno, también con lo guardado viejo, incompleto o dañado.</summary>
[Collection("Ejecución de consultas")]
public class ContextsPersistenceTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static object Get(object target, string name) =>
        (target.GetType().GetProperty(name, Any)?.GetValue(target) ?? target.GetType().GetField(name, Any)?.GetValue(target))!;

    private static ConnectionProfile Unique(SqliteDb db) =>
        new() { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = "contextos-" + Guid.NewGuid().ToString("N")[..8] };

    private static SessionTab Unsaved(string text, string? context, int pane = 0) =>
        new() { Text = text, Context = context, Group = pane, Database = "main" };

    private static Groups Restore(ConnectionProfile profile, params SessionTab[] tabs)
    {
        SessionStore.Save(new Dictionary<string, List<SessionTab>> { [profile.Name] = tabs.ToList() });
        var groups = new Groups(profile);
        groups.Main.Call("RestoreSession", profile, "main", null);
        return groups;
    }

    private static string ActiveName(Groups groups) => (string)Get(Get(groups.Main.Window, "_activeContext"), "Name");
    private static string ContextOf(Groups groups, QueryTab tab) => (string)Get(Get(groups.Main.AreaOfTab(tab), "Context"), "Name");
    private static List<object> Contexts(Groups groups) => ((System.Collections.IEnumerable)Get(groups.Main.Window, "_contexts")).Cast<object>().ToList();
    private static List<string> Names(Groups groups) => Contexts(groups).Select(c => (string)Get(c, "Name")).ToList();
    private static object Create(Groups groups, string name, int color = 0) => groups.Main.Call("CreateContext", name, color)!;

    // ---------- Pestañas de cada contexto ----------

    [Fact]
    public void Cada_pestana_vuelve_a_su_contexto_y_se_sigue_en_el_que_se_estaba() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = Restore(Unique(db),
            Unsaved("SELECT 1;", null), Unsaved("SELECT 2;", "Tema A"), Unsaved("SELECT 3;", "Tema B"), Unsaved("SELECT 4;", "Tema A"));

        var tabs = groups.Main.Tabs;
        Assert.Equal(new[] { "General", "Tema A", "Tema B", "Tema A" }, tabs.Select(t => ContextOf(groups, t)));
        Assert.Equal(new[] { "General", "Tema A", "Tema B" }, Names(groups));   // los contextos que faltaban se crean
        Assert.Equal("General", ActiveName(groups));
        groups.CloseAll();
    });

    [Theory]
    [InlineData("tema a")]
    [InlineData("  Tema A ")]
    public void El_nombre_del_contexto_se_reconoce_sin_importar_mayusculas_ni_espacios(string saved) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        Create(groups, "Tema A");
        var profile = Unique(db);
        SessionStore.Save(new Dictionary<string, List<SessionTab>> { [profile.Name] = new() { Unsaved("SELECT 1;", saved) } });

        groups.Main.Call("RestoreSession", profile, "main", null);

        Assert.Equal(new[] { "General", "Tema A" }, Names(groups));
        Assert.Equal("Tema A", ContextOf(groups, Assert.Single(groups.Main.Tabs)));
        groups.CloseAll();
    });

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Un_contexto_vacio_o_en_blanco_es_General(string saved) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = Restore(Unique(db), Unsaved("SELECT 1;", saved));

        Assert.Equal("General", ContextOf(groups, Assert.Single(groups.Main.Tabs)));
        Assert.Single(Contexts(groups));
        groups.CloseAll();
    });

    [Fact]
    public void Lo_guardado_por_una_version_sin_contextos_vuelve_a_General() => Ui.Run(() =>
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<SessionTab>("""{ "Path": "", "Text": "SELECT 1;", "Group": 0 }""")!;
        Assert.Null(old.Context);

        using var db = new SqliteDb();
        var groups = Restore(Unique(db), old);

        Assert.Equal("General", ContextOf(groups, Assert.Single(groups.Main.Tabs)));
        groups.CloseAll();
    });

    [Fact]
    public void Restaurar_con_la_vista_dividida_en_otro_contexto_respeta_el_panel_de_ese_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = Restore(Unique(db), Unsaved("SELECT 1;", "Tema A", pane: 0), Unsaved("SELECT 2;", "Tema A", pane: 1));

        var tabs = groups.Main.Tabs;
        Assert.Equal(new[] { "Tema A", "Tema A" }, tabs.Select(t => ContextOf(groups, t)));
        var area = groups.Main.AreaOfTab(tabs[0]);
        Assert.Same(area, groups.Main.AreaOfTab(tabs[1]));
        Assert.Equal(2, ((System.Collections.IList)Get(area, "Groups")).Count);
        // General no se dividió por eso.
        var general = Contexts(groups).Single(c => (bool)Get(c, "IsDefault"));
        Assert.Single((System.Collections.IList)Get(Get(general, "Main"), "Groups"));
        groups.CloseAll();
    });

    [Fact]
    public void Al_guardar_cada_pestana_lleva_el_nombre_de_su_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var profile = Unique(db);
        var groups = new Groups(profile);
        groups.Main.AddConnection(profile, "main");
        QueryTab general = groups.NewTab(profile, "main");
        var tema = Create(groups, "Tema A");
        groups.Main.Call("SwitchContext", tema);
        QueryTab inTema = groups.NewTab(profile, "main");
        general.SqlEditor.Document.Insert(0, "SELECT 1;");
        inTema.SqlEditor.Document.Insert(0, "SELECT 2;");

        groups.Main.Call("SaveSessions", true);

        var saved = SessionStore.Load(profile.Name);
        Assert.Equal(new[] { null, "Tema A" }, saved.OrderBy(t => t.Text).Select(t => t.Context));
        groups.CloseAll();
    });

    // ---------- Los contextos mismos ----------

    [Fact]
    public void Los_contextos_su_color_el_nombre_de_General_y_el_activo_se_recuperan() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var first = new Groups(db.Profile);
        Get(Contexts(first).Single(), "Name");
        first.Main.Call("RenameContext", Contexts(first).Single(), "Principal");
        var tema = Create(first, "Tema A", 3);
        Create(first, "Tema B", 5);
        first.Main.Call("SwitchContext", tema);
        var saved = (SavedContexts)first.Main.Call("CollectContexts")!;
        first.CloseAll();

        var second = new Groups(db.Profile);
        second.Main.Call("RestoreContexts", saved);

        Assert.Equal(new[] { "Principal", "Tema A", "Tema B" }, Names(second));
        Assert.Equal(new[] { 0, 3, 5 }, Contexts(second).Select(c => (int)Get(c, "Color")));
        Assert.Equal("Tema A", ActiveName(second));
        Assert.True((bool)Get(Contexts(second)[0], "IsDefault"));
        second.CloseAll();
    });

    [Fact]
    public void Restaurar_contextos_con_activo_desconocido_o_nombres_repetidos_no_falla() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var saved = new SavedContexts
        {
            Active = "no existe",
            Contexts =
            {
                new SavedContext { Name = "Tema A", Color = 2 },
                new SavedContext { Name = "tema a", Color = 4 },        // repetido
                new SavedContext { Name = "General", IsDefault = true, Color = 1 },
                new SavedContext { Name = "Tema A", IsDefault = false },
            },
        };

        groups.Main.Call("RestoreContexts", saved);

        Assert.Equal(new[] { "General", "Tema A" }, Names(groups));
        Assert.Equal("General", ActiveName(groups));
        Assert.Equal(1, (int)Get(Contexts(groups)[0], "Color"));
        groups.CloseAll();
    });

    [Fact]
    public void El_nombre_guardado_de_General_no_pisa_el_de_otro_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var saved = new SavedContexts
        {
            Contexts = { new SavedContext { Name = "Tema A" }, new SavedContext { Name = "tema a", IsDefault = true } },
        };

        groups.Main.Call("RestoreContexts", saved);

        Assert.Equal(new[] { "General", "Tema A" }, Names(groups));
        groups.CloseAll();
    });

    // ---------- El archivo ----------

    private static string TempFile(TempFolder folder) => folder.File("contextos.json");

    [Fact]
    public void Sin_archivo_no_hay_contextos_guardados() 
    {
        using var folder = new TempFolder();

        var loaded = ContextStore.Load(TempFile(folder));

        Assert.Empty(loaded.Contexts);
        Assert.Null(loaded.Active);
    }

    [Fact]
    public void Lo_guardado_se_lee_igual() 
    {
        using var folder = new TempFolder();
        var data = new SavedContexts
        {
            Active = "Tema A",
            Contexts = { new SavedContext { Name = "General", IsDefault = true, Color = 1 }, new SavedContext { Name = "Tema A", Color = 6 } },
        };

        ContextStore.Save(data, TempFile(folder));
        var loaded = ContextStore.Load(TempFile(folder));

        Assert.Equal("Tema A", loaded.Active);
        Assert.Equal(new[] { "General", "Tema A" }, loaded.Contexts.Select(c => c.Name));
        Assert.Equal(new[] { 1, 6 }, loaded.Contexts.Select(c => c.Color));
        Assert.True(loaded.Contexts[0].IsDefault);
    }

    [Theory]
    [InlineData("{ esto no es json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("")]
    public void Un_archivo_danado_se_aparta_y_se_empieza_de_cero(string content)
    {
        using var folder = new TempFolder();
        File.WriteAllText(TempFile(folder), content);

        var loaded = ContextStore.Load(TempFile(folder));

        Assert.Empty(loaded.Contexts);
        if (content.Length > 0) Assert.Single(Directory.GetFiles(folder.Path, "*corrupto*"));
    }

    [Fact]
    public void Se_descartan_los_contextos_sin_nombre_o_repetidos_y_se_corrige_el_color()
    {
        using var folder = new TempFolder();
        File.WriteAllText(TempFile(folder), """
            { "Active": null, "Contexts": [ null, { "Name": "" }, { "Name": "   " }, { "Name": "A", "Color": 99 }, { "Name": "a", "Color": 2 }, { "Name": " B ", "Color": -5 }, { "Color": 3 } ] }
            """);

        var loaded = ContextStore.Load(TempFile(folder));

        Assert.Equal(new[] { "A", "B" }, loaded.Contexts.Select(c => c.Name));
        Assert.Equal(new[] { SessionGroup.ColorNames.Length - 1, 0 }, loaded.Contexts.Select(c => c.Color));
    }

    [Fact]
    public void Con_el_archivo_en_uso_por_otro_programa_no_se_escribe_encima()
    {
        using var folder = new TempFolder();
        string path = TempFile(folder);
        ContextStore.Save(new SavedContexts { Contexts = { new SavedContext { Name = "Original" } } }, path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            ContextStore.Save(new SavedContexts { Contexts = { new SavedContext { Name = "Nuevo" } } }, path);

        Assert.Equal("Original", Assert.Single(ContextStore.Load(path).Contexts).Name);
    }
}
