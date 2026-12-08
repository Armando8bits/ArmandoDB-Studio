using System.Windows;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>La pestaña "Grupos" del panel izquierdo: qué muestra, cómo se mantiene al día y lo que se puede hacer desde ella.</summary>
[Collection("Ejecución de consultas")]
public class GroupsViewTests
{
    private static TreeView Tree(Groups groups) => (TreeView)groups.Main.Window.FindName("GroupsTree");

    private static string TextOf(TreeViewItem item) =>
        ((TextBlock)((Panel)item.Header).Children.OfType<TextBlock>().Single()).Text;

    /// <summary>El árbol como líneas con sangría, para compararlo de un vistazo.</summary>
    private static List<string> Lines(ItemsControl parent, int depth = 0) =>
        parent.Items.OfType<TreeViewItem>().SelectMany(i => new[] { new string(' ', depth * 2) + TextOf(i) }.Concat(Lines(i, depth + 1))).ToList();

    private static IEnumerable<TreeViewItem> Flat(ItemsControl parent) =>
        parent.Items.OfType<TreeViewItem>().SelectMany(i => new[] { i }.Concat(Flat(i)));

    private static TreeViewItem Find(Groups groups, Func<string, bool> text) => Flat(Tree(groups)).Single(i => text(TextOf(i)));

    private static string[] Headers(ItemsControl menu) => menu.Items.OfType<MenuItem>().Select(i => (string)i.Header).ToArray();

