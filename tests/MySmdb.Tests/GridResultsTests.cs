using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace MySmdb.Tests;

/// <summary>La cuadrícula de resultados: filtrar, ordenar, la selección y sus estadísticas, y seleccionar columnas.</summary>
[Collection("Ejecución de consultas")]
public class GridResultsTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Una pestaña con sus resultados ya mostrados, sin salir a la pantalla.</summary>
    private sealed class Results : IDisposable
    {
        public required QueryTab Tab { get; init; }
        public required Window Owner { get; init; }
        public List<DataGrid> Grids => (List<DataGrid>)typeof(QueryTab).GetField("_grids", Private)!.GetValue(Tab)!;
        public DataGrid Grid => Grids[0];
        public TextBox Filter => (TextBox)Field("ResultFilter");
        public string FilterInfo => ((TextBlock)Field("FilterInfo")).Text;
        private object Field(string name) => typeof(QueryTab).GetField(name, Private)!.GetValue(Tab)!;

        /// <summary>Lo que se ve en una columna de una cuadrícula, en el orden actual y con el filtro puesto.</summary>
        public object?[] Column(int column, int grid = 0) => Grids[grid].Items.Cast<object?[]>().Select(row => row[column]).ToArray();

        public void ApplyFilter(string text)
        {
            Filter.Text = text;
            typeof(QueryTab).GetMethod("ApplyResultFilter", Private)!.Invoke(Tab, null);
        }

        public void Sort(int column, ListSortDirection? direction, int grid = 0) =>
            typeof(QueryTab).GetMethod("SortBy", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object?[] { Grids[grid], Grids[grid].Columns[column], direction });

        /// <summary>Deja seleccionadas solo esas celdas (fila, columna) y espera a que se enteren la cuadrícula y la pestaña.</summary>
        public async Task Select(params (int Row, int Column)[] cells)
        {
            Grid.SelectedCells.Clear();
            foreach (var (row, column) in cells) Grid.SelectedCells.Add(new DataGridCellInfo(Grid.Items[row], Grid.Columns[column]));
            await Ui.Settle();
        }

        public string Stats => string.Join(" | ", Tab.SelectionStats.Select(s => $"{s.Label}={s.Display}"));
        public string StatsCopy => string.Join(" | ", Tab.SelectionStats.Select(s => $"{s.Label}={s.CopyText}"));

        public void Dispose()
        {
            Tab.Close();
            Owner.Close();
        }
    }

    private static async Task<Results> Show(SqliteDb db, string sql)
    {
        var owner = Ui.HiddenOwner();
        var tab = new QueryTab(db.Profile, "main", "Consulta1.sql");
        owner.Content = tab;
        tab.SetText(sql);
        await tab.ExecuteAsync();
        await Ui.Settle();
        return new Results { Tab = tab, Owner = owner };
    }

    private const string People = """
        SELECT * FROM (
            SELECT 1 AS id, 'Ana' AS nombre, 'Quito' AS ciudad, 10.5 AS saldo
            UNION ALL SELECT 2, 'beto', 'Lima', NULL
            UNION ALL SELECT 3, 'Carla', 'quito', 7
            UNION ALL SELECT 4, 'Dani', NULL, 0.25
            UNION ALL SELECT 5, 'Eva', 'Bogotá', -3
        ) ORDER BY id;
        """;

    // ---------- Filtro ----------

    [Fact]
    public void El_filtro_busca_en_cualquier_columna_sin_distinguir_mayusculas_y_cuenta() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.ApplyFilter("QUITO");
        Assert.Equal(new object?[] { 1L, 3L }, results.Column(0));
        Assert.Equal("Mostrando 2 de 5 filas", results.FilterInfo.Replace(" ", " "));

        results.ApplyFilter("  lima ");   // los espacios de los extremos no cuentan
        Assert.Equal(new object?[] { 2L }, results.Column(0));
    });

    [Fact]
    public void Sin_texto_o_sin_coincidencias_el_filtro_muestra_todo_o_nada() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.ApplyFilter("zzz");
        Assert.Empty(results.Column(0));
        Assert.Equal("Mostrando 0 de 5 filas", results.FilterInfo);

        foreach (string blank in new[] { "", "   ", "\t" })
        {
            results.ApplyFilter(blank);
            Assert.Equal(5, results.Column(0).Length);
            Assert.Equal("", results.FilterInfo);
        }
    });

    [Fact]
    public void El_texto_del_filtro_se_busca_tal_cual_sin_tomarlo_por_una_expresion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT 'a.b' AS t UNION ALL SELECT 'axb' UNION ALL SELECT '[x]' UNION ALL SELECT '100%' UNION ALL SELECT 'a_b';");

        foreach (var (filter, expected) in new[] { (".", "a.b"), ("[x]", "[x]"), ("%", "100%"), ("_", "a_b"), (".*", null), ("(", null) })
        {
            results.ApplyFilter(filter);
            Assert.Equal(expected == null ? Array.Empty<object?>() : new object?[] { expected }, results.Column(0));
        }
    });

    [Fact]
    public void Los_nulos_y_los_numeros_se_buscan_como_se_ven() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.ApplyFilter("null");
        Assert.Equal(new object?[] { 2L, 4L }, results.Column(0));    // el NULL de saldo y el de ciudad

        results.ApplyFilter("10.5");                                   // sin depender del idioma del equipo
        Assert.Equal(new object?[] { 1L }, results.Column(0));
        results.ApplyFilter("10,5");
        Assert.Empty(results.Column(0));
        results.ApplyFilter("-3");
        Assert.Equal(new object?[] { 5L }, results.Column(0));
    });

    [Fact]
    public void Con_varios_resultados_el_filtro_actua_en_todos_y_suma_las_filas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT 'rojo' AS c UNION ALL SELECT 'azul'; SELECT 'rojo oscuro' AS c UNION ALL SELECT 'verde' UNION ALL SELECT 'rojizo';");
        Assert.Equal(2, results.Grids.Count);

        results.ApplyFilter("rojo");

        Assert.Equal(new object?[] { "rojo" }, results.Column(0, grid: 0));
        Assert.Equal(new object?[] { "rojo oscuro" }, results.Column(0, grid: 1));
        Assert.Equal("Mostrando 2 de 5 filas", results.FilterInfo);
    });

    [Fact]
    public void Un_resultado_nuevo_quita_el_filtro_y_sin_filas_se_desactiva() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        await db.RunAsync("CREATE TABLE t (n INTEGER);");
        using var results = await Show(db, People);
        results.Tab.ToggleResultFilter();
        results.ApplyFilter("quito");
        Assert.Equal(2, results.Column(0).Length);

        // Otra consulta: ni el texto ni el contador del filtro anterior se quedan.
        results.Tab.SetText("SELECT * FROM t;");
        await results.Tab.ExecuteAsync();
        Assert.Equal(("", ""), (results.Filter.Text, results.FilterInfo));
        Assert.Empty(results.Column(0));
        results.ApplyFilter("x");   // con la cuadrícula vacía no falla

        // Sin ningún resultado (un INSERT), no hay nada que filtrar.
        results.Tab.SetText("INSERT INTO t VALUES (1);");
        await results.Tab.ExecuteAsync();
        Assert.False(results.Filter.IsEnabled);
        Assert.Empty(results.Grids);
        results.ApplyFilter("x");
        Assert.Equal("", results.FilterInfo);
    });

    [Fact]
    public void Cerrar_el_filtro_deja_ver_todas_las_filas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);
        results.Tab.ToggleResultFilter();
        results.ApplyFilter("quito");
        Assert.Equal(2, results.Column(0).Length);

        results.Tab.ToggleResultFilter();   // se cierra

        Assert.Equal("", results.Filter.Text);
        Assert.Equal(5, results.Column(0).Length);
        Assert.Equal("", results.FilterInfo);
    });

    [Fact]
    public void Filtrar_cuenta_los_binarios_como_se_muestran() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT X'0A0B' AS b UNION ALL SELECT X'FF';");

        results.ApplyFilter("0A0B");
        Assert.Single(results.Column(0));
        results.ApplyFilter("ff");
        Assert.Single(results.Column(0));
    });

    // ---------- Orden ----------

    [Fact]
    public void Ordenar_ascendente_descendente_y_quitar_el_orden() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.Sort(3, ListSortDirection.Ascending);
        Assert.Equal(new object?[] { null, -3L, 0.25, 7L, 10.5 }, results.Column(3));   // el NULL va primero, y 7 antes que 10.5 (son números)

        results.Sort(3, ListSortDirection.Descending);
        Assert.Equal(new object?[] { 10.5, 7L, 0.25, -3L, null }, results.Column(3));

        results.Sort(3, null);
        Assert.Equal(new object?[] { 1L, 2L, 3L, 4L, 5L }, results.Column(0));
        Assert.All(results.Grid.Columns, column => Assert.Null(column.SortDirection));
    });

    [Fact]
    public void El_texto_se_ordena_por_letras_y_sin_distinguir_mayusculas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.Sort(1, ListSortDirection.Ascending);

        Assert.Equal(new object?[] { "Ana", "beto", "Carla", "Dani", "Eva" }, results.Column(1));
    });

    [Fact]
    public void Una_columna_con_tipos_mezclados_o_binarios_se_puede_ordenar() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        // SQLite deja mezclar tipos en una misma columna.
        using var results = await Show(db, "SELECT * FROM (SELECT 'texto' AS v UNION ALL SELECT 2 UNION ALL SELECT NULL UNION ALL SELECT 1.5 UNION ALL SELECT X'0001' UNION ALL SELECT 'abc' UNION ALL SELECT 10);");

        results.Sort(0, ListSortDirection.Ascending);
        var ascending = results.Column(0);
        results.Sort(0, ListSortDirection.Descending);
        var descending = results.Column(0);

        Assert.Equal(7, ascending.Length);
        Assert.Null(ascending[0]);                                  // el NULL primero
        Assert.Equal(ascending.Reverse().ToArray(), descending);
        // Los números entre sí, de menor a mayor, antes que el texto.
        var numbers = ascending.Where(v => v is long or double).Select(Convert.ToDouble).ToArray();
        Assert.Equal(new[] { 1.5, 2, 10 }, numbers);
        Assert.True(Array.IndexOf(ascending, 10L) < Array.IndexOf(ascending, "abc"));
    });

    [Fact]
    public void Ordenar_binarios_los_compara_byte_a_byte() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT X'0200' AS b UNION ALL SELECT X'01FF' UNION ALL SELECT X'01' UNION ALL SELECT X'0100';");

        results.Sort(0, ListSortDirection.Ascending);

        Assert.Equal(new[] { "0x01", "0x0100", "0x01FF", "0x0200" }, results.Column(0).Select(CellText.Format).ToArray());
    });

    [Fact]
    public void Las_filas_iguales_conservan_su_orden_de_llegada_en_los_dos_sentidos() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT * FROM (SELECT 1 AS id, 'a' AS g UNION ALL SELECT 2, 'b' UNION ALL SELECT 3, 'a' UNION ALL SELECT 4, 'b' UNION ALL SELECT 5, 'a') ORDER BY id;");

        results.Sort(1, ListSortDirection.Ascending);
        Assert.Equal(new object?[] { 1L, 3L, 5L, 2L, 4L }, results.Column(0));

        results.Sort(1, ListSortDirection.Descending);
        Assert.Equal(new object?[] { 2L, 4L, 1L, 3L, 5L }, results.Column(0));
    });

    [Fact]
    public void Con_dos_columnas_del_mismo_nombre_se_ordena_por_la_que_se_pide() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT a, b AS a FROM (SELECT 1 AS a, 30 AS b UNION ALL SELECT 2, 20 UNION ALL SELECT 3, 10);");

        results.Sort(1, ListSortDirection.Ascending);
        Assert.Equal(new object?[] { 3L, 2L, 1L }, results.Column(0));
        results.Sort(0, ListSortDirection.Descending);
        Assert.Equal(new object?[] { 3L, 2L, 1L }, results.Column(0));
        Assert.Equal((ListSortDirection?)ListSortDirection.Descending, results.Grid.Columns[0].SortDirection);
        Assert.Null(results.Grid.Columns[1].SortDirection);
    });

    [Fact]
    public void Ordenar_y_filtrar_a_la_vez_y_con_la_cuadricula_vacia() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        results.Sort(0, ListSortDirection.Descending);
        results.ApplyFilter("quito");
        Assert.Equal(new object?[] { 3L, 1L }, results.Column(0));
        results.ApplyFilter("");
        Assert.Equal(new object?[] { 5L, 4L, 3L, 2L, 1L }, results.Column(0));

        results.Tab.SetText("SELECT 1 AS n WHERE 0;");
        await results.Tab.ExecuteAsync();
        results.Sort(0, ListSortDirection.Ascending);
        Assert.Empty(results.Column(0));
    });

    [Fact]
    public void Las_fechas_y_los_booleanos_tambien_se_ordenan() => Ui.Run(async () =>
    {
        using var results = await ShowRows(
            new[] { "d", "b" },
            new object?[] { new DateTime(2026, 5, 1), true },
            new object?[] { new DateTime(2025, 1, 1), false },
            new object?[] { null, true });

        results.Sort(0, ListSortDirection.Ascending);
        Assert.Equal(new object?[] { null, new DateTime(2025, 1, 1), new DateTime(2026, 5, 1) }, results.Column(0));
        results.Sort(1, ListSortDirection.Ascending);
        Assert.Equal(new object?[] { false, true, true }, results.Column(1));
    });

    /// <summary>Resultados armados a mano (con tipos que SQLite no devuelve), mostrados en una pestaña.</summary>
    private static async Task<Results> ShowRows(string[] columns, params object?[][] rows)
    {
        var owner = Ui.HiddenOwner();
        var tab = new QueryTab(ConnectionProfile.Offline, null, "Consulta1.sql");
        owner.Content = tab;
        var set = new ResultSet { Columns = columns };
        set.Rows.AddRange(rows);
        typeof(QueryTab).GetMethod("ShowResults", Private)!.Invoke(tab, new object[] { new List<ResultSet> { set } });
        await Ui.Settle();
        return new Results { Tab = tab, Owner = owner };
    }

    // ---------- Estadísticas de la selección ----------

    [Fact]
    public void Con_una_sola_celda_o_ninguna_no_hay_estadisticas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        await results.Select();
        Assert.Empty(results.Tab.SelectionStats);
        await results.Select((0, 0));
        Assert.Empty(results.Tab.SelectionStats);
    });

    [Fact]
    public void Con_varias_celdas_numericas_da_recuento_suma_promedio_minimo_y_maximo() => Ui.Run(async () =>
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var db = new SqliteDb();
            using var results = await Show(db, People);

            await results.Select((0, 3), (2, 3), (4, 3));   // 10.5, 7 y -3

            Assert.Equal("Recuento=3 | Suma=14.5 | Promedio=4.8333 | Mín=-3 | Máx=10.5", results.Stats);
            Assert.Equal("Recuento=3 | Suma=14.5 | Promedio=4.8333333333 | Mín=-3 | Máx=10.5", results.StatsCopy);   // al copiar, con toda su precisión
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    });

    [Fact]
    public void Solo_suman_los_numeros_no_el_texto_los_nulos_los_booleanos_ni_las_fechas() => Ui.Run(async () =>
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var results = await ShowRows(new[] { "v" },
                new object?[] { 5 }, new object?[] { "7" }, new object?[] { null }, new object?[] { true },
                new object?[] { new DateTime(2026, 1, 1) }, new object?[] { 2.5m }, new object?[] { new byte[] { 9 } }, new object?[] { "texto" });

            await results.Select((0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (6, 0), (7, 0));

            Assert.Equal("Recuento=8 | Suma=7.5 | Promedio=3.75 | Mín=2.5 | Máx=5", results.Stats);   // 5 y 2.5: lo demás no es un número
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    });

    [Fact]
    public void Sin_ningun_numero_solo_hay_recuento() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        await results.Select((0, 1), (1, 1), (3, 2));   // nombres y una ciudad nula

        Assert.Equal(1, results.Tab.SelectionStats.Count);
        Assert.Equal("Recuento", results.Tab.SelectionStats[0].Label);
    });

    [Fact]
    public void La_suma_de_decimales_no_arrastra_ruido_de_coma_flotante() => Ui.Run(async () =>
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var results = await ShowRows(new[] { "v" }, new object?[] { 0.1m }, new object?[] { 0.2m }, new object?[] { 0.3m });

            await results.Select((0, 0), (1, 0), (2, 0));

            Assert.Equal("Recuento=3 | Suma=0.6 | Promedio=0.2 | Mín=0.1 | Máx=0.3", results.Stats);
            Assert.Equal("Recuento=3 | Suma=0.6 | Promedio=0.2 | Mín=0.1 | Máx=0.3", results.StatsCopy);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    });

    [Fact]
    public void En_espanol_se_ve_con_separador_de_miles_y_se_copia_listo_para_pegar_en_Excel() => Ui.Run(async () =>
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("es-ES");
        try
        {
            using var results = await ShowRows(new[] { "v" }, new object?[] { 1234567.5 }, new object?[] { 2000 });

            await results.Select((0, 0), (1, 0));

            Assert.Equal("Recuento=2 | Suma=1.236.567,5 | Promedio=618.283,75 | Mín=2.000 | Máx=1.234.567,5", results.Stats);
            Assert.Equal("Recuento=2 | Suma=1236567,5 | Promedio=618283,75 | Mín=2000 | Máx=1234567,5", results.StatsCopy);   // sin separador de miles
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    });

    [Fact]
    public void Los_numeros_extremos_no_hacen_fallar_las_estadisticas() => Ui.Run(async () =>
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            using var results = await ShowRows(new[] { "v" },
                new object?[] { long.MaxValue }, new object?[] { long.MinValue }, new object?[] { double.MaxValue }, new object?[] { decimal.MaxValue },
                new object?[] { double.PositiveInfinity }, new object?[] { double.NaN });

            await results.Select((0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0));

            Assert.Equal(5, results.Tab.SelectionStats.Count);
            Assert.Equal("6", results.Tab.SelectionStats[0].CopyText);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    });

    [Fact]
    public void Cambiar_la_seleccion_avisa_solo_si_las_estadisticas_cambian() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);
        int changes = 0;
        results.Tab.StateChanged += _ => changes++;

        await results.Select((0, 3), (2, 3));
        int first = changes;

        // Volver a calcular con la misma selección no avisa de nada.
        var update = typeof(QueryTab).GetMethod("UpdateSelectionStats", Private)!;
        update.Invoke(results.Tab, new object[] { results.Grid });
        update.Invoke(results.Tab, new object[] { results.Grid });
        Assert.Equal(first, changes);

        await results.Select((0, 3), (4, 3));
        Assert.True(changes > first);
    });

    [Fact]
    public void Con_resultados_nuevos_las_estadisticas_anteriores_desaparecen() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);
        await results.Select((0, 3), (2, 3));
        Assert.NotEmpty(results.Tab.SelectionStats);

        results.Tab.SetText("SELECT 1 AS n;");
        await results.Tab.ExecuteAsync();

        Assert.Empty(results.Tab.SelectionStats);
    });

    // ---------- Seleccionar columnas ----------

    private static void SelectColumns(DataGrid grid, int firstDisplayIndex, int count, bool add) =>
        typeof(QueryTab).GetMethod("SelectColumnRange", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { grid, firstDisplayIndex, count, add });

    private static (int Row, int Column)[] Selected(DataGrid grid) =>
        grid.SelectedCells.Select(c => (grid.Items.IndexOf(c.Item), grid.Columns.IndexOf(c.Column))).OrderBy(c => c.Item2).ThenBy(c => c.Item1).ToArray();

    [Fact]
    public void Seleccionar_una_columna_o_varias_toma_todas_sus_filas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);

        SelectColumns(results.Grid, 1, 1, add: false);
        Assert.Equal(Enumerable.Range(0, 5).Select(r => (r, 1)), Selected(results.Grid));

        SelectColumns(results.Grid, 2, 2, add: false);   // dos columnas seguidas: sustituyen a la anterior
        Assert.Equal(10, results.Grid.SelectedCells.Count);
        Assert.Equal(new[] { 2, 3 }, results.Grid.SelectedCells.Select(c => results.Grid.Columns.IndexOf(c.Column)).Distinct().Order());

        SelectColumns(results.Grid, 0, 1, add: true);    // con Ctrl se añade
        Assert.Equal(15, results.Grid.SelectedCells.Count);
    });

    [Fact]
    public void Seleccionar_columnas_respeta_el_orden_en_que_estan_en_pantalla() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, People);
        results.Grid.Columns[3].DisplayIndex = 0;   // el usuario arrastró "saldo" al principio

        SelectColumns(results.Grid, 0, 1, add: false);

        Assert.All(results.Grid.SelectedCells, cell => Assert.Equal(3, results.Grid.Columns.IndexOf(cell.Column)));
        Assert.Equal(5, results.Grid.SelectedCells.Count);
    });

    [Fact]
    public void Seleccionar_una_columna_sin_filas_no_falla() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT 1 AS n WHERE 0;");

        SelectColumns(results.Grid, 0, 1, add: false);

        Assert.Empty(results.Grid.SelectedCells);
    });

    [Fact]
    public void Seleccionar_una_columna_de_muchas_filas_es_inmediato() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        // Si WPF cambiara su interior y la vía rápida dejara de valer, el respaldo (celda a celda) tardaría minutos.
        using var results = await Show(db, "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 200000) SELECT x, x * 2 AS doble FROM c;");
        Assert.Equal(200000, results.Grid.Items.Count);

        var watch = Stopwatch.StartNew();
        SelectColumns(results.Grid, 1, 1, add: false);

        Assert.Equal(200000, results.Grid.SelectedCells.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Tardó {watch.Elapsed}.");
    });

    // ---------- Varios resultados y columnas repetidas ----------

    [Fact]
    public void Varios_resultados_se_apilan_cada_uno_con_su_cuadricula_y_su_limite_de_alto() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT 1 AS a; SELECT 'x' AS b, 'y' AS c; SELECT 3 AS d;");

        Assert.Equal(3, results.Grids.Count);
        Assert.Equal(new[] { 1, 2, 1 }, results.Grids.Select(g => g.Columns.Count));
        Assert.All(results.Grids, grid => Assert.True(grid.MaxHeight < double.PositiveInfinity));
    });

    [Fact]
    public void Las_columnas_con_el_mismo_nombre_muestran_cada_una_su_valor() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var results = await Show(db, "SELECT 1 AS x, 2 AS x, 3 AS x;");

        Assert.Equal(new object?[] { 1L, 2L, 3L }, results.Grid.Items.Cast<object?[]>().Single());
        Assert.Equal(new[] { "x", "x", "x" }, results.Grid.Columns.Select(c => (string)c.Header));
    });
}
