using System.Windows;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>El selector de contextos del explorador de grupos y sus menús.</summary>
[Collection("Ejecución de consultas")]
public class ContextsUiTests
{
    private static object Get(object target, string name) =>
        (target.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(target)
         ?? target.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(target))!;

    private static ComboBox Combo(Groups groups) => (ComboBox)groups.Main.Window.FindName("ContextCombo");
    private static TreeView Tree(Groups groups) => (TreeView)groups.Main.Window.FindName("GroupsTree");
    private static List<string> ComboTexts(Groups groups) => Combo(groups).Items.OfType<ComboBoxItem>().Select(i => (string)i.Content).ToList();
    private static string Selected(Groups groups) => (string)((ComboBoxItem)Combo(groups).SelectedItem).Content;

    private static IEnumerable<TreeViewItem> Flat(ItemsControl parent) =>
        parent.Items.OfType<TreeViewItem>().SelectMany(i => new[] { i }.Concat(Flat(i)));

    private static List<string> TreeTexts(Groups groups) =>
        Flat(Tree(groups)).Select(i => ((Panel)i.Header).Children.OfType<TextBlock>().Single().Text).ToList();

    private static object Create(Groups groups, string name) => groups.Main.Call("CreateContext", name, 0)!;
    private static void Switch(Groups groups, object context) => groups.Main.Call("SwitchContext", context);
    private static object General(Groups groups) =>
        ((System.Collections.IEnumerable)Get(groups.Main.Window, "_contexts")).Cast<object>().Single(c => (bool)Get(c, "IsDefault"));
    private static string ActiveName(Groups groups) => (string)Get(Get(groups.Main.Window, "_activeContext"), "Name");
    private static void Open(Groups groups) => groups.Main.Call("ShowLeftTab", true);
    private static void Refresh(Groups groups) => groups.Main.Call("RefreshGroupsView", true);

    [Fact]
    public void El_arbol_solo_muestra_las_ventanas_y_pestanas_del_contexto_activo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var inGeneral = groups.NewTab();
        inGeneral.Rename("Del general");
        var floating = groups.NewTab();
        floating.Rename("Flotante general");
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var inTema = groups.NewTab();
        inTema.Rename("Del tema");
        Open(groups);

        var texts = TreeTexts(groups);
        Assert.Contains(texts, t => t.StartsWith("Del tema"));
        Assert.DoesNotContain(texts, t => t.StartsWith("Del general"));
        Assert.DoesNotContain(texts, t => t.StartsWith("Flotante general"));
        Assert.DoesNotContain("Ventana 2", texts);