    private static void Open(ContextMenu menu) => menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));

    private static Task<Groups> Prepared(SqliteDb db, out QueryTab pre, out QueryTab exec, out QueryTab post, out QueryTab other, out SessionGroup group)
    {
        var groups = new Groups(db.Profile);
        pre = groups.NewTab();
        exec = groups.NewTab();
        post = groups.NewTab();
        other = groups.NewTab();
        pre.Rename("Precondiciones");
        exec.Rename("Ejecutar SP");
        post.Rename("Postcondiciones");
        other.Rename("Otra");
        group = groups.Create(pre);
        group.Name = "Caso 1";
        groups.Add(exec, group);
        groups.Add(post, group);
        return Task.FromResult(groups);
    }

    [Fact]
    public void Muestra_cada_ventana_con_sus_grupos_y_las_pestanas_sueltas_aparte() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out _, out var exec, out _, out var other, out var group);
        var second = groups.NewTab();
        second.Rename("Caso 2 - todo");
        var another = groups.Create(second);
        another.Name = "Caso 2";
        groups.Main.Call("MoveGroupToArea", another, null);
        groups.Main.Call("ShowLeftTab", true);

        Assert.Equal(new[]
        {
            "Ventana principal",
            "  Caso 1  (3)",
            "    Precondiciones  ·  prueba",
            "    Ejecutar SP  ·  prueba",
            "    Postcondiciones  ·  prueba",
            "  Sin grupo",
            "    Otra  ·  prueba",
            "Ventana 2",
            "  Caso 2  (1)",
            "    Caso 2 - todo  ·  prueba",
        }, Lines(Tree(groups)));
        groups.CloseAll();
    });

    [Fact]
    public void Sin_grupos_las_pestanas_cuelgan_directamente_de_la_ventana() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        tab.Rename("Sola");

        groups.Main.Call("ShowLeftTab", true);

        Assert.Equal(new[] { "Ventana principal", "  Sola  ·  prueba" }, Lines(Tree(groups)));
        groups.CloseAll();
    });

    [Fact]
    public void Marca_la_pestana_actual_lo_que_ejecuta_y_lo_sin_guardar() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out var pre, out var exec, out _, out var other, out var group);
        groups.Main.Call("ShowLeftTab", true);
        groups.Select(exec);
        Assert.True(Find(groups, t => t.StartsWith("Ejecutar SP")).IsSelected);
        Assert.False(Find(groups, t => t.StartsWith("Otra")).IsSelected);

        groups.Select(other);
        Assert.True(Find(groups, t => t.StartsWith("Otra")).IsSelected);
        Assert.False(Find(groups, t => t.StartsWith("Ejecutar SP")).IsSelected);

        // Sin guardar: un asterisco; en marcha: el grupo y su pestaña lo indican, y al terminar se quita.
        pre.SqlEditor.Document.Insert(0, "-- cambio\n");
        Assert.Contains("Precondiciones*", Lines(Tree(groups))[2]);
        var running = await Start(exec);
        Assert.EndsWith("▶ ejecutando...", Find(groups, t => t.StartsWith("Ejecutar SP")) is { } item ? TextOf(item) : "");
        Assert.EndsWith("▶", TextOf(Find(groups, t => t.StartsWith("Caso 1"))));
        exec.Cancel();
        await running;
        Assert.DoesNotContain("ejecutando", string.Join("\n", Lines(Tree(groups))));
        Assert.DoesNotContain("▶", string.Join("\n", Lines(Tree(groups))));
        groups.CloseAll();
    });

    [Fact]
    public void Solo_se_rehace_si_algo_cambio_y_conserva_lo_que_se_plego() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out _, out _, out _, out var other, out _);
        groups.Main.Call("ShowLeftTab", true);
        var window = Tree(groups).Items[0];

        groups.Main.Call("RefreshGroupsView", false);
        Assert.Same(window, Tree(groups).Items[0]);   // nada cambió: no se toca el árbol (ni su desplazamiento)

        // Se pliega a mano un nodo; un cambio posterior rehace el árbol sin desplegarlo otra vez.
        Find(groups, t => t.StartsWith("Caso 1")).IsExpanded = false;
        other.Rename("Otra, renombrada");
        Assert.NotSame(window, Tree(groups).Items[0]);
        Assert.False(Find(groups, t => t.StartsWith("Caso 1")).IsExpanded);
        Assert.True(Find(groups, t => t.StartsWith("Otra")).IsVisibleOrExpanded());
        Assert.True(Find(groups, t => t == "Ventana principal").IsExpanded);
        groups.CloseAll();
    });

    [Fact]
    public void Con_el_explorador_de_objetos_a_la_vista_no_se_arma_hasta_que_se_pide() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out _, out _, out _, out var other, out _);

        other.Rename("Cambio");
        Assert.Empty(Tree(groups).Items);

        groups.Main.Call("ShowLeftTab", true);
        Assert.NotEmpty(Tree(groups).Items);
        groups.Main.Call("ShowLeftTab", false);
        other.Rename("Otro cambio");   // oculta otra vez: no trabaja de más
        groups.Main.Call("ShowLeftTab", true);
        Assert.Contains("    Otro cambio  ·  prueba", Lines(Tree(groups)));
        groups.CloseAll();
    });

    [Fact]
    public void Sigue_los_cambios_de_cerrar_mover_y_desagrupar() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out _, out var exec, out var post, out var other, out var group);
        groups.Main.Call("ShowLeftTab", true);

        groups.Close(post);
        Assert.Contains("  Caso 1  (2)", Lines(Tree(groups)));

        groups.Main.Call("MoveToArea", groups.Entry(other), null);
        Assert.Equal("Ventana 2", TextOf((TreeViewItem)Tree(groups).Items[1]));
        Assert.DoesNotContain("  Sin grupo", Lines(Tree(groups)));

        groups.Main.Call("Ungroup", group);
        Assert.DoesNotContain(Lines(Tree(groups)), l => l.Contains("Caso 1"));
        groups.CloseAll();
    });

    [Fact]
    public void Ir_a_una_pestana_de_un_grupo_plegado_lo_despliega_y_la_muestra() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out _, out var exec, out _, out var other, out var group);
        groups.Select(other);
        groups.Main.Call("ToggleCollapsed", group);
        Assert.True(group.Collapsed);
        groups.Main.Call("ShowLeftTab", true);
        Assert.Contains("  Caso 1  (3) · plegado", Lines(Tree(groups)));

        groups.Main.Call("GoTo", groups.Entry(exec));

        Assert.False(group.Collapsed);
        Assert.Same(exec, groups.Main.Selected);
        Assert.True(groups.Main.IsShown(exec));
        Assert.Contains("  Caso 1  (3)", Lines(Tree(groups)));
        groups.CloseAll();
    });

    [Fact]
    public void Ir_a_una_pestana_de_otra_ventana_la_selecciona_alli() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out var pre, out _, out _, out var other, out var group);
        groups.Main.Call("MoveGroupToArea", group, null);
        groups.Select(other);

        groups.Main.Call("GoTo", groups.Entry(pre));

        Assert.Same(pre, groups.Main.Selected);
        Assert.Equal("Ventana 2", groups.Main.WindowOf(pre));
        groups.CloseAll();
    });

    [Fact]
    public void El_menu_de_una_pestana_ofrece_lo_que_se_puede_hacer_con_ella() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        var groups = await Prepared(db, out var pre, out _, out _, out var other, out _);
        other.SaveFile(folder.File("guardada.sql"));
        groups.Main.Call("MoveToArea", groups.Entry(other), null);
        groups.Main.Call("ShowLeftTab", true);

        var menu = Find(groups, t => t.StartsWith("Precondiciones")).ContextMenu!;
        Open(menu);
        Assert.Equal(new[] { "Ir a la pestaña", "Cambiar nombre...", "Grupo de sesión", "Mover a una ventana", "Mover a un contexto", "Cerrar" }, Headers(menu));
        var items = menu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);
        Assert.True(items["Cambiar nombre..."].IsEnabled);
        Assert.Contains("Quitar del grupo", Headers(items["Grupo de sesión"]));
        Assert.Equal(new[] { "Ventana nueva", "Ventana 2  (guardada.sql)" }, Headers(items["Mover a una ventana"]));

        // Con archivo ya no se renombra; la que está en la otra ventana puede volver a la principal.
        var saved = Find(groups, t => t.StartsWith("guardada.sql")).ContextMenu!;
        Open(saved);
        Assert.False(saved.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Cambiar nombre...").IsEnabled);
        Assert.Equal(new[] { "Ventana nueva", "Ventana principal  (Precondiciones)" },
            Headers(saved.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Mover a una ventana")));
        groups.CloseAll();
    });

    [Fact]
    public void El_menu_de_un_grupo_permite_llevarlo_entero_a_otra_ventana() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = await Prepared(db, out var pre, out _, out _, out var other, out var group);
        groups.Main.Call("MoveToArea", groups.Entry(other), null);
        groups.Main.Call("ShowLeftTab", true);

        var menu = Find(groups, t => t.StartsWith("Caso 1")).ContextMenu!;
        Open(menu);

        Assert.Contains("Mover el grupo a una ventana", Headers(menu));
        var windows = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Mover el grupo a una ventana");
        Assert.Equal(new[] { "Ventana nueva", "Ventana 2  (" + other.Title + ")" }, Headers(windows));

        // Elegir la ventana 2 lo lleva todo allí.
        windows.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("Ventana 2", groups.Main.WindowOf(pre));
        Assert.Equal(new[] { "Ventana principal", "Ventana 2" }, groups.Main.WindowNames.Take(2));
        groups.CloseAll();
    });

    [Fact]
    public void El_menu_de_una_ventana_y_sus_nodos_no_fallan_con_ventanas_vacias_o_ya_cerradas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.Main.Call("ShowLeftTab", true);
        Assert.Equal(new[] { "Ventana principal" }, Lines(Tree(groups)));   // sin ninguna pestaña

        var menu = Tree(groups).Items.OfType<TreeViewItem>().Single().ContextMenu!;
        Open(menu);
        Assert.Equal(new[] { "Traer al frente", "Mover a un contexto" }, Headers(menu));
        groups.Main.Call("RefreshGroupsView", true);
        groups.Main.Call("RefreshGroupsView", true);
        Assert.Single(Tree(groups).Items);
    });
}

internal static class TreeExtensions
{
    /// <summary>Un nodo "se ve" si su padre está desplegado.</summary>
    public static bool IsVisibleOrExpanded(this TreeViewItem item) => (item.Parent as TreeViewItem)?.IsExpanded ?? true;
}
