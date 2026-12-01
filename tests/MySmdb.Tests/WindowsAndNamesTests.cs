using System.Windows;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>Llevar pestañas y grupos a una ventana elegida, ponerles nombre y los textos de los menús.</summary>
[Collection("Ejecución de consultas")]
public class WindowsAndNamesTests
{
    private const string Setup = "CREATE TEMP TABLE marca (n INTEGER); INSERT INTO marca VALUES (7);";
    private const string Read = "SELECT * FROM marca;";

    private static ConnectionProfile Unique(SqliteDb db) =>
        new() { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = "nombres-" + Guid.NewGuid().ToString("N")[..8] };

    private static void Open(MenuItem menu) => menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu));
    private static void Open(ContextMenu menu) => menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
    private static string[] Headers(ItemsControl menu) => menu.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray();

    // ---------- Ventanas ----------

    [Fact]
    public void Las_ventanas_se_numeran_con_el_primer_numero_libre() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(), c = groups.NewTab(), d = groups.NewTab();
        Assert.Equal(new[] { "Ventana principal" }, groups.Main.WindowNames);

        foreach (var tab in new[] { a, b, c }) groups.Main.Call("MoveToArea", groups.Entry(tab), null);
        Assert.Equal(new[] { "Ventana principal", "Ventana 2", "Ventana 3", "Ventana 4" }, groups.Main.WindowNames);

        // Al vaciarse la 3, su número queda libre para la siguiente.
        groups.Main.Call("MoveToArea", groups.Entry(b), groups.Main.AreaNamed("Ventana principal"));
        Assert.Equal(new[] { "Ventana principal", "Ventana 2", "Ventana 4" }, groups.Main.WindowNames);
        groups.Main.Call("MoveToArea", groups.Entry(d), null);
        Assert.Equal(new[] { "Ventana principal", "Ventana 2", "Ventana 4", "Ventana 3" }, groups.Main.WindowNames);
        groups.CloseAll();
    });

    [Fact]
    public void Una_pestana_va_a_la_ventana_elegida_y_su_grupo_la_sigue_a_donde_vaya() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var other = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(other), null);           // Ventana 2
        groups.Main.Call("MoveToArea", groups.Entry(second), null);          // Ventana 3

        // A una ventana que ya existe, no a una nueva.
        groups.Main.Call("MoveToArea", groups.Entry(second), groups.Main.AreaNamed("Ventana 2"));

        Assert.Equal(("Ventana 2", "Ventana 2", "Ventana principal"), (groups.Main.WindowOf(other), groups.Main.WindowOf(second), groups.Main.WindowOf(first)));
        Assert.DoesNotContain("Ventana 3", groups.Main.WindowNames);
        Assert.Same(group, second.Group);
        Assert.Equal(Ok, await Run(second, Read));   // la sesión es la misma esté en la ventana que esté
        groups.CloseAll();
    });

    [Fact]
    public void Llevarla_a_donde_ya_esta_o_a_una_ventana_que_ya_no_existe_no_hace_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(b), null);
        var closed = groups.Main.AreaNamed("Ventana 2");
        groups.Main.Call("MoveToArea", groups.Entry(b), groups.Main.AreaNamed("Ventana principal"));   // la 2 se vacía y desaparece

        groups.Main.Call("MoveToArea", groups.Entry(a), groups.Main.AreaNamed("Ventana principal"));
        groups.Main.Call("MoveToArea", groups.Entry(a), closed);

        Assert.Equal(new[] { "Ventana principal" }, groups.Main.WindowNames);
        Assert.Equal(new[] { a, b }, groups.Main.Tabs);
        Assert.Equal("Ventana principal", groups.Main.WindowOf(a));
        groups.CloseAll();
    });

    [Fact]
    public void Un_grupo_entero_va_a_una_ventana_nueva_con_su_sesion_y_su_orden() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var third = groups.NewTab();
        groups.Add(third, group);
        var alone = groups.NewTab();

        groups.Main.Call("MoveGroupToArea", group, null);

        Assert.All(new[] { first, second, third }, tab => Assert.Equal("Ventana 2", groups.Main.WindowOf(tab)));
        Assert.Equal("Ventana principal", groups.Main.WindowOf(alone));
        Assert.Equal(new[] { first, second, third }, groups.Main.Tabs.Where(t => t.Group == group));
        Assert.All(new[] { first, second, third }, tab => Assert.Same(group, tab.Group));
        Assert.Equal(Ok, await Run(third, Read));
        Assert.Equal(Failed, await Run(alone, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Un_grupo_repartido_en_varias_ventanas_se_reune_en_la_que_se_elige() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var third = groups.NewTab();
        groups.Add(third, group);
        groups.Main.Call("MoveToArea", groups.Entry(second), null);                   // Ventana 2
        groups.Main.Call("MoveToArea", groups.Entry(third), null);                    // Ventana 3

        groups.Main.Call("MoveGroupToArea", group, groups.Main.AreaNamed("Ventana 3"));

        Assert.All(new[] { first, second, third }, tab => Assert.Equal("Ventana 3", groups.Main.WindowOf(tab)));
        Assert.Equal(new[] { "Ventana principal", "Ventana 3" }, groups.Main.WindowNames);   // la principal siempre queda; la 2 se vació

        // Si ya están todas ahí, no hace nada (ni abre otra ventana).
        groups.Main.Call("MoveGroupToArea", group, groups.Main.AreaNamed("Ventana 3"));
        Assert.Equal(new[] { "Ventana principal", "Ventana 3" }, groups.Main.WindowNames);
        groups.CloseAll();
    });

    [Fact]
    public void Llevar_un_grupo_a_la_ventana_donde_ya_esta_no_reune_sus_paneles() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(), c = groups.NewTab();
        var group = groups.Create(a);
        groups.Add(b, group);
        groups.Select(b);
        groups.Main.Call("SplitToward", true, true);   // b solo a la derecha; a y c a la izquierda
        object PaneOfTab(QueryTab tab) => groups.Entry(tab).GetType().GetProperty("Group")!.GetValue(groups.Entry(tab))!;
        Assert.NotSame(PaneOfTab(a), PaneOfTab(b));

        groups.Main.Call("MoveGroupToArea", group, groups.Main.AreaNamed("Ventana principal"));

        Assert.NotSame(PaneOfTab(a), PaneOfTab(b));    // ya estaban en esa ventana: cada una sigue en su panel
        Assert.Same(PaneOfTab(a), PaneOfTab(c));
        Assert.Equal(new[] { "Ventana principal" }, groups.Main.WindowNames);
        groups.CloseAll();
    });

    [Fact]
    public void Un_grupo_plegado_llega_visible_y_una_consulta_en_marcha_no_se_interrumpe() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair(Setup);
        var alone = groups.NewTab();
        var running = await Start(first);
        groups.Main.Call("ToggleCollapsed", group);
        Assert.True(group.Collapsed);

        groups.Main.Call("MoveGroupToArea", group, null);

        Assert.True(first.IsRunning);
        Assert.False(group.Collapsed);   // en una ventana sin otra pestaña a la vista, no puede quedar plegado
        Assert.Equal("Ventana principal", groups.Main.WindowOf(alone));
        first.Cancel();
        await running;
        Assert.Equal(Ok, await Run(second, Read));
        groups.CloseAll();
    });

    [Fact]
    public void Mover_un_grupo_que_ya_no_tiene_pestanas_no_hace_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var group = groups.Create(tab);
        groups.Close(tab);

        groups.Main.Call("MoveGroupToArea", group, null);

        Assert.Equal(new[] { "Ventana principal" }, groups.Main.WindowNames);
    });

    [Fact]
    public void El_submenu_de_ventanas_ofrece_una_nueva_y_las_demas() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab mine = groups.NewTab(), other = groups.NewTab(), strange = groups.NewTab();
        Assert.True(strange.Rename("mi_consulta"));
        groups.Main.Call("MoveToArea", groups.Entry(other), null);
        groups.Main.Call("MoveToArea", groups.Entry(strange), groups.Main.AreaNamed("Ventana 2"));
        var menu = new MenuItem();

        // Desde la principal: la nueva y la 2, con lo que muestra (el "_" duplicado para que no sea tecla de acceso).
        groups.Main.Call("FillWindowsMenu", menu, groups.Main.AreaNamed("Ventana principal"), (Action<object?>)(_ => { }));
        Assert.Equal(new[] { "Ventana nueva", "Ventana 2  (mi__consulta)" }, Headers(menu));

        // Desde la 2: la nueva y la principal; no se ofrece donde ya está.
        groups.Main.Call("FillWindowsMenu", menu, groups.Main.AreaNamed("Ventana 2"), (Action<object?>)(_ => { }));
        Assert.Equal(new[] { "Ventana nueva", "Ventana principal  (" + mine.Title + ")" }, Headers(menu));
        groups.CloseAll();
    });

    [Fact]
    public void El_menu_Ventana_ofrece_las_ventanas_para_la_pestana_actual() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(b), null);
        groups.Select(a);
        var item = (MenuItem)groups.Main.Window.FindName("MoveToWindowMenuItem");

        groups.Main.Call("WindowMenu_SubmenuOpened", null, new RoutedEventArgs());

        Assert.True(item.IsEnabled);
        Assert.Equal(new[] { "Ventana nueva", "Ventana 2  (" + b.Title + ")" }, Headers(item));
        groups.CloseAll();
    });

    [Fact]
    public void La_ventana_flotante_lleva_su_nombre_en_el_titulo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(b), null);

        var area = groups.Main.AreaNamed("Ventana 2");
        var window = (Window)area.GetType().GetProperty("Window")!.GetValue(area)!;
        Assert.StartsWith("Ventana 2 · " + b.Title, window.Title);
        groups.CloseAll();
    });

    // ---------- Nombre de la pestaña ----------

    [Fact]
    public void Una_pestana_sin_archivo_se_renombra_y_sus_vistas_la_siguen() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();

        Assert.True(groups.Main.Call("SetTabName", groups.Entry(tab), "  Caso 1: precondiciones  ") is true);
        Assert.Equal("Caso 1: precondiciones", tab.Title);
        Assert.Contains("Caso 1: precondiciones", ((TextBlock)groups.Entry(tab).GetType().GetProperty("Title")!.GetValue(groups.Entry(tab))!).Text);

        groups.Main.Call("DuplicateView", groups.Entry(tab), true);
        var copy = groups.Main.Selected!;
        Assert.Equal(("Caso 1: precondiciones", ":1"), (copy.Title, tab.ViewSuffix));
        Assert.True(copy.Rename("Caso 1"));
        Assert.Equal("Caso 1", tab.Title);   // un solo script, un solo nombre
        groups.CloseAll();
    });

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Un_nombre_vacio_no_cambia_nada(string name) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var tab = new QueryTab(db.Profile, "main", "Consulta7.sql");

        Assert.False(tab.Rename(name));
        Assert.Equal("Consulta7.sql", tab.Title);
        tab.Close();
    });

    [Fact]
    public void Una_pestana_con_archivo_se_llama_como_su_archivo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        tab.SqlEditor.Document.Insert(0, "SELECT 1;");
        Assert.True(tab.CanRename);
        tab.Rename("Mi consulta");

        // Al guardarla pasa a llamarse como el archivo y ya no se renombra.
        tab.SaveFile(folder.File("guardada.sql"));

        Assert.False(tab.CanRename);
        Assert.False(tab.Rename("Otro nombre"));
        Assert.Equal("guardada.sql", tab.Title);
        Assert.False(groups.Main.Call("SetTabName", groups.Entry(tab), "Otro nombre") is true);
        groups.CloseAll();
    });

    [Theory]
    [InlineData("Caso 1: pre/post?", "Caso 1_ pre_post_")]
    [InlineData("a<b>c|d*e\"f", "a_b_c_d_e_f")]
    [InlineData("  nombre...  ", "nombre")]
    [InlineData("Consulta1.sql", "Consulta1.sql")]
    [InlineData("", "consulta")]
    [InlineData("   ", "consulta")]
    [InlineData("...", "consulta")]
    [InlineData("C:\\temp\\x", "C__temp_x")]
    public void La_propuesta_de_archivo_sale_del_nombre_sin_caracteres_invalidos(string title, string expected) =>
        Assert.Equal(expected, MainWindow.SuggestedFileName(title));

    [Fact]
    public void La_propuesta_de_archivo_no_pasa_de_cien_caracteres_ni_termina_en_punto()
    {
        string name = MainWindow.SuggestedFileName(new string('a', 99) + ". . . extra");
        Assert.True(name.Length <= 100);
        Assert.False(name.EndsWith('.') || name.EndsWith(' '));
        Assert.Equal(100, MainWindow.SuggestedFileName(new string('x', 300)).Length);
    }

    [Fact]
    public void El_nombre_puesto_a_una_consulta_sin_guardar_vuelve_al_reabrir() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        var profile = Unique(db);
        var before = new Groups(profile);
        QueryTab named = before.NewTab(), plain = before.NewTab(), saved = before.NewTab();
        foreach (var tab in new[] { named, plain, saved }) tab.SqlEditor.Document.Insert(0, "-- texto\n");
        named.Rename("Postcondiciones");
        saved.SaveFile(folder.File("en_disco.sql"));
        before.Main.Call("Window_Closing", null, new System.ComponentModel.CancelEventArgs());

        var after = new Groups(profile);
        after.Main.Call("RestoreSession", profile, "main", null);

        var titles = after.Main.Tabs.Select(t => t.Title).ToList();
        Assert.Equal(3, titles.Count);
        Assert.Contains("Postcondiciones", titles);
        Assert.Contains("en_disco.sql", titles);
        Assert.Contains(plain.Title, titles);   // la que no se renombró conserva su nombre de siempre
        after.CloseAll();
    });

    // ---------- Textos de los menús ----------

    private static IEnumerable<MenuItem> AllItems(ItemsControl menu) =>
        menu.Items.OfType<MenuItem>().SelectMany(i => new[] { i }.Concat(AllItems(i)));

    [Fact]
    public void Ningun_menu_habla_de_dividir_y_todos_tienen_su_icono() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var main = (Menu)groups.Main.Window.FindName("MainMenu");
        var tabMenu = ((Border)groups.Entry(tab).GetType().GetProperty("Header")!.GetValue(groups.Entry(tab))!).ContextMenu!;
        Open(tabMenu);

        var headers = AllItems(main).Concat(AllItems(tabMenu)).Select(i => i.Header as string ?? "").ToList();

        Assert.DoesNotContain(headers, h => h.Contains("ividir") || h.Contains("ivisión"));
        Assert.Contains("Paneles: _izquierda / derecha", headers);
        Assert.Contains("Paneles: a_rriba / abajo", headers);
        Assert.Contains("_Un solo panel", headers);
        Assert.Contains("Paneles: izquierda / derecha", headers);
        Assert.Contains("Un solo panel", headers);
        foreach (string header in new[] { "Paneles: izquierda / derecha", "Paneles: arriba / abajo", "Un solo panel", "Mover a una ventana" })
            Assert.NotNull(MenuIcons.Find(header));
        groups.CloseAll();
    });

    [Fact]
    public void El_menu_de_la_pestana_ofrece_cambiar_nombre_solo_si_no_tiene_archivo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        var groups = new Groups(db.Profile);
        QueryTab plain = groups.NewTab(), saved = groups.NewTab();
        saved.SaveFile(folder.File("x.sql"));

        MenuItem Rename(QueryTab tab)
        {
            var menu = ((Border)groups.Entry(tab).GetType().GetProperty("Header")!.GetValue(groups.Entry(tab))!).ContextMenu!;
            Open(menu);
            return menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Cambiar nombre...");
        }

        Assert.True(Rename(plain).IsEnabled);
        var disabled = Rename(saved);
        Assert.False(disabled.IsEnabled);
        Assert.Contains("Guardar como", (string)disabled.ToolTip);
        Assert.Equal("F2", disabled.InputGestureText);
        groups.CloseAll();
    });
}
