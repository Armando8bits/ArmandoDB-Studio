using System.Reflection;
using ICSharpCode.AvalonEdit;

namespace MySmdb.Tests;

/// <summary>Grupos de sesión: las pestañas de un grupo comparten conexión y, con ella, sus tablas temporales.</summary>
[Collection("Ejecución de consultas")]   // cambian ajustes comunes de ejecución: no en paralelo
public class SessionGroupTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Una consulta que tarda hasta que se cancele.</summary>
    private const string Endless = "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 500000000) SELECT COUNT(*) FROM c;";

    /// <summary>La ventana principal con una conexión y las preguntas contestadas por la prueba.</summary>
    private sealed class Groups
    {
        public MainWindowHarness Main { get; } = new();
        public List<string> Questions { get; } = new();
        public bool Answer { get; set; } = true;
        private readonly ConnectionProfile _profile;

        public Groups(ConnectionProfile profile)
        {
            _profile = profile;
            Main.AddConnection(profile, profile.Database ?? "main");
            typeof(MainWindow).GetField("_confirmSession", Private)!.SetValue(Main.Window,
                (Func<string, bool>)(question => { Questions.Add(question); return Answer; }));
        }

        public QueryTab NewTab(string? database = null) => (QueryTab)Main.Call("AddTab", _profile, database ?? _profile.Database ?? "main", null)!;
        public object Entry(QueryTab tab) => Main.Entry(tab);
        public SessionGroup Create(QueryTab tab) => (SessionGroup)Main.Call("CreateSessionGroup", Entry(tab))!;
        public void Add(QueryTab tab, SessionGroup group) => Main.Call("AddToSessionGroup", Entry(tab), group);
        public void Remove(QueryTab tab) => Main.Call("RemoveFromSessionGroup", Entry(tab));
        public void CloseAll()
        {
            foreach (var tab in Main.Tabs) { tab.Cancel(); tab.Close(); }
        }
    }

    private static async Task<string> Run(QueryTab tab, string sql)
    {
        tab.SetText(sql);
        await tab.ExecuteAsync();
        return tab.StatusText;
    }

    private static string MessagesOf(QueryTab tab) => ((TextEditor)typeof(QueryTab).GetField("Messages", Private)!.GetValue(tab)!).Text;

    private const string Ok = "Consulta ejecutada correctamente.", Failed = "Consulta finalizada con errores.";

    [Fact]
    public void Una_tabla_temporal_se_ve_desde_las_pestanas_de_su_grupo_y_no_desde_las_demas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var creator = groups.NewTab();
        Assert.Equal(Ok, await Run(creator, "CREATE TEMP TABLE resumen (n INTEGER); INSERT INTO resumen VALUES (1), (2);"));

        // El grupo nace con la sesión de la pestaña: lo ya creado se conserva. Quien se añade lo ve.
        var group = groups.Create(creator);
        var reader = groups.NewTab();
        groups.Add(reader, group);
        var alone = groups.NewTab();

        Assert.Equal(Ok, await Run(reader, "SELECT * FROM resumen;"));
        Assert.Equal(2, reader.RowCount);
        Assert.Equal(Failed, await Run(alone, "SELECT * FROM resumen;"));
        Assert.Empty(groups.Questions);   // ninguna pestaña tenía una sesión que perder
        groups.CloseAll();
    });

    [Fact]
    public void Con_la_sesion_ocupada_no_se_ejecuta_y_cancelar_no_la_pierde() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        await Run(first, "CREATE TEMP TABLE marca (n INTEGER);");
        var group = groups.Create(first);
        var second = groups.NewTab();
        groups.Add(second, group);

        first.SetText(Endless);
        var running = first.ExecuteAsync();
        await Task.Delay(300);

        Assert.Equal("Sesión ocupada.", await Run(second, "SELECT * FROM marca;"));
        Assert.Contains($"ocupada por \"{first.Title}\"", MessagesOf(second));
        Assert.False(second.IsRunning);
        await second.ExplainAsync();
        Assert.Equal("Sesión ocupada.", second.StatusText);
        second.Cancel();   // no es suya: no cancela la de la otra
        await Task.Delay(200);
        Assert.True(first.IsRunning);

        first.Cancel();
        await running;
        Assert.Equal(Ok, await Run(second, "SELECT * FROM marca;"));
        groups.CloseAll();
    });

    [Fact]
    public void Cerrar_una_pestana_aunque_este_ejecutando_deja_la_sesion_a_las_demas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        await Run(first, "CREATE TEMP TABLE marca (n INTEGER);");
        var group = groups.Create(first);
        var second = groups.NewTab();
        groups.Add(second, group);

        first.SetText(Endless);
        var running = first.ExecuteAsync();
        await Task.Delay(300);
        groups.Main.Call("CloseTab", groups.Entry(first), false);
        await running;

        Assert.Equal(Ok, await Run(second, "SELECT * FROM marca;"));
        Assert.Same(group.Session, second.Session);
        Assert.Single(group.Session.Members);
        groups.CloseAll();
    });

    [Fact]
    public void Quitar_una_pestana_le_da_otra_sesion_salvo_que_sea_la_unica() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        await Run(first, "CREATE TEMP TABLE marca (n INTEGER);");
        var group = groups.Create(first);
        var second = groups.NewTab();
        groups.Add(second, group);

        // Si se responde que no, sigue en el grupo.
        groups.Answer = false;
        groups.Remove(second);
        Assert.Same(group, second.Group);

        groups.Answer = true;
        groups.Remove(second);
        Assert.Null(second.Group);
        Assert.Equal(Failed, await Run(second, "SELECT * FROM marca;"));

        // La que quedaba sola se lleva la sesión, sin preguntar.
        int asked = groups.Questions.Count;
        groups.Remove(first);
        Assert.Null(first.Group);
        Assert.Equal(asked, groups.Questions.Count);
        Assert.Equal(Ok, await Run(first, "SELECT * FROM marca;"));
        groups.CloseAll();
    });

    [Fact]
    public void Anadir_una_pestana_con_sesion_abierta_se_confirma() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        var group = groups.Create(first);
        var other = groups.NewTab();
        await Run(other, "CREATE TEMP TABLE propia (n INTEGER);");

        groups.Answer = false;
        groups.Add(other, group);
        Assert.Null(other.Group);
        Assert.Equal(Ok, await Run(other, "SELECT * FROM propia;"));

        groups.Answer = true;
        groups.Add(other, group);
        Assert.Same(group, other.Group);
        Assert.Equal(2, groups.Questions.Count);
        Assert.Equal(Failed, await Run(other, "SELECT * FROM propia;"));
        groups.CloseAll();
    });

    [Fact]
    public void Desagrupar_deja_la_sesion_en_la_pestana_actual() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        await Run(first, "CREATE TEMP TABLE marca (n INTEGER);");
        var group = groups.Create(first);
        var second = groups.NewTab();
        groups.Add(second, group);
        groups.Main.Call("Select", groups.Entry(second));

        groups.Main.Call("Ungroup", group);

        Assert.All(groups.Main.Tabs, tab => Assert.Null(tab.Group));
        Assert.Equal(Ok, await Run(second, "SELECT * FROM marca;"));
        Assert.Equal(Failed, await Run(first, "SELECT * FROM marca;"));
        groups.CloseAll();
    });

    [Fact]
    public void Las_pestanas_agrupadas_no_se_anclan_y_desconectar_deshace_el_grupo() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var first = groups.NewTab();
        first.SqlEditor.Document.Insert(0, "SELECT 1;");
        groups.Main.Call("TogglePin", groups.Entry(first));
        Assert.True(groups.Main.IsPinned(first));

        var group = groups.Create(first);
        Assert.False(groups.Main.IsPinned(first));   // agrupar desancla
        groups.Main.Call("TogglePin", groups.Entry(first));
        Assert.False(groups.Main.IsPinned(first));

        await (Task)groups.Main.Call("DisconnectAsync", db.Profile)!;
        Assert.True(first.IsOffline);
        Assert.Null(first.Group);
        Assert.Empty(group.Session.Members);
        Assert.Null(groups.Main.Call("CreateSessionGroup", groups.Entry(first)));   // sin conexión no se agrupa
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Si_la_sesion_del_grupo_se_cae_la_siguiente_pestana_que_ejecute_lo_avisa() => Ui.Run(async () =>
    {
        int previous = QuerySession.IdleCheckSeconds;
        QuerySession.IdleCheckSeconds = 0;
        try
        {
            var groups = new Groups(LocalDb.Profile);
            var first = groups.NewTab("master");
            await Run(first, "CREATE TABLE #marca (n int);\nSELECT @@SPID AS sesion;");
            var group = groups.Create(first);
            var second = groups.NewTab("master");
            groups.Add(second, group);
            Assert.Equal(Ok, await Run(second, "SELECT * FROM #marca;"));

            // La base de datos de la sesión es la de todo el grupo.
            await second.ChangeDatabaseAsync("tempdb");
            Assert.Equal("tempdb", first.CurrentDatabase);

            // El servidor cierra la sesión y la comprobación periódica lo descubre sin que nadie ejecute.
            await Run(first, "SELECT @@SPID AS sesion;");
            await LocalDb.Query("master", $"KILL {Convert.ToInt32(FirstCell(first))}");
            await group.Session.KeepAliveAsync();
            Assert.False(group.Session.IsOpen);

            Assert.Equal(Failed, await Run(second, "SELECT * FROM #marca;"));
            Assert.Contains("se volvió a abrir sola", MessagesOf(second));
            groups.CloseAll();
        }
        finally
        {
            QuerySession.IdleCheckSeconds = previous;
        }
    });

    private static object? FirstCell(QueryTab tab)
    {
        var grids = (List<System.Windows.Controls.DataGrid>)typeof(QueryTab).GetField("_grids", Private)!.GetValue(tab)!;
        return ((List<object?[]>)grids[0].ItemsSource)[0][0];
    }
}
