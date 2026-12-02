using System.Reflection;
using Xunit.Abstractions;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>
/// Contra un MySQL de verdad, por un túnel SSH de verdad (ver <see cref="RealConnection"/>). Solo leen: SELECT, SHOW,
/// EXPLAIN, variables de sesión, SLEEP para cancelar y matar su propia conexión; todo pasa antes por
/// <see cref="RealConnection.AssertSafe"/>. No escriben en los datos del usuario (ni conexiones, ni sesiones, ni historial).
/// </summary>
[Collection("Ejecución de consultas")]
public sealed class RealMySqlSshTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly HashSet<long> _own = new();   // las conexiones que abrieron estas pruebas: las únicas que se pueden matar

    public RealMySqlSshTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => SshTunnels.CloseAll();

    // ---------- Utilidades ----------

    private static QueryTab Tab(ConnectionProfile profile) => new(profile, null, "Consulta1.sql");

    private static async Task<string> Run(QueryTab tab, string sql)
    {
        RealConnection.AssertSafe(sql);
        tab.SetText(sql);
        await tab.ExecuteAsync();
        return tab.StatusText;
    }

    private async Task<long> Id(QueryTab tab)
    {
        Assert.Equal(Ok, await Run(tab, "SELECT CONNECTION_ID()"));
        long id = Convert.ToInt64(FirstCell(tab));
        _own.Add(id);
        return id;
    }

    /// <summary>Mata la conexión de otra pestaña de la prueba. Solo conexiones que la propia prueba abrió.</summary>
    private async Task Kill(QueryTab killer, long id)
    {
        Assert.Contains(id, _own);
        Assert.Equal(Ok, await Run(killer, $"KILL CONNECTION {id}"));
    }

    private static object?[] FirstRow(QueryTab tab)
    {
        var grids = (List<System.Windows.Controls.DataGrid>)typeof(QueryTab).GetField("_grids", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;
        return ((List<object?[]>)grids[0].ItemsSource)[0];
    }

    private static int OpenTunnels() =>
        ((System.Collections.IDictionary)typeof(SshTunnels).GetField("Open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Count;

    /// <summary>Que una espera de red no deje colgada la batería.</summary>
    private static async Task<T> Within<T>(int seconds, Func<Task<T>> action)
    {
        var task = action();
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds))) != task)
            throw new Xunit.Sdk.XunitException($"No terminó en {seconds} s.");
        return await task;
    }

    // ---------- El túnel y la conexión ----------

    [RealMySqlFact]
    public void El_tunel_abre_y_MySQL_responde() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();

        var row = await Within(60, async () => (await Db.QueryAsync(profile, null, "SELECT VERSION(), @@wait_timeout, CONNECTION_ID()"))[0]);

        Assert.False(string.IsNullOrWhiteSpace(row[0]));
        _output.WriteLine($"MySQL {row[0]}; wait_timeout = {row[1]} s");   // solo para saber con qué se probó
        Assert.Equal(1, OpenTunnels());
        Assert.False(string.IsNullOrEmpty(profile.SshHostKey));   // si no había huella, se aceptó y se recordó la del servidor
    });

    [RealMySqlFact]
    public void La_prueba_de_la_ventana_de_conexion_funciona_con_esta_conexion() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        var test = typeof(ConnectionDialog).GetMethod("TryOpenAsync", BindingFlags.NonPublic | BindingFlags.Static)!;

        var error = await Within(60, () => (Task<string?>)test.Invoke(null, new object[] { profile })!);

        Assert.Null(error);
        var version = (string?)typeof(ConnectionDialog).GetField("_serverVersion", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
        Assert.False(string.IsNullOrWhiteSpace(version));   // "Probar conexión" muestra con qué servidor habló
    });

    [RealMySqlFact]
    public void El_tunel_se_reutiliza_y_se_cierra_y_la_huella_se_hereda() => Ui.Run(async () =>
    {
        var first = RealConnection.Load();
        uint port = await Within(60, () => Task.Run(() => SshTunnels.LocalPort(first)));

        var second = RealConnection.Load();   // otra copia de la misma conexión, sin la huella
        second.SshHostKey = null;
        uint again = await Within(60, () => Task.Run(() => SshTunnels.LocalPort(second)));

        Assert.Equal(port, again);
        Assert.Equal(1, OpenTunnels());
        Assert.Equal(first.SshHostKey, second.SshHostKey);   // "Probar" y luego "Conectar": la segunda hereda la huella aceptada

        SshTunnels.Close(first);
        Assert.Equal(0, OpenTunnels());
        SshTunnels.Close(first);   // cerrar otra vez no falla

        uint reopened = await Within(60, () => Task.Run(() => SshTunnels.LocalPort(RealConnection.Load())));
        Assert.Equal(1, OpenTunnels());
        Assert.True(reopened > 0);
    });

    [RealMySqlFact]
    public void Si_el_tunel_se_cae_la_siguiente_conexion_lo_abre_de_nuevo() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        await Within(60, () => Task.Run(() => SshTunnels.LocalPort(profile)));
        var open = (System.Collections.IDictionary)typeof(SshTunnels).GetField("Open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var tunnel = open.Values.Cast<object>().Single();
        var client = (Renci.SshNet.SshClient)tunnel.GetType().GetProperty("Client")!.GetValue(tunnel)!;
        client.Disconnect();   // como si se cortara la red: el cliente sigue ahí, pero ya no está conectado
        Assert.False(client.IsConnected);

        var row = await Within(60, async () => (await Db.QueryAsync(profile, null, "SELECT 1"))[0]);

        Assert.Equal("1", row[0]);
        Assert.Equal(1, OpenTunnels());
    });

    [RealMySqlFact]
    public void La_primera_conexion_recuerda_la_huella_y_las_siguientes_la_exigen() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        profile.SshHostKey = null;
        await Within(60, () => Task.Run(() => SshTunnels.LocalPort(profile)));
        string fingerprint = profile.SshHostKey!;
        Assert.True(fingerprint.Length >= 40, "La huella (SHA-256 en base64) no tiene la longitud esperada.");
        SshTunnels.Close(profile);

        // Con la huella recordada, vuelve a entrar.
        var again = RealConnection.Load();
        again.SshHostKey = fingerprint;
        await Within(60, () => Task.Run(() => SshTunnels.LocalPort(again)));
        Assert.Equal(fingerprint, again.SshHostKey);
    });

    [RealMySqlFact]
    public void Una_huella_distinta_se_rechaza_sin_llegar_a_autenticar_y_despues_se_puede_conectar() => Ui.Run(async () =>
    {
        var forged = RealConnection.Load();
        forged.SshHostKey = "SHA256:" + new string('A', 43);

        var error = await Within(60, () => Task.Run(() => Record.Exception(() => SshTunnels.LocalPort(forged))));

        Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("huella", error!.Message);
        Assert.Equal(0, OpenTunnels());
        Assert.Equal("SHA256:" + new string('A', 43), forged.SshHostKey);   // no se sustituyó por la del servidor

        // El rechazo no deja nada bloqueado: la conexión de verdad sigue funcionando.
        Assert.Equal("1", (await Within(60, async () => (await Db.QueryAsync(RealConnection.Load(), null, "SELECT 1"))[0]))[0]);
    });

    // ---------- Consultas ----------

    [RealMySqlFact]
    public void Una_consulta_varios_resultados_y_los_errores_de_MySQL() => Ui.Run(async () =>
    {
        var tab = Tab(RealConnection.Load());

        Assert.Equal(Ok, await Run(tab, "SELECT 1 AS uno; SELECT 'ñ' AS texto, NULL AS nada;"));
        var grids = (List<System.Windows.Controls.DataGrid>)typeof(QueryTab).GetField("_grids", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;
        Assert.Equal(2, grids.Count);

        // Un error de sintaxis y otro de tabla: cada uno con su número, sin perder la conexión.
        Assert.Equal(Failed, await Run(tab, "SELEC 1"));
        Assert.Contains("Error 1064", MessagesOf(tab));
        Assert.Equal(Failed, await Run(tab, "SELECT * FROM information_schema.tabla_que_no_existe_xyz"));
        Assert.Matches("Error (1109|1146|1049)", MessagesOf(tab));
        Assert.Equal(Ok, await Run(tab, "SELECT 1"));
        Assert.DoesNotContain("se volvió a abrir", MessagesOf(tab));
        tab.Close();
    });

    [RealMySqlFact]
    public void DELIMITER_se_resuelve_en_el_cliente_y_el_servidor_solo_ve_las_sentencias() => Ui.Run(async () =>
    {
        var tab = Tab(RealConnection.Load());

        Assert.Equal(Ok, await Run(tab, "DELIMITER $$\nSELECT 1 AS a$$\nDELIMITER ;\nSELECT 2 AS b;"));

        var grids = (List<System.Windows.Controls.DataGrid>)typeof(QueryTab).GetField("_grids", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!;
        Assert.Equal(new object?[] { 1L, 2L }, grids.Select(g => ((List<object?[]>)g.ItemsSource)[0][0]));   // las dos sentencias, cada una con su resultado
        tab.Close();
    });

    [RealMySqlFact]
    public void Los_tipos_de_MySQL_se_leen_y_se_pueden_guardar_en_todos_los_formatos() => Ui.Run(async () =>
    {
        var tab = Tab(RealConnection.Load());
        Assert.Equal(Ok, await Run(tab,
            "SELECT UNHEX('00FF') AS bin, CAST(18446744073709551615 AS UNSIGNED) AS grande, 1 = 1 AS booleano, DATE '2026-12-01' AS fecha, " +
            "TIME '12:34:56' AS hora, TIMESTAMP '2026-12-01 01:02:03.123456' AS marca, CAST('{\"a\": 1}' AS JSON) AS json, " +
            "CAST('123456789012345678901234567890.123456789' AS DECIMAL(40,9)) AS decimal_enorme, NULL AS nada, 'ñandú' AS texto, REPEAT('x', 100000) AS largo"));

        var row = FirstRow(tab);
        Assert.Equal(new byte[] { 0, 0xFF }, row[0]);
        Assert.Equal(18446744073709551615UL, Assert.IsType<ulong>(row[1]));
        Assert.Equal(1L, row[2]);
        Assert.Equal(new DateTime(2026, 12, 1), row[3]);
        Assert.Equal(new TimeSpan(12, 34, 56), row[4]);
        Assert.Equal(new DateTime(2026, 12, 1, 1, 2, 3).AddTicks(1234560), row[5]);
        Assert.Contains("\"a\"", Assert.IsType<string>(row[6]));
        Assert.Contains("123456789012345678901234567890", CellText.Format(row[7]));   // más de lo que cabe en un decimal de .NET: no se pierde
        Assert.Null(row[8]);
        Assert.Equal("ñandú", row[9]);
        Assert.Equal(100000, ((string)row[10]!).Length);

        // Guardar esos valores reales en cada formato, y volver a leerlos.
        using var folder = new TempFolder();
        string[] columns = { "bin", "grande", "booleano", "fecha", "hora", "marca", "json", "decimal_enorme", "nada", "texto", "largo" };
        foreach (string extension in new[] { "xlsx", "csv", "txt", "json", "sql" })
        {
            string path = folder.File("tipos." + extension);
            ResultExporter.Export(path, columns, new List<object?[]> { row }, "tipos", DbKind.MySql, new Progress<int>(), CancellationToken.None);
            Assert.True(new FileInfo(path).Length > 100, extension);
        }
        var back = DataImporter.ReadXlsx(folder.File("tipos.xlsx"), firstRowHeaders: true).Rows[0];
        Assert.Equal("ñandú", back[9]);
        Assert.Equal(new DateTime(2026, 12, 1), back[3]);
        Assert.Equal("0x00FF", back[0]);
        var csv = DataImporter.ReadCsv(folder.File("tipos.csv"), ",", firstRowHeaders: true);
        Assert.Equal("ñandú", csv.Rows[0][9]);
        Assert.Contains("12:34:56", (string)csv.Rows[0][4]!);
        tab.Close();
    });

    [RealMySqlFact]
    public void El_plan_de_MySQL_se_obtiene_y_se_dibuja() => Ui.Run(async () =>
    {
        var tab = Tab(RealConnection.Load());
        tab.SetText("SELECT 1 AS uno");

        await tab.ExplainAsync();

        Assert.Equal("Plan de ejecución generado.", tab.StatusText);
        var plan = ((ICSharpCode.AvalonEdit.TextEditor)typeof(QueryTab).GetField("PlanView", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tab)!).Text;
        Assert.False(string.IsNullOrWhiteSpace(plan));
        Assert.DoesNotContain("Error", plan.Split('\n')[0]);
        // Y sigue sirviendo para ejecutar con la misma conexión.
        Assert.Equal(Ok, await Run(tab, "SELECT 1"));
        tab.Close();
    });

    // ---------- Catálogo (solo information_schema, que existe en todo MySQL) ----------

    [RealMySqlFact]
    public void El_explorador_y_la_busqueda_funcionan_con_el_catalogo_de_MySQL() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        const string db = "information_schema";

        var databases = await Within(60, () => Db.ListDatabasesAsync(profile));
        Assert.Contains(databases, name => name.Equals(db, StringComparison.OrdinalIgnoreCase));

        var tables = await Db.ListTablesAsync(profile, db);
        Assert.Contains(tables, t => t.Name.Equals("TABLES", StringComparison.OrdinalIgnoreCase));

        var columns = await Db.GetColumnsAsync(profile, db, "TABLES");
        Assert.Contains(columns, c => c.Name.Equals("TABLE_NAME", StringComparison.OrdinalIgnoreCase));
        Assert.All(columns, c => Assert.False(string.IsNullOrWhiteSpace(c.Type)));

        // Lo demás del explorador no falla aunque no haya nada que listar.
        await Db.ListRoutinesAsync(profile, db);
        await Db.ListTriggersAsync(profile, db);
        await Db.ListIndexesAsync(profile, db, "TABLES");
        await Db.ListForeignKeysAsync(profile, db);
        await Db.GetAllTablesAsync(profile, db);   // para el diagrama solo cuentan las tablas de verdad: en este catálogo no hay ninguna

        var search = await SchemaSearch.SearchAsync(profile, db, "table_name", code: false);
        Assert.Contains(search.Hits, h => h.Where == SearchHit.InColumn && h.Name.Equals("TABLES", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(search.Hits, h => h.Where == SearchHit.InName || h.Where == SearchHit.InColumn);

        // La plantilla SELECT generada es SQL válido para este servidor (sobre una tabla diminuta del catálogo).
        var small = await Db.GetColumnsAsync(profile, db, "CHARACTER_SETS");
        string select = ScriptTemplates.Select(DbKind.MySql, Db.FullName(profile, db, "CHARACTER_SETS"), small);
        Assert.Contains("LIMIT 1000", select);
        var tab = Tab(profile);
        Assert.Equal(Ok, await Run(tab, select));
        tab.Close();
    });

    // ---------- Sesión compartida y cancelación ----------

    [RealMySqlFact]
    public void Las_pestanas_de_un_grupo_comparten_variables_y_conexion_y_las_demas_no() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        var groups = new Groups(profile);
        var first = groups.NewTab(profile, null);
        var second = groups.NewTab(profile, null);
        var alone = groups.NewTab(profile, null);

        Assert.Equal(Ok, await Run(first, "SET @x := 42"));
        var group = groups.Create(first);
        groups.Add(second, group);

        Assert.Equal(Ok, await Run(second, "SELECT @x"));
        Assert.Equal(42L, FirstCell(second));
        Assert.Equal(Ok, await Run(alone, "SELECT @x"));
        Assert.Null(FirstCell(alone));
        Assert.Equal(await Id(first), await Id(second));
        Assert.NotEqual(await Id(first), await Id(alone));
        groups.CloseAll();
    });

    [RealMySqlFact]
    public void Cancelar_una_consulta_larga_conserva_la_sesion_de_MySQL() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        var groups = new Groups(profile);
        var first = groups.NewTab(profile, null);
        var second = groups.NewTab(profile, null);
        Assert.Equal(Ok, await Run(first, "SET @x := 7"));
        var group = groups.Create(first);
        groups.Add(second, group);
        long id = await Id(first);

        for (int i = 0; i < 2; i++)
        {
            RealConnection.AssertSafe("SELECT SLEEP(30)");
            first.SetText("SELECT SLEEP(30)");
            var running = first.ExecuteAsync();
            await Task.Delay(1500);
            Assert.True(first.IsRunning);

            // Mientras corre, la otra pestaña del grupo no ejecuta.
            Assert.Equal(Busy, await Run(second, "SELECT 1"));

            first.Cancel();
            await Within(30, async () => { await running; return 0; });
            Assert.Equal(Cancelled, first.StatusText);
            Assert.Null(group.Session.Owner);
        }

        // Es lo que más importa: tras cancelar, la variable (y la conexión) siguen ahí.
        Assert.Equal(Ok, await Run(second, "SELECT @x"));
        Assert.Equal(7L, FirstCell(second));
        Assert.Equal(id, await Id(second));
        groups.CloseAll();
    });

    [RealMySqlFact]
    public void Al_llegar_al_tope_de_filas_la_sesion_de_MySQL_sigue_sirviendo() => Ui.Run(async () =>
    {
        int previous = QueryTab.MaxRows;
        QueryTab.MaxRows = 100;
        try
        {
            var tab = Tab(RealConnection.Load());
            Assert.Equal(Ok, await Run(tab, "SET @x := 5"));
            long id = await Id(tab);
            await Run(tab, "SELECT VERSION()");
            string version = Convert.ToString(FirstCell(tab))!;
            if (!(version.StartsWith("8") || version.StartsWith("9")))
            {
                _output.WriteLine("Servidor sin WITH RECURSIVE: se omite el tope de filas.");
                tab.Close();
                return;
            }

            Assert.Equal(Ok, await Run(tab, "SET SESSION cte_max_recursion_depth = 100000; WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 50000) SELECT x FROM c"));
            Assert.Equal(100, tab.RowCount);

            Assert.Equal(Ok, await Run(tab, "SELECT @x"));
            Assert.Equal(5L, FirstCell(tab));
            Assert.Equal(id, await Id(tab));
            tab.Close();
        }
        finally
        {
            QueryTab.MaxRows = previous;
        }
    });

    [RealMySqlFact]
    public void Si_matan_la_conexion_la_siguiente_ejecucion_la_reabre_y_avisa_de_lo_perdido() => Ui.Run(async () =>
    {
        int previous = QuerySession.IdleCheckSeconds;
        QuerySession.IdleCheckSeconds = 0;   // se comprueba la conexión antes de cada ejecución
        try
        {
            var profile = RealConnection.Load();
            var groups = new Groups(profile);
            QueryTab first = groups.NewTab(profile, null), second = groups.NewTab(profile, null), killer = groups.NewTab(profile, null);
            Assert.Equal(Ok, await Run(first, "SET @x := 42"));
            var group = groups.Create(first);
            groups.Add(second, group);
            long id = await Id(first);
            await Id(killer);

            await Kill(killer, id);   // el servidor corta la conexión del grupo, como haría por inactividad

            Assert.Equal(Ok, await Run(second, "SELECT @x"));
            Assert.Contains("se volvió a abrir sola", MessagesOf(second));
            Assert.Null(FirstCell(second));                  // la variable de la sesión anterior ya no existe
            Assert.NotEqual(id, await Id(second));           // es otra conexión
            groups.CloseAll();
        }
        finally
        {
            QuerySession.IdleCheckSeconds = previous;
        }
    });

    [RealMySqlFact]
    public void La_comprobacion_periodica_mantiene_viva_la_sesion_y_suelta_la_que_mataron() => Ui.Run(async () =>
    {
        var profile = RealConnection.Load();
        var groups = new Groups(profile);
        QueryTab first = groups.NewTab(profile, null), killer = groups.NewTab(profile, null);
        Assert.Equal(Ok, await Run(first, "SET @x := 9"));
        var group = groups.Create(first);
        long id = await Id(first);
        await Id(killer);

        await Within(30, async () => { await group.Session.KeepAliveAsync(); return 0; });
        Assert.True(group.Session.IsOpen);               // sana: sigue como estaba
        Assert.Equal(Ok, await Run(first, "SELECT @x"));
        Assert.Equal(9L, FirstCell(first));

        await Kill(killer, id);
        await Within(30, async () => { await group.Session.KeepAliveAsync(); return 0; });
        Assert.Null(group.Session.Connection);           // la detecta y la suelta
        groups.CloseAll();
    });

    // ---------- Seguridad de las propias pruebas ----------

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("CREATE TEMPORARY TABLE t (a int)")]
    [InlineData("DROP TABLE t")]
    [InlineData("TRUNCATE t")]
    [InlineData("ALTER TABLE t ADD c int")]
    [InlineData("GRANT ALL ON *.* TO x")]
    [InlineData("SET GLOBAL max_connections = 1")]
    [InlineData("SET PASSWORD = 'x'")]
    [InlineData("KILL QUERY 5")]
    [InlineData("KILL 5")]
    [InlineData("CALL algo()")]
    [InlineData("SELECT 1 INTO OUTFILE '/tmp/x'")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("LOAD DATA INFILE 'x' INTO TABLE t")]
    [InlineData("SELECT 1; DELETE FROM t")]
    [InlineData("/*! DROP DATABASE x */")]
    [InlineData("SELECT 1 /*! INTO OUTFILE '/tmp/x' */")]
    public void Estas_pruebas_se_niegan_a_mandar_nada_que_pueda_cambiar_algo(string sql)
    {
        Assert.Throws<InvalidOperationException>(() => RealConnection.AssertSafe(sql));
    }

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("SHOW DATABASES")]
    [InlineData("EXPLAIN SELECT 1")]
    [InlineData("SET @x := 42")]
    [InlineData("SET SESSION cte_max_recursion_depth = 100000")]
    [InlineData("KILL CONNECTION 12345")]
    [InlineData("SELECT SLEEP(30)")]
    [InlineData("DELIMITER $$\nSELECT 1 AS a$$\nDELIMITER ;\nSELECT 2 AS b;")]
    public void Y_lo_permitido_pasa(string sql) => RealConnection.AssertSafe(sql);
}