        Switch(groups, General(groups));
        texts = TreeTexts(groups);
        Assert.Contains(texts, t => t.StartsWith("Del general"));
        Assert.Contains("Ventana 2", texts);
        Assert.DoesNotContain(texts, t => t.StartsWith("Del tema"));
        groups.CloseAll();
    });

    [Fact]
    public void El_selector_lista_los_contextos_con_su_numero_de_pestanas_y_marca_el_activo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        groups.NewTab();
        groups.NewTab();
        Open(groups);

        Assert.Equal(new[] { "General  (1)", "Tema A  (2)" }, ComboTexts(groups));
        Assert.Equal("Tema A  (2)", Selected(groups));
        groups.CloseAll();
    });

    [Fact]
    public void El_selector_avisa_de_lo_que_se_ejecuta_o_esta_sin_guardar_en_cada_contexto() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var other = groups.NewTab();
        other.SqlEditor.Document.Insert(0, "SELECT 1;");
        Open(groups);
        var running = await Start(tab);
        Refresh(groups);

        Assert.Contains("General  (1)  ▶", ComboTexts(groups));
        Assert.Contains("Tema A  (1)  *", ComboTexts(groups));

        tab.Cancel();
        await running;
        Refresh(groups);
        Assert.Contains("General  (1)", ComboTexts(groups));
        groups.CloseAll();
    });

    [Fact]
    public void Elegir_un_contexto_en_el_selector_cambia_a_ese_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var general = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var inTema = groups.NewTab();
        Open(groups);

        Combo(groups).SelectedIndex = 0;

        Assert.Equal("General", ActiveName(groups));
        Assert.Same(general, groups.Main.Selected);
        Assert.Equal("General  (1)", Selected(groups));
        Combo(groups).SelectedIndex = 1;
        Assert.Equal("Tema A", ActiveName(groups));
        Assert.Same(inTema, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void El_selector_sigue_al_contexto_cuando_se_cambia_por_otra_via() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.NewTab();
        var tema = Create(groups, "Tema A");
        Open(groups);

        Switch(groups, tema);
        groups.Main.Call("UpdateChrome");

        Assert.StartsWith("Tema A", Selected(groups));
        groups.CloseAll();
    });

    // ---------- Gestión ----------

    [Fact]
    public void Un_contexto_nuevo_se_crea_con_el_nombre_pedido_y_se_pasa_a_el() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.NewTab();
        groups.ContextNameToGive = "Revisión de ventas";

        var created = groups.Main.Call("NewContextAsk", true);

        Assert.NotNull(created);
        Assert.Equal("Revisión de ventas", ActiveName(groups));
        Assert.Equal(new[] { "" }, groups.ContextNameOffers);
        groups.CloseAll();
    });

    [Fact]
    public void Cancelar_el_nombre_no_crea_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.ContextNameToGive = null;

        Assert.Null(groups.Main.Call("NewContextAsk", true));

        Assert.Equal("General", ActiveName(groups));
        Assert.Single((System.Collections.IEnumerable)Get(groups.Main.Window, "_contexts"));
        groups.CloseAll();
    });

    [Fact]
    public void Cambiar_nombre_repetido_o_vacio_avisa_y_no_cambia_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");

        groups.ContextNameToGive = "general";
        groups.Main.Call("RenameContextAsk", tema);
        groups.ContextNameToGive = "  ";
        groups.Main.Call("RenameContextAsk", tema);

        Assert.Equal(2, groups.ContextNotices.Count);
        Assert.Equal("Tema A", (string)Get(tema, "Name"));
        groups.ContextNameToGive = "Tema B";
        groups.Main.Call("RenameContextAsk", tema);
        Assert.Equal("Tema B", (string)Get(tema, "Name"));
        Assert.Equal(new[] { "Tema A", "Tema A", "Tema A" }, groups.ContextNameOffers);   // siempre parte del nombre actual
        groups.CloseAll();
    });

    [Fact]
    public void Eliminar_un_contexto_con_pestanas_pregunta_y_si_se_dice_que_no_se_queda() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var tab = groups.NewTab();
        groups.ContextConfirmAnswer = false;

        Assert.False((bool)groups.Main.Call("DeleteContextAsk", tema)!);

        Assert.Contains("Tema A", Assert.Single(groups.ContextQuestions));
        Assert.Contains("1 pestañas", groups.ContextQuestions[0]);
        Assert.Equal("Tema A", ActiveName(groups));
        groups.ContextConfirmAnswer = true;
        Assert.True((bool)groups.Main.Call("DeleteContextAsk", tema)!);
        Assert.Equal("General", ActiveName(groups));
        groups.CloseAll();
    });

    [Fact]
    public void Eliminar_un_contexto_vacio_tambien_pregunta_y_General_no_se_elimina() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");
        groups.ContextConfirmAnswer = false;

        Assert.False((bool)groups.Main.Call("DeleteContextAsk", tema)!);
        Assert.Contains("Tema A", Assert.Single(groups.ContextQuestions));
        Assert.DoesNotContain("pestañas", groups.ContextQuestions[0]);

        groups.ContextConfirmAnswer = true;
        Assert.True((bool)groups.Main.Call("DeleteContextAsk", tema)!);
        Assert.False((bool)groups.Main.Call("DeleteContextAsk", General(groups))!);

        Assert.Equal(2, groups.ContextQuestions.Count);   // General no pregunta: no se puede eliminar
        Assert.Equal("General", ActiveName(groups));
        groups.CloseAll();
    });

    // ---------- Menús de mover ----------

    private static List<MenuItem> Items(MenuItem menu) => menu.Items.OfType<MenuItem>().ToList();
    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    [Fact]
    public void El_menu_de_mover_ofrece_los_otros_contextos_y_uno_nuevo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var tema = Create(groups, "Tema_A");
        Create(groups, "Tema B");
        var menu = new MenuItem();
        var moved = new List<string>();

        groups.Main.Call("FillContextsMenu", menu, General(groups), (Action<object>)(c => moved.Add((string)Get(c, "Name"))));

        Assert.Equal(new[] { "Tema__A", "Tema B", "Contexto nuevo..." }, Items(menu).Select(i => (string)i.Header));
        Click(Items(menu)[1]);
        Assert.Equal(new[] { "Tema B" }, moved);
        groups.CloseAll();
    });

    [Fact]
    public void Contexto_nuevo_desde_el_menu_pide_el_nombre_lo_crea_y_mueve_sin_cambiar_de_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        var menu = new MenuItem();
        groups.ContextNameToGive = "Informe";
        var entry = groups.Entry(b);
        groups.Main.Call("FillContextsMenu", menu, General(groups), (Action<object>)(c => groups.Main.Call("MoveToContext", entry, c)));

        Click(Items(menu).Last());

        Assert.Equal("General", ActiveName(groups));
        Assert.Equal("Informe", (string)Get(Get(groups.Main.AreaOfTab(b), "Context"), "Name"));
        Assert.Same(a, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Cancelar_el_nombre_en_el_menu_no_mueve_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var menu = new MenuItem();
        groups.ContextNameToGive = null;
        bool moved = false;
        groups.Main.Call("FillContextsMenu", menu, General(groups), (Action<object>)(_ => moved = true));

        Click(Items(menu).Last());

        Assert.False(moved);
        Assert.Single((System.Collections.IEnumerable)Get(groups.Main.Window, "_contexts"));
        groups.CloseAll();
    });
}
