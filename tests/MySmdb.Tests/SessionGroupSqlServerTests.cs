using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>
/// Grupos de sesión contra un servidor de verdad (LocalDB): cancelaciones, cortes, transacciones y todo lo que
/// SQLite, al ser un archivo local, no puede mostrar.
/// </summary>
[Collection("Ejecución de consultas")]
public class SessionGroupSqlServerTests
{
    private const string Setup = "CREATE TABLE #marca (n int);\nINSERT INTO #marca VALUES (7);";
    private const string Read = "SELECT n FROM #marca;";
    private const string Slow = "WAITFOR DELAY '00:00:30';";

    private static Task<(SessionGroup Group, QueryTab First, QueryTab Second)> Pair(Groups groups) => groups.Pair(Setup, "master");

    private static async Task AssertTemporaryAlive(QueryTab tab)
    {
        Assert.True(await Run(tab, Read) == Ok, MessagesOf(tab));
        Assert.Equal(7, Convert.ToInt32(FirstCell(tab)));
        Assert.DoesNotContain(Reopened, MessagesOf(tab));
    }

    [LocalDbFact]
    public void Cancelar_una_consulta_larga_conserva_las_tablas_temporales() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);

        for (int i = 0; i < 2; i++)
        {
            var running = await Start(first, Slow);
            first.Cancel();
            await running;
            Assert.Equal(Cancelled, first.StatusText);
            Assert.Null(group.Session.Owner);
        }

        await AssertTemporaryAlive(second);
        await AssertTemporaryAlive(first);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Cerrar_la_pestana_que_ejecuta_deja_la_sesion_a_las_demas() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);
        var running = await Start(first, Slow);

        groups.Close(first);
        await running;
        await Until(() => group.Session.Owner == null, "que se libere la sesión");

        await AssertTemporaryAlive(second);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Un_error_a_mitad_de_un_lote_conserva_la_sesion() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);

        foreach (string wrong in new[] { "SELECT 1/0;", "SELECT * FROM dbo.no_existe;", "SELEC 1;", "RAISERROR('fallo a propósito', 16, 1);" })
        {
            Assert.Equal(Failed, await Run(first, wrong));
            Assert.Null(group.Session.Owner);
            await AssertTemporaryAlive(second);
        }
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Al_llegar_al_tope_de_filas_la_sesion_compartida_sigue_sirviendo() => Ui.Run(async () =>
    {
        int previous = QueryTab.MaxRows;
        QueryTab.MaxRows = 100;
        try
        {
            var groups = new Groups(LocalDb.Profile);
            var (_, first, second) = await Pair(groups);

            Assert.Equal(Ok, await Run(first, "SELECT 1 AS n FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c;"));
            Assert.Equal(100, first.RowCount);

            QueryTab.MaxRows = previous;
            await AssertTemporaryAlive(second);
            groups.CloseAll();
        }
        finally
        {
            QueryTab.MaxRows = previous;
        }
    });

    [LocalDbFact]
    public void Los_mensajes_del_servidor_van_a_la_pestana_que_ejecuta() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);   // la conexión la abrió la primera
        string before = MessagesOf(first);

        Assert.Equal(Ok, await Run(second, "PRINT 'desde la segunda';"));

        Assert.Contains("desde la segunda", MessagesOf(second));
        Assert.Equal(before, MessagesOf(first));
        Assert.Null(group.Session.ServerMessages);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Pedir_planes_no_deja_la_sesion_sin_ejecutar() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);

        first.SetText("SELECT * FROM sys.objects;");
        await first.ExplainAsync();
        first.SetText("SELECT * FROM dbo.no_existe;");
        await first.ExplainAsync();

        Assert.Null(group.Session.Owner);
        // Con SHOWPLAN activado, esto devolvería un plan en vez del valor.
        await AssertTemporaryAlive(second);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Una_transaccion_sin_confirmar_la_ven_las_del_grupo_y_no_las_demas() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (_, first, second) = await Pair(groups);
        var alone = groups.NewTab("master");

        Assert.Equal(Ok, await Run(first, "BEGIN TRANSACTION;\nUPDATE #marca SET n = 8 WHERE n = 7;"));
        await Run(second, "SELECT @@TRANCOUNT;");
        Assert.Equal(1, Convert.ToInt32(FirstCell(second)));
        await Run(alone, "SELECT @@TRANCOUNT;");
        Assert.Equal(0, Convert.ToInt32(FirstCell(alone)));

        // Deshacer desde la otra pestaña vale para la sesión.
        Assert.Equal(Ok, await Run(second, "ROLLBACK;"));
        await AssertTemporaryAlive(first);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Cambiar_de_base_mientras_otra_ejecuta_no_hace_nada_y_lo_explica() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);
        var running = await Start(first, Slow);

        await second.ChangeDatabaseAsync("tempdb");

        Assert.Equal("master", group.Session.Database);
        Assert.Equal(Busy, second.StatusText);
        Assert.Contains("ocupada por", MessagesOf(second));
        Assert.Same(first, group.Session.Owner);
        first.Cancel();
        await running;
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Cambiar_a_una_base_que_no_existe_deja_el_grupo_como_estaba() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, first, second) = await Pair(groups);

        await second.ChangeDatabaseAsync("no_existe_esta_base");

        Assert.Contains("Error al cambiar de base de datos", MessagesOf(second));
        Assert.Equal("master", first.CurrentDatabase);
        Assert.Null(group.Session.Owner);
        await AssertTemporaryAlive(first);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Un_USE_en_una_pestana_cambia_la_base_de_todo_el_grupo() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (_, first, second) = await Pair(groups);
        var alone = groups.NewTab("master");

        Assert.Equal(Ok, await Run(first, "USE tempdb;"));

        Assert.Equal("tempdb", second.CurrentDatabase);
        Assert.Equal("master", alone.CurrentDatabase);
        await Run(second, "SELECT DB_NAME();");
        Assert.Equal("tempdb", FirstCell(second));
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Si_se_corta_ejecutando_otra_pestana_recibe_el_aviso() => Ui.Run(async () =>
    {
        int previous = QuerySession.IdleCheckSeconds;
        QuerySession.IdleCheckSeconds = 3600;   // sin comprobación previa: el corte se descubre al ejecutar
        try
        {
            var groups = new Groups(LocalDb.Profile);
            var (group, first, second) = await Pair(groups);
            await Run(first, "SELECT @@SPID;");
            await LocalDb.Query("master", $"KILL {Convert.ToInt32(FirstCell(first))}");

            Assert.Equal(Failed, await Run(first, Read));
            Assert.Contains("La conexión se perdió", MessagesOf(first));
            Assert.Null(group.Session.Owner);

            // La que no vio el fallo se entera de que sus temporales ya no están.
            Assert.Equal(Failed, await Run(second, Read));
            Assert.Contains(Reopened, MessagesOf(second));
            Assert.Equal(Ok, await Run(first, "SELECT 1;"));
            Assert.DoesNotContain(Reopened, MessagesOf(first));
            groups.CloseAll();
        }
        finally
        {
            QuerySession.IdleCheckSeconds = previous;
        }
    });

    [LocalDbFact]
    public void La_comprobacion_periodica_no_toca_una_sesion_ocupada_ni_abre_una_cerrada() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var unused = groups.Create(groups.NewTab("master"));
        await unused.Session.KeepAliveAsync();
        Assert.Null(unused.Session.Connection);

        var (group, first, second) = await Pair(groups);
        var running = await Start(first, "WAITFOR DELAY '00:00:02';\nSELECT n FROM #marca;");

        var check = group.Session.KeepAliveAsync();
        Assert.True(check.IsCompleted);
        await running;
        Assert.True(first.StatusText == Ok, MessagesOf(first));

        // Libre y sana, la comprobación la deja como está.
        await group.Session.KeepAliveAsync();
        await AssertTemporaryAlive(second);
        groups.CloseAll();
    });

    [LocalDbFact]
    public void Ejecutar_mientras_se_comprueba_la_sesion_espera_y_funciona() => Ui.Run(async () =>
    {
        var groups = new Groups(LocalDb.Profile);
        var (group, _, second) = await Pair(groups);

        for (int i = 0; i < 20; i++)
        {
            var check = group.Session.KeepAliveAsync();
            await AssertTemporaryAlive(second);
            await check;
        }
        groups.CloseAll();
    });
}
