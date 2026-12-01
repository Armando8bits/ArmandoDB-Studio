using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>La sesión por sí sola: momentos que desde la ventana solo se dan por casualidad.</summary>
[Collection("Ejecución de consultas")]
public class QuerySessionTests
{
    [Fact]
    public void Solo_una_pestana_la_reserva_y_solo_ella_la_libera() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var first = new QueryTab(db.Profile, "main", "Consulta1.sql");
        var second = new QueryTab(db.Profile, "main", "Consulta2.sql");
        var session = first.Session;
        int released = 0;
        session.Released += () => released++;

        Assert.True(session.TryAcquire(first));
        Assert.False(session.TryAcquire(second));
        Assert.False(session.TryAcquire(first));   // ni ella misma dos veces
        session.Release(second);                   // no es suya: no hace nada
        Assert.Same(first, session.Owner);
        Assert.Equal(0, released);

        session.Release(first);
        session.Release(first);
        Assert.Null(session.Owner);
        Assert.Equal(1, released);
        Assert.True(session.TryAcquire(second));
        first.Close();
        second.Close();
    });

    [Fact]
    public void La_conexion_que_termina_de_abrirse_cuando_ya_no_queda_nadie_se_cierra() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var tab = new QueryTab(db.Profile, "main", "Consulta1.sql");
        var session = tab.Session;
        Assert.True(session.TryAcquire(tab));

        // La pestaña se cierra mientras todavía se está abriendo la conexión.
        tab.Close();
        await session.EnsureOpenAsync(CancellationToken.None);
        Assert.NotNull(session.Connection);
        session.Release(tab);

        Assert.Null(session.Connection);
    });

    [Fact]
    public void La_primera_conexion_no_se_anuncia_como_reabierta() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var tab = new QueryTab(db.Profile, "main", "Consulta1.sql");

        Assert.False(await tab.Session.EnsureOpenAsync(CancellationToken.None));
        Assert.False(await tab.Session.EnsureOpenAsync(CancellationToken.None));
        tab.Session.Drop();
        Assert.True(await tab.Session.EnsureOpenAsync(CancellationToken.None));
        tab.Close();
    });

    [Fact]
    public void Soltar_una_sesion_que_nunca_se_abrio_no_deja_nada_que_avisar() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var tab = new QueryTab(db.Profile, "main", "Consulta1.sql");

        tab.Session.Drop();
        tab.ResetConnection();

        Assert.True(await Run(tab, "SELECT 1;") == Ok, MessagesOf(tab));
        Assert.DoesNotContain(Reopened, MessagesOf(tab));
        tab.Close();
    });

    [Fact]
    public void Un_primer_intento_fallido_no_convierte_el_siguiente_en_una_reapertura() => Ui.Run(async () =>
    {
        using var folder = new TempFolder();
        string directory = folder.File("aun-no-existe");
        var profile = new ConnectionProfile { Kind = DbKind.Sqlite, FilePath = Path.Combine(directory, "base.db"), Database = "main", Alias = "tarde" };
        var tab = new QueryTab(profile, "main", "Consulta1.sql");
        Assert.Equal(Failed, await Run(tab, "SELECT 1;"));

        Directory.CreateDirectory(directory);

        Assert.True(await Run(tab, "SELECT 1;") == Ok, MessagesOf(tab));
        Assert.DoesNotContain(Reopened, MessagesOf(tab));
        tab.Close();
    });
}
