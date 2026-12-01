using System.Windows;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>Grupos de sesión cuando algo falla, se interrumpe o se pide en mal momento.</summary>
[Collection("Ejecución de consultas")]   // cambian ajustes comunes de ejecución: no en paralelo
public class SessionGroupFailureTests
{
    private const string Setup = "CREATE TEMP TABLE marca (n INTEGER); INSERT INTO marca VALUES (7);";
    private const string Read = "SELECT * FROM marca;";

    /// <summary>Una conexión SQLite con nombre propio, para distinguirla de otra.</summary>
    private static ConnectionProfile Named(SqliteDb db, string alias) =>
        new() { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = alias };

    // ---------- Errores ----------

    [Fact]
    public void Un_error_de_SQL_no_pierde_la_sesion_ni_la_deja_ocupada() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);

        foreach (string wrong in new[] { "SELECT * FROM no_existe;", "SELEC 1;", "INSERT INTO marca VALUES (1); SELECT no_hay FROM marca;" })
        {
            Assert.Equal(Failed, await Run(first, wrong));
            Assert.Null(group.Session.Owner);
            Assert.Equal(Ok, await Run(second, Read));
            Assert.DoesNotContain(Reopened, MessagesOf(second));
        }
        groups.CloseAll();
    });

    [Fact]
    public void Un_plan_que_falla_libera_la_sesion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);

        first.SetText("SELECT * FROM no_existe;");
        await first.ExplainAsync();

        Assert.Null(group.Session.Owner);
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("-- solo un comentario")]
    [InlineData("/* nada */ ;;")]
    public void Sin_nada_que_ejecutar_no_se_reserva_la_sesion(string script) => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);

        first.SetText(script);
        await first.ExecuteAsync();
        await first.ExplainAsync();
        await first.ExecuteCurrentStatementAsync();

        Assert.False(first.IsRunning);
        Assert.Null(group.Session.Owner);
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Si_la_conexion_no_se_puede_abrir_no_queda_ocupada_ni_avisa_de_una_sesion_perdida() => Ui.Run(async () =>
    {
        using var folder = new TempFolder();
        var broken = new ConnectionProfile { Kind = DbKind.Sqlite, FilePath = folder.File(@"no\existe\base.db"), Database = "main", Alias = "rota" };
        var groups = new Groups(broken);
        var first = groups.NewTab();
        var group = groups.Create(first);
        var second = groups.NewTab();
        groups.Add(second, group);

        foreach (var tab in new[] { first, second, first })
        {
            Assert.Equal(Failed, await Run(tab, "SELECT 1;"));
            Assert.Null(group.Session.Owner);
            Assert.False(tab.IsRunning);
            // Nunca llegó a abrirse: ni hay sesión perdida que avisar ni "se perdió la conexión".
            Assert.DoesNotContain(Reopened, MessagesOf(tab));
            Assert.DoesNotContain("La conexión se perdió", MessagesOf(tab));
        }
        Assert.Empty(groups.Questions);
        groups.CloseAll();
    });

    [Fact]
    public void Reiniciar_la_conexion_pierde_las_temporales_y_se_avisa_una_sola_vez() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (_, first, second) = await groups.Pair(Setup);

        // Como al editar la conexión: la ventana reinicia cada pestaña, y comparten sesión.
        first.ResetConnection();
        second.ResetConnection();

        Assert.Equal(Failed, await Run(second, Read));
        Assert.Contains(Reopened, MessagesOf(second));
        Assert.Equal(Failed, await Run(first, Read));
        Assert.DoesNotContain(Reopened, MessagesOf(first));
        groups.CloseAll();
    });

    // ---------- En mal momento ----------

    [Fact]
    public void Con_la_sesion_ocupada_no_se_reinicia_la_conexion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var running = await Start(first);

        second.ResetConnection();
        Assert.True(group.Session.IsOpen);

        first.Cancel();
        await running;
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Fact]
    public void La_pestana_que_esta_ejecutando_no_se_puede_mover_ni_desagrupar() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var other = groups.Create(groups.NewTab());
        var running = await Start(first);
        int asked = groups.Questions.Count;

        groups.Remove(first);
        groups.Add(first, other);
        groups.Main.Call("Ungroup", group);
        first.LeaveGroup();   // tampoco sin pasar por la ventana
        first.JoinGroup(other);

        Assert.Same(group, first.Group);
        Assert.Same(group, second.Group);
        Assert.Same(group.Session, first.Session);
        Assert.Equal(asked, groups.Questions.Count);

        // La que está parada sí puede salir, y en su sesión nueva ejecuta sin esperar a nadie.
        groups.Remove(second);
        Assert.Null(second.Group);
        Assert.Equal(Ok, await Run(second, "SELECT 1;"));
        Assert.True(first.IsRunning);

        first.Cancel();
        await running;
        Assert.Equal(Ok, await Run(first, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Pedir_dos_veces_la_misma_ejecucion_no_la_lanza_de_nuevo() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, _) = await groups.Pair(Setup);
        var running = await Start(first);

        await first.ExecuteAsync();
        await first.ExplainAsync();
        Assert.True(first.IsRunning);
        Assert.Same(first, group.Session.Owner);

        first.Cancel();
        await running;
        Assert.Equal(Cancelled, first.StatusText);
        Assert.Null(group.Session.Owner);
        groups.CloseAll();
    });

    [Fact]
    public void Mientras_una_pestana_ejecuta_las_demas_no_pueden_cambiar_de_base() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var alone = groups.NewTab();
        var combo = (ComboBox)groups.Main.Window.FindName("DatabaseCombo");
        var execute = (Button)groups.Main.Window.FindName("ExecuteButton");

        groups.Select(second);
        var running = await Start(first);
        Assert.False(combo.IsEnabled);
        Assert.True(execute.IsEnabled);   // se puede pulsar: lo que hace es explicar por qué no ejecuta
        groups.Select(alone);
        Assert.True(combo.IsEnabled);

        // Al cerrarse la que ejecutaba, la sesión se libera después; el desplegable debe enterarse solo.
        groups.Select(second);
        groups.Close(first);
        await running;
        await Until(() => group.Session.Owner == null, "que se libere la sesión");
        Assert.True(combo.IsEnabled);
        groups.CloseAll();
    });

    // ---------- Cierres ----------

    [Fact]
    public void Cerrar_todas_las_pestanas_con_una_en_marcha_acaba_cerrando_la_conexion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var running = await Start(first);

        groups.Close(second);
        Assert.True(group.Session.IsOpen);   // la sigue usando la primera
        groups.Close(first);
        await running;

        Assert.Empty(group.Session.Members);
        Assert.Null(group.Session.Owner);
        Assert.Null(group.Session.Connection);
        Assert.Empty(groups.Main.Tabs);
    });

    [Fact]
    public void Cerrar_dos_veces_una_pestana_no_cierra_la_sesion_de_las_demas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);

        groups.Close(first);
        first.Close();
        first.Close();

        Assert.True(group.Session.IsOpen);
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Al_llegar_al_tope_de_filas_el_grupo_conserva_su_sesion() => Ui.Run(async () =>
    {
        int previous = QueryTab.MaxRows;
        QueryTab.MaxRows = 5;
        try
        {
            using var db = new SqliteDb();
            var groups = new Groups(db.Profile);
            var (group, first, second) = await groups.Pair(Setup);

            Assert.Equal(Ok, await Run(first, "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 100000) SELECT x FROM c;"));
            Assert.Equal(5, first.RowCount);
            Assert.Null(group.Session.Owner);
            Assert.Equal(Ok, await Run(second, Read));
            groups.CloseAll();
        }
        finally
        {
            QueryTab.MaxRows = previous;
        }
    });

    // ---------- Conexiones ----------

    [Fact]
    public void No_se_agrupa_con_otra_conexion_ni_sin_conexion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var otherDb = new SqliteDb();
        var groups = new Groups(Named(db, "ventas"));
        var elsewhere = Named(otherDb, "compras");
        groups.Main.AddConnection(elsewhere, "main");
        var group = groups.Create(groups.NewTab());
        var foreign = groups.NewTab(elsewhere, "main");
        var offline = groups.NewTab(ConnectionProfile.Offline, null);

        groups.Add(foreign, group);
        groups.Add(offline, group);

        Assert.Null(foreign.Group);
        Assert.Null(offline.Group);
        Assert.Null(groups.Main.Call("CreateSessionGroup", groups.Entry(offline)));
        Assert.Single(group.Session.Members);
        Assert.Empty(groups.Questions);
        groups.CloseAll();
    });

    [Fact]
    public void Cambiar_de_conexion_desde_el_desplegable_se_confirma_antes_de_salir_del_grupo() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var otherDb = new SqliteDb();
        var groups = new Groups(Named(db, "ventas"));
        var elsewhere = Named(otherDb, "compras");
        groups.Main.AddConnection(elsewhere, "main");
        var (group, first, second) = await groups.Pair(Setup);
        groups.Select(second);
        var combo = (ComboBox)groups.Main.Window.FindName("DatabaseCombo");
        object Target(string connection) => combo.Items.Cast<object>().Single(i => i.ToString()!.Contains($"({connection})"));

        // Que no: todo sigue como estaba, también el desplegable.
        groups.Answer = false;
        int asked = groups.Questions.Count;
        combo.SelectedItem = Target("compras");
        await Ui.Settle();
        Assert.Equal(asked + 1, groups.Questions.Count);
        Assert.Same(group, second.Group);
        Assert.Same(groups.Profile, second.Profile);
        Assert.Equal(Target("ventas"), combo.SelectedItem);

        groups.Answer = true;
        combo.SelectedItem = Target("compras");
        await Until(() => second.Profile == elsewhere, "que la pestaña cambie de conexión");
        Assert.Null(second.Group);
        Assert.NotSame(group.Session, second.Session);
        Assert.Single(group.Session.Members);
        Assert.Equal(Ok, await Run(first, Read));   // el grupo no se enteró
        groups.CloseAll();
    });

    // ---------- Respuestas negativas, nombres y menús ----------

    [Fact]
    public void Responder_que_no_deja_el_grupo_como_estaba() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        groups.Answer = false;

        groups.Main.Call("Ungroup", group);
        groups.Remove(first);

        Assert.Equal(2, groups.Questions.Count);
        Assert.All(groups.Main.Tabs, tab => Assert.Same(group, tab.Group));
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Los_nombres_no_se_repiten_se_reutilizan_y_los_colores_no_se_agotan() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tabs = Enumerable.Range(0, 11).Select(_ => groups.NewTab()).ToList();
        var first = groups.Create(tabs[0]);
        var second = groups.Create(tabs[1]);

        // El primer nombre y su color quedan libres al deshacer ese grupo.
        groups.Main.Call("Ungroup", first);
        var again = groups.Create(tabs[2]);
        Assert.Equal(("Grupo 1", first.Color), (again.Name, again.Color));

        // Más grupos que colores: se repiten colores, nunca nombres.
        var created = tabs.Skip(3).Select(groups.Create).Append(second).Append(again).ToList();
        Assert.Equal(10, created.Select(g => g.Name).Distinct().Count());
        Assert.All(created, g => Assert.InRange(g.Color, 0, SessionGroup.ColorNames.Length - 1));
        Assert.Equal(SessionGroup.ColorNames.Length, created.Select(g => g.Color).Distinct().Count());

        // Una pestaña ya agrupada no origina otro grupo.
        Assert.Null(groups.Main.Call("CreateSessionGroup", groups.Entry(tabs[1])));
        Assert.Same(second, tabs[1].Group);
        groups.CloseAll();
    });

    [Fact]
    public void El_submenu_solo_ofrece_lo_que_se_puede_hacer() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var otherDb = new SqliteDb();
        var groups = new Groups(Named(db, "ventas"));
        var elsewhere = Named(otherDb, "compras");
        groups.Main.AddConnection(elsewhere, "main");
        var grouped = groups.NewTab();
        var group = groups.Create(grouped);
        group.Name = "mi_grupo";
        groups.Create(groups.NewTab(elsewhere, "main"));   // de otra conexión: no se ofrece
        var alone = groups.NewTab();
        var offline = groups.NewTab(ConnectionProfile.Offline, null);

        (MenuItem Menu, Dictionary<string, bool> Options) Fill(QueryTab tab)
        {
            var menu = new MenuItem();
            groups.Main.Call("FillSessionMenu", menu, groups.Entry(tab));
            return (menu, menu.Items.Cast<MenuItem>().ToDictionary(i => (string)i.Header, i => i.IsEnabled));
        }

        // El "_" del nombre se duplica para que el menú no lo tome como tecla de acceso.
        Assert.Equal(new Dictionary<string, bool> { ["Nuevo grupo con esta pestaña"] = true, ["Añadir a \"mi__grupo\""] = true }, Fill(alone).Options);
        Assert.Equal(new Dictionary<string, bool> { ["Quitar del grupo"] = true }, Fill(grouped).Options);
        var (disabled, none) = Fill(offline);
        Assert.False(disabled.IsEnabled);
        Assert.Empty(none);

        var running = await Start(grouped);
        Assert.Equal(new Dictionary<string, bool> { ["Quitar del grupo"] = false }, Fill(grouped).Options);
        grouped.Cancel();
        await running;
        groups.CloseAll();
    });

    // ---------- Franjas: plegado, paneles y arrastre ----------

    [Fact]
    public void Con_la_vista_dividida_no_se_pliega_si_algun_panel_quedaria_vacio() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(), c = groups.NewTab();
        var group = groups.Create(a);
        groups.Add(b, group);
        groups.Select(c);
        groups.Main.Call("SplitToward", true, true);   // c sola a la derecha; el grupo, a la izquierda

        groups.Main.Call("ToggleCollapsed", group);

        Assert.False(group.Collapsed);
        Assert.All(groups.Main.Tabs, tab => Assert.True(groups.Main.IsShown(tab)));

        // Pasar una del grupo al otro panel no la saca de él, y sigue sin poder plegarse (la izquierda se vaciaría).
        groups.Select(b);
        groups.Main.Call("MoveActiveToOtherGroup");
        Assert.Same(group, b.Group);
        Assert.Same(a.Session, b.Session);
        groups.Main.Call("ToggleCollapsed", group);
        Assert.False(group.Collapsed);
        groups.CloseAll();
    });

    [Fact]
    public void Un_plegado_rechazado_no_cambia_la_pestana_que_se_esta_viendo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), alone = groups.NewTab(), b = groups.NewTab();
        var group = groups.Create(a);
        groups.Add(b, group);
        groups.Select(b);
        groups.Main.Call("SplitToward", true, true);   // b sola a la derecha; a y la suelta, a la izquierda
        groups.Select(a);

        // La izquierda tendría otra que enseñar, pero la derecha no: se rechaza sin mover nada en ninguna.
        groups.Main.Call("ToggleCollapsed", group);

        Assert.False(group.Collapsed);
        Assert.Same(a, groups.Main.Selected);
        Assert.NotSame(alone, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Una_consulta_nueva_en_un_grupo_plegado_lo_despliega() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var a = groups.NewTab();
        var group = groups.Create(a);
        var alone = groups.NewTab();
        groups.Main.Call("ToggleCollapsed", group);
        Assert.True(group.Collapsed);

        var pane = groups.Entry(alone).GetType().GetProperty("Group")!.GetValue(groups.Entry(alone));
        groups.Main.Call("NewQueryInGroup", group, pane);

        Assert.False(group.Collapsed);
        var created = groups.Main.Selected!;
        Assert.Same(group, created.Group);
        Assert.Equal(new[] { a, created, alone }, groups.Main.Tabs);
        groups.CloseAll();
    });

    [Fact]
    public void Arrastrar_donde_no_se_puede_no_cambia_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab pinned = groups.NewTab(), a = groups.NewTab(), b = groups.NewTab(), alone = groups.NewTab();
        groups.Main.Call("TogglePin", groups.Entry(pinned));
        var group = groups.Create(a);
        groups.Add(b, group);
        var before = groups.Main.Tabs;

        DragDropEffects Drag(QueryTab source, QueryTab target, bool pastMiddle) =>
            (DragDropEffects)groups.Main.Call("DragTabOver", groups.Entry(source), groups.Entry(target), pastMiddle)!;

        Assert.Equal(DragDropEffects.None, Drag(a, alone, true));       // sacar del grupo
        Assert.Equal(DragDropEffects.None, Drag(a, pinned, false));     // a las ancladas
        Assert.Equal(DragDropEffects.None, Drag(pinned, alone, true));  // fuera de las ancladas

        // La etiqueta tampoco va a las ancladas.
        var dragType = typeof(MainWindow).GetNestedType("GroupDrag", System.Reflection.BindingFlags.NonPublic)!;
        var drag = Activator.CreateInstance(dragType)!;
        dragType.GetProperty("Group")!.SetValue(drag, group);
        dragType.GetProperty("Pane")!.SetValue(drag, groups.Entry(a).GetType().GetProperty("Group")!.GetValue(groups.Entry(a)));
        Assert.Equal(DragDropEffects.None, (DragDropEffects)groups.Main.Call("DragGroupOver", drag, groups.Entry(pinned), true)!);

        Assert.Equal(before, groups.Main.Tabs);
        Assert.Same(group, a.Group);
        Assert.Null(alone.Group);

        // Y lo que sí se puede: reordenar dentro del grupo y que la etiqueta salte a la suelta.
        IEnumerable<QueryTab> Unpinned() => groups.Main.Tabs.Where(t => t != pinned);
        Assert.Equal(DragDropEffects.Move, Drag(a, b, true));
        Assert.Equal(new[] { b, a, alone }, Unpinned());
        groups.Main.Call("DragGroupOver", drag, groups.Entry(alone), true);
        Assert.Equal(new[] { alone, b, a }, Unpinned());
        groups.CloseAll();
    });

    [Fact]
    public void Una_vista_duplicada_entra_en_el_grupo_y_cerrarla_no_toca_la_sesion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);

        groups.Main.Call("DuplicateView", groups.Entry(first), true);
        var copy = groups.Main.Selected!;
        Assert.NotSame(first, copy);
        Assert.Same(group, copy.Group);
        Assert.Equal(Ok, await Run(copy, Read));

        groups.Close(copy);
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });
}
