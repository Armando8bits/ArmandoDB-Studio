using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MySmdb.Tests;

/// <summary>Doble clic: en el encabezado de una pestaña renombra, y en un elemento del explorador de grupos va a su pestaña.</summary>
[Collection("Ejecución de consultas")]
public class DoubleClickTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static bool Press(Groups groups, QueryTab tab, int clicks) =>
        (bool)groups.Main.Call("HeaderPressed", groups.Entry(tab), clicks, new Point(10, 10))!;

    private static string HeaderText(Groups groups, QueryTab tab) =>
        ((TextBlock)groups.Entry(tab).GetType().GetProperty("Title")!.GetValue(groups.Entry(tab))!).Text;

    private static object? DragCandidate(Groups groups) => typeof(MainWindow).GetField("_dragCandidate", Private)!.GetValue(groups.Main.Window);

    // ---------- Renombrar con doble clic ----------

    [Fact]
    public void Doble_clic_en_una_pestana_sin_archivo_pregunta_con_su_nombre_y_la_renombra() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab first = groups.NewTab(), second = groups.NewTab();
        groups.NameToGive = "Precondiciones";

        bool handled = Press(groups, first, 2);

        Assert.True(handled);
        Assert.Equal(new[] { "Consulta1.sql" }, groups.NameOffers);   // parte del nombre actual
        Assert.Equal("Precondiciones", first.Title);
        Assert.Contains("Precondiciones", HeaderText(groups, first));
        Assert.Same(first, groups.Main.Selected);                      // el primer clic ya la había seleccionado
        Assert.Equal("Consulta2.sql", second.Title);
        groups.CloseAll();
    });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Cancelar_o_dejar_el_nombre_vacio_no_cambia_nada(string? given) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        groups.NameToGive = given;

        Press(groups, tab, 2);

        Assert.Equal("Consulta1.sql", tab.Title);
        Assert.Single(groups.NameOffers);
        groups.CloseAll();
    });

    [Fact]
    public void Un_solo_clic_o_tres_no_renombran_y_el_doble_clic_no_deja_un_arrastre_a_medias() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        groups.NameToGive = "otro";

        Assert.False(Press(groups, tab, 1));
        Assert.NotNull(DragCandidate(groups));    // un solo clic: puede ser el comienzo de un arrastre
        Assert.False(Press(groups, tab, 3));
        Assert.Empty(groups.NameOffers);

        Assert.True(Press(groups, tab, 2));
        Assert.Null(DragCandidate(groups));        // el doble clic no arrastra
        groups.CloseAll();
    });

    [Fact]
    public void Doble_clic_en_una_pestana_con_archivo_no_pregunta_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        tab.SaveFile(folder.File("guardada.sql"));
        groups.NameToGive = "otro";

        Press(groups, tab, 2);

        Assert.Empty(groups.NameOffers);
        Assert.Equal("guardada.sql", tab.Title);
        groups.CloseAll();
    });

    [Fact]
    public void El_doble_clic_del_raton_llega_al_encabezado_y_renombra() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        groups.NameToGive = "Con el ratón";
        var header = (Border)groups.Entry(tab).GetType().GetProperty("Header")!.GetValue(groups.Entry(tab))!;

        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent };
        typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.GetSetMethod(nonPublic: true)!.Invoke(click, new object[] { 2 });
        header.RaiseEvent(click);

        Assert.Equal("Con el ratón", tab.Title);
        Assert.True(click.Handled);
        groups.CloseAll();
    });

    [Fact]
    public void Renombrar_con_doble_clic_se_guarda_para_la_proxima_vez_y_se_propone_al_guardar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        groups.NameToGive = "Caso 3: ejecución";

        Press(groups, tab, 2);

        Assert.Equal("Caso 3_ ejecución", MainWindow.SuggestedFileName(tab.Title));
        groups.CloseAll();
    });

    // ---------- Doble clic en el explorador de grupos ----------

    private static TreeView Tree(Groups groups) => (TreeView)groups.Main.Window.FindName("GroupsTree");

    private static IEnumerable<TreeViewItem> Flat(ItemsControl parent) =>
        parent.Items.OfType<TreeViewItem>().SelectMany(i => new[] { i }.Concat(Flat(i)));

    private static string TextOf(TreeViewItem item) => ((Panel)item.Header).Children.OfType<TextBlock>().Single().Text;

    private static TreeViewItem Find(Groups groups, Func<string, bool> text) => Flat(Tree(groups)).Single(i => text(TextOf(i)));

    /// <summary>Aplica las plantillas del árbol (sin mostrar la ventana) para que existan sus flechas y elementos visuales.</summary>
    private static void Render(Groups groups)
    {
        var window = groups.Main.Window;
        window.Measure(new Size(1200, 800));
        window.Arrange(new Rect(0, 0, 1200, 800));
        window.UpdateLayout();
        var tree = Tree(groups);
        tree.ApplyTemplate();
        tree.Measure(new Size(400, 600));
        tree.Arrange(new Rect(0, 0, 400, 600));
        tree.UpdateLayout();
        foreach (var item in Flat(tree)) { item.ApplyTemplate(); item.UpdateLayout(); }
    }

    private static bool Clicked(Groups groups, object source, int clicks) => (bool)groups.Main.Call("TreeClicked", source, clicks)!;

    private static bool Open(Groups groups, TreeViewItem item) => (bool)groups.Main.Call("OpenNode", item)!;

    private static (Groups Groups, QueryTab Pre, QueryTab Exec, QueryTab Loose, SessionGroup Group) Layout(SqliteDb db)
    {
        var groups = new Groups(db.Profile);
        QueryTab pre = groups.NewTab(), exec = groups.NewTab(), loose = groups.NewTab();
        pre.Rename("Precondiciones");
        exec.Rename("Ejecutar SP");
        loose.Rename("Suelta");
        var group = groups.Create(pre);
        group.Name = "Caso 1";
        groups.Add(exec, group);
        groups.Select(loose);
        groups.Main.Call("ShowLeftTab", true);
        return (groups, pre, exec, loose, group);
    }

    [Fact]
    public void Doble_clic_en_una_pestana_del_arbol_va_a_ella() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, _) = Layout(db);

        Assert.True(Open(groups, Find(groups, t => t.StartsWith("Ejecutar SP"))));

        Assert.Same(exec, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Doble_clic_en_un_grupo_va_a_su_pestana_actual_o_a_la_primera_y_lo_despliega_si_estaba_plegado() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, group) = Layout(db);

        Assert.True(Open(groups, Find(groups, t => t.StartsWith("Caso 1"))));
        Assert.Contains(groups.Main.Selected, new[] { pre, exec });

        groups.Select(exec);
        Assert.True(Open(groups, Find(groups, t => t.StartsWith("Caso 1"))));
        Assert.Same(exec, groups.Main.Selected);

        groups.Select(loose);
        groups.Main.Call("ToggleCollapsed", group);
        Assert.True(group.Collapsed);
        Assert.True(Open(groups, Find(groups, t => t.StartsWith("Caso 1"))));
        Assert.False(group.Collapsed);
        Assert.Contains(groups.Main.Selected, new[] { pre, exec });
        groups.CloseAll();
    });

    [Fact]
    public void Doble_clic_en_una_ventana_o_en_sin_grupo_va_a_una_de_sus_pestanas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, group) = Layout(db);
        groups.Main.Call("MoveGroupToArea", group, null);
        groups.Select(loose);
        groups.Main.Call("ShowLeftTab", true);

        Assert.True(Open(groups, Find(groups, t => t == "Ventana 2")));
        Assert.Equal("Ventana 2", groups.Main.WindowOf(groups.Main.Selected!));
        Assert.Contains(groups.Main.Selected, new[] { pre, exec });

        Assert.True(Open(groups, Find(groups, t => t == "Ventana principal")));
        Assert.Same(loose, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Sin_pestanas_en_el_nodo_no_hay_nada_que_abrir() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.Main.Call("ShowLeftTab", true);

        var window = Tree(groups).Items.OfType<TreeViewItem>().Single();

        Assert.False(Open(groups, window));
        groups.CloseAll();
    });

    [Fact]
    public void El_doble_clic_en_el_arbol_atiende_cualquier_nodo_pero_no_el_clic_simple() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, _) = Layout(db);
        var item = Find(groups, t => t.StartsWith("Precondiciones"));

        Assert.False(Clicked(groups, item, 1));
        Assert.False(Clicked(groups, item, 3));
        Assert.Same(loose, groups.Main.Selected);

        Assert.True(Clicked(groups, item, 2));
        Assert.Same(pre, groups.Main.Selected);

        Assert.True(Clicked(groups, Find(groups, t => t.StartsWith("Caso 1")), 2));
        Assert.False(Clicked(groups, null, 2));
        groups.CloseAll();
    });

    [Fact]
    public void El_doble_clic_en_la_flecha_de_plegar_no_va_a_la_pestana() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, _) = Layout(db);
        Render(groups);
        var group = Find(groups, t => t.StartsWith("Caso 1"));
        var arrow = Descendants(group).OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault();
        Assert.NotNull(arrow);   // la flecha de la plantilla del nodo

        Assert.False(Clicked(groups, arrow, 2));
        Assert.Same(loose, groups.Main.Selected);
        groups.CloseAll();
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    [Fact]
    public void Intro_en_el_arbol_va_a_la_pestana_del_elemento_seleccionado() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var (groups, pre, exec, loose, _) = Layout(db);
        var other = Find(groups, t => t.StartsWith("Ejecutar SP"));
        other.IsSelected = true;
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestSource(), 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };

        Tree(groups).RaiseEvent(key);

        Assert.Same(exec, groups.Main.Selected);
        Assert.True(key.Handled);
        groups.CloseAll();
    });

    private sealed class TestSource : PresentationSource
    {
        protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
        public override System.Windows.Media.Visual? RootVisual { get; set; }
        public override bool IsDisposed => false;
    }
}
