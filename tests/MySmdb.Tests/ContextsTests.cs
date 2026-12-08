using System.Reflection;
using System.Windows;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>Contextos: un nivel por encima de las ventanas y los grupos.</summary>
[Collection("Ejecución de consultas")]
public class ContextsTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static object Get(object target, string name) =>
        (target.GetType().GetProperty(name, Any)?.GetValue(target) ?? target.GetType().GetField(name, Any)?.GetValue(target))!;

    private static object Create(Groups groups, string? name = "Tema") => groups.Main.Call("CreateContext", name, 0)!;
    private static void Switch(Groups groups, object context) => groups.Main.Call("SwitchContext", context);
    private static object Active(Groups groups) => Get(groups.Main.Window, "_activeContext");
    private static string NameOf(object context) => (string)Get(context, "Name");
    private static string ActiveName(Groups groups) => NameOf(Active(groups));
    private static List<object> Contexts(Groups groups) => ((System.Collections.IEnumerable)Get(groups.Main.Window, "_contexts")).Cast<object>().ToList();
    private static object General(Groups groups) => Contexts(groups).Single(c => (bool)Get(c, "IsDefault"));
    private static object ContextOf(Groups groups, QueryTab tab) => Get(groups.Main.AreaOfTab(tab), "Context");
    private static string ContextNameOf(Groups groups, QueryTab tab) => NameOf(ContextOf(groups, tab));
    private static bool Shown(object area) => (bool)Get(area, "Shown");
    private static bool Bool(Groups groups, string method, params object?[] args) => (bool)groups.Main.Call(method, args)!;

    // ---------- Crear y cambiar ----------

    [Fact]
    public void Siempre_hay_un_contexto_General_y_es_el_activo_al_empezar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);

        Assert.Equal(new[] { "General" }, Contexts(groups).Select(NameOf));
        Assert.Equal("General", ActiveName(groups));
        groups.CloseAll();
    });

    [Fact]
    public void Un_contexto_nuevo_empieza_vacio_y_sin_tocar_lo_que_se_ve() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();

        var tema = Create(groups, "Tema A");

        Assert.Equal("General", ActiveName(groups));
        Assert.Equal(2, Contexts(groups).Count);
        Assert.Same(tab, groups.Main.Selected);
        Assert.False(Shown(Get(tema, "Main")));
        Assert.True(Shown(Get(General(groups), "Main")));
        groups.CloseAll();
    });

    [Fact]
    public void Cambiar_de_contexto_muestra_solo_las_pestanas_del_contexto_elegido() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var general = groups.NewTab();
        var tema = Create(groups, "Tema A");

        Switch(groups, tema);
        var inTema = groups.NewTab();

        Assert.Equal("Tema A", ContextNameOf(groups, inTema));
        Assert.Equal("General", ContextNameOf(groups, general));
        Assert.Same(inTema, groups.Main.Selected);
        var mainGrid = (UIElement)Get(Get(tema, "Main"), "Grid");
        var generalGrid = (UIElement)Get(Get(General(groups), "Main"), "Grid");
        Assert.Equal(Visibility.Visible, mainGrid.Visibility);
        Assert.Equal(Visibility.Collapsed, generalGrid.Visibility);

        Switch(groups, General(groups));
        Assert.Same(general, groups.Main.Selected);   // vuelve a la pestaña en que estaba
        Assert.Equal(Visibility.Collapsed, mainGrid.Visibility);
        Assert.Equal(Visibility.Visible, generalGrid.Visibility);
        groups.CloseAll();
    });

    [Fact]
    public void Cambiar_al_contexto_ya_activo_o_a_uno_que_no_existe_no_hace_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Assert.True(Bool(groups, "DeleteContext", tema));

        Switch(groups, General(groups));
        Switch(groups, tema);   // eliminado

        Assert.Equal("General", ActiveName(groups));
        Assert.Same(tab, groups.Main.Selected);
        groups.CloseAll();
    });

    [Theory]
    [InlineData("Tema", "Tema")]
    [InlineData("  Tema  ", "Tema")]
    [InlineData("tema", "tema 2")]     // no distingue mayúsculas
    [InlineData("General", "General 2")]
    [InlineData("", "Contexto")]
    [InlineData(null, "Contexto")]
    public void Los_nombres_de_contexto_son_unicos(string? wanted, string expected) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        Create(groups, "Tema");

        var created = Create(groups, wanted);

        Assert.Equal(expected == "Tema" ? "Tema 2" : expected, NameOf(created));
        groups.CloseAll();
    });

    [Theory]
    [InlineData("Otro", true)]
    [InlineData("  Otro  ", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("General", false)]
    [InlineData("GENERAL", false)]
    public void Renombrar_rechaza_vacios_y_nombres_repetidos(string name, bool accepted) => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");

        Assert.Equal(accepted, Bool(groups, "RenameContext", tema, name));

        Assert.Equal(accepted ? name.Trim() : "Tema A", NameOf(tema));
        groups.CloseAll();
    });

    [Fact]
    public void Un_contexto_puede_quedarse_con_su_propio_nombre() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");

        Assert.True(Bool(groups, "RenameContext", tema, "Tema A"));
        groups.CloseAll();
    });

    // ---------- Ventanas flotantes ----------

    [Fact]
    public void Las_ventanas_flotantes_se_ocultan_al_dejar_el_contexto_y_vuelven_al_regresar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), floating = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);
        var area = groups.Main.AreaOfTab(floating);
        Assert.True(Shown(area));
        var tema = Create(groups, "Tema A");

        Switch(groups, tema);
        Assert.False(Shown(area));
        Switch(groups, General(groups));

        Assert.True(Shown(area));
        Assert.Equal("Ventana 2", groups.Main.WindowOf(floating));
        groups.CloseAll();
    });

    [Fact]
    public void Los_menus_de_ventanas_solo_ofrecen_las_del_contexto_activo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), floating = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var inTema = groups.NewTab();

        var menu = new System.Windows.Controls.MenuItem();
        groups.Main.Call("FillWindowsMenu", menu, null, (Action<object?>)(_ => { }));

        var headers = menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(i => (string)i.Header).ToList();
        Assert.Equal(2, headers.Count);   // "Ventana nueva" y la principal de este contexto
        Assert.DoesNotContain(headers, h => h.StartsWith("Ventana 2"));
        groups.CloseAll();
    });

    [Fact]
    public void Una_ventana_nueva_toma_el_primer_nombre_libre_dentro_de_su_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(a), null);      // "Ventana 2" en General
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var b = groups.NewTab();

        groups.Main.Call("MoveToArea", groups.Entry(b), null);

        Assert.Equal("Ventana 2", groups.Main.WindowOf(b));          // el nombre se repite en otro contexto
        Assert.Equal("Tema A", ContextNameOf(groups, b));
        groups.CloseAll();
    });

    // ---------- Ir a una pestaña de otro contexto ----------

    [Fact]
    public void Ir_a_una_pestana_de_otro_contexto_cambia_a_ese_contexto() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var inGeneral = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var inTema = groups.NewTab();
        Switch(groups, General(groups));
        Assert.Equal("General", ActiveName(groups));

        groups.Select(inTema);

        Assert.Equal("Tema A", ActiveName(groups));
        Assert.Same(inTema, groups.Main.Selected);
        groups.CloseAll();
    });

    // ---------- Consultas en curso ----------

    [Fact]
    public void Una_consulta_en_marcha_sigue_viva_al_cambiar_de_contexto() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var running = await Start(tab);
        var tema = Create(groups, "Tema A");

        Switch(groups, tema);
        await Task.Delay(300);

        Assert.True(tab.IsRunning);
        Switch(groups, General(groups));
        tab.Cancel();
        await running;
        Assert.Equal(Cancelled, tab.StatusText);
        groups.CloseAll();
    });

    // ---------- Mover entre contextos ----------

    [Fact]
    public void Mover_una_pestana_a_otro_contexto_la_saca_de_este_y_deja_una_seleccionada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        var tema = Create(groups, "Tema A");
        groups.Select(b);

        groups.Main.Call("MoveToContext", groups.Entry(b), tema);

        Assert.Equal("Tema A", ContextNameOf(groups, b));
        Assert.Equal("General", ActiveName(groups));          // sigue en el contexto en que estaba
        Assert.Same(a, groups.Main.Selected);                  // y se le queda una pestaña a la vista
        Switch(groups, tema);
        Assert.Same(b, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Mover_a_su_propio_contexto_no_hace_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();

        groups.Main.Call("MoveToContext", groups.Entry(a), General(groups));

        Assert.Equal(new[] { a, b }, groups.Main.Tabs);
        Assert.Equal("General", ContextNameOf(groups, a));
        groups.CloseAll();
    });

    [Fact]
    public void Mover_una_pestana_de_un_grupo_de_sesion_lleva_a_todo_el_grupo_y_conserva_la_sesion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, first, second) = await groups.Pair("CREATE TEMP TABLE marca (n INTEGER); INSERT INTO marca VALUES (7);");
        var other = groups.NewTab();
        var tema = Create(groups, "Tema A");

        groups.Main.Call("MoveToContext", groups.Entry(first), tema);

        Assert.Equal("Tema A", ContextNameOf(groups, first));
        Assert.Equal("Tema A", ContextNameOf(groups, second));
        Assert.Equal("General", ContextNameOf(groups, other));
        Assert.True(group.Session.IsOpen);
        Assert.Equal(Ok, await Run(second, "SELECT * FROM marca;"));   // la tabla temporal sigue ahí
        groups.CloseAll();
    });

    [Fact]
    public void Mover_una_ventana_flotante_a_otro_contexto_la_oculta_y_conserva_sus_pestanas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), floating = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(floating), null);
        var area = groups.Main.AreaOfTab(floating);
        var tema = Create(groups, "Tema A");

        groups.Main.Call("MoveAreaToContext", area, tema);

        Assert.Equal("Tema A", ContextNameOf(groups, floating));
        Assert.Equal("Ventana 2", groups.Main.WindowOf(floating));
        Assert.False(Shown(area));
        Assert.Same(a, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Una_ventana_movida_con_un_nombre_ya_usado_recibe_otro() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(a), null);         // Ventana 2 (General)
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var c = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(c), null);         // Ventana 2 (Tema A)
        Switch(groups, General(groups));

        groups.Main.Call("MoveAreaToContext", groups.Main.AreaOfTab(a), tema);

        Assert.Equal(new[] { "Ventana 2", "Ventana 3" }.OrderBy(x => x), new[] { groups.Main.WindowOf(a), groups.Main.WindowOf(c) }.OrderBy(x => x));
        groups.CloseAll();
    });

    // ---------- Eliminar ----------

    [Fact]
    public void General_no_se_puede_eliminar() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();

        Assert.False(Bool(groups, "DeleteContext", General(groups)));

        Assert.Single(Contexts(groups));
        Assert.Same(tab, groups.Main.Selected);
        groups.CloseAll();
    });

    [Fact]
    public void Eliminar_un_contexto_pasa_sus_pestanas_a_General_y_cierra_sus_ventanas() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var keep = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        QueryTab a = groups.NewTab(), b = groups.NewTab();
        groups.Main.Call("MoveToArea", groups.Entry(b), null);
        Assert.Equal("Tema A", ActiveName(groups));

        Assert.True(Bool(groups, "DeleteContext", tema));

        Assert.Equal(new[] { "General" }, Contexts(groups).Select(NameOf));
        Assert.Equal("General", ActiveName(groups));
        Assert.All(new[] { keep, a, b }, t => Assert.Equal("General", ContextNameOf(groups, t)));
        Assert.All(new[] { keep, a, b }, t => Assert.Equal("Ventana principal", groups.Main.WindowOf(t)));
        Assert.Equal(new[] { "Ventana principal" }, groups.Main.WindowNames);
        groups.CloseAll();
    });

    [Fact]
    public void Eliminar_un_contexto_distinto_del_activo_no_cambia_lo_que_se_ve() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var inTema = groups.NewTab();
        Switch(groups, General(groups));

        Assert.True(Bool(groups, "DeleteContext", tema));

        Assert.Equal("General", ActiveName(groups));
        Assert.Same(tab, groups.Main.Selected);
        Assert.Equal("General", ContextNameOf(groups, inTema));
        groups.CloseAll();
    });

    [Fact]
    public void Eliminar_un_contexto_con_un_grupo_de_sesion_conserva_la_sesion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        var (group, first, second) = await groups.Pair("CREATE TEMP TABLE marca (n INTEGER); INSERT INTO marca VALUES (7);");

        Assert.True(Bool(groups, "DeleteContext", tema));

        Assert.Equal("General", ContextNameOf(groups, first));
        Assert.True(group.Session.IsOpen);
        Assert.Equal(Ok, await Run(first, "SELECT * FROM marca;"));
        groups.CloseAll();
    });

    // ---------- Cerrar ----------

    [Fact]
    public void Cerrar_todas_solo_cierra_las_del_contexto_activo() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var general = groups.NewTab();
        var tema = Create(groups, "Tema A");
        Switch(groups, tema);
        QueryTab a = groups.NewTab(), b = groups.NewTab();

        groups.Main.Call("CloseAll_Click", null, new RoutedEventArgs());

        Assert.Equal(new[] { general }, groups.Main.Tabs);
        groups.CloseAll();
    });

    // ---------- Título ----------

    [Fact]
    public void El_titulo_nombra_el_contexto_salvo_en_General() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        groups.NewTab();
        var tema = Create(groups, "Tema A");
        Assert.DoesNotContain("[", groups.Main.Window.Title);

        Switch(groups, tema);
        groups.NewTab();

        Assert.StartsWith("[Tema A] ", groups.Main.Window.Title);
        Switch(groups, General(groups));
        Assert.DoesNotContain("[", groups.Main.Window.Title);
        groups.CloseAll();
    });
}
