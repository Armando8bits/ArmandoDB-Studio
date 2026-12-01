using System.Collections;
using System.Reflection;

namespace MySmdb.Tests;

/// <summary>
/// La ventana principal sin mostrarla: se construye, se le da una conexión ya "abierta" y se llama a sus
/// operaciones internas. No se muestra porque al cargarse abre el diálogo de conexión.
/// </summary>
internal sealed class MainWindowHarness
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public MainWindow Window { get; } = Create();

    private static MainWindow Create()
    {
        var window = new MainWindow();
        // Las ventanas nuevas que se creen en las pruebas no se muestran.
        typeof(MainWindow).GetField("_showNewWindows", Private)!.SetValue(window, false);
        return window;
    }

    private object Pane(QueryTab tab) => Entry(tab).GetType().GetProperty("Group")!.GetValue(Entry(tab))!;
    private static object AreaOf(object pane) => pane.GetType().GetProperty("Area")!.GetValue(pane)!;
    private static string NameOf(object area) => (string)area.GetType().GetProperty("Name")!.GetValue(area)!;

    /// <summary>La ventana (zona) donde se ve la pestaña.</summary>
    public object AreaOfTab(QueryTab tab) => AreaOf(Pane(tab));

    /// <summary>El nombre de la ventana donde está la pestaña: "Ventana principal", "Ventana 2"...</summary>
    public string WindowOf(QueryTab tab) => NameOf(AreaOfTab(tab));

    /// <summary>Los nombres de las ventanas que hay, la principal primero.</summary>
    public List<string> WindowNames =>
        ((IEnumerable)typeof(MainWindow).GetField("_areas", Private)!.GetValue(Window)!).Cast<object>().Select(NameOf).ToList();

    public object AreaNamed(string name) =>
        ((IEnumerable)typeof(MainWindow).GetField("_areas", Private)!.GetValue(Window)!).Cast<object>().Single(a => NameOf(a) == name);

    /// <summary>Crea una ventana nueva (sin mostrarla) y devuelve su zona.</summary>
    public object NewWindow() => AreaOf(Call("NewFloatingPane")!);

    public void AddConnection(ConnectionProfile profile, params string[] databases)
    {
        var field = typeof(MainWindow).GetField("_databases", Private)!;
        ((Dictionary<ConnectionProfile, List<string>>)field.GetValue(Window)!)[profile] = databases.ToList();
    }

    public object? Call(string method, params object?[] args) =>
        typeof(MainWindow).GetMethods(Private).Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(Window, args);

    /// <summary>Las pestañas abiertas, en orden.</summary>
    public List<QueryTab> Tabs => Entries.Select(TabOf).ToList();

    /// <summary>La entrada (privada) de la ventana para esa pestaña, para pasarla a sus operaciones.</summary>
    public object Entry(QueryTab tab) => Entries.Single(e => TabOf(e) == tab);

    public bool IsPinned(QueryTab tab) => (bool)Entry(tab).GetType().GetProperty("Pinned")!.GetValue(Entry(tab))!;

    /// <summary>¿Se ve su encabezado en la franja?</summary>
    public bool IsShown(QueryTab tab) =>
        ((System.Windows.UIElement)Entry(tab).GetType().GetProperty("Header")!.GetValue(Entry(tab))!).Visibility == System.Windows.Visibility.Visible;

    /// <summary>La pestaña sobre la que actúan los menús.</summary>
    public QueryTab? Selected => (QueryTab?)typeof(MainWindow).GetProperty("Current", Private)!.GetValue(Window);

    private IEnumerable<object> Entries => ((IEnumerable)typeof(MainWindow).GetField("_tabs", Private)!.GetValue(Window)!).Cast<object>();

    private static QueryTab TabOf(object entry) => (QueryTab)entry.GetType().GetProperty("Tab")!.GetValue(entry)!;
}

/// <summary>Flechas arriba y abajo en la primera y la última línea del editor.</summary>
public class EditorArrowTests
{
    [Fact]
    public void Abajo_en_la_ultima_linea_va_al_final_y_arriba_en_la_primera_al_principio() => Ui.Run(async () =>
    {
        var owner = Ui.HiddenOwner();
        try
        {
            var tab = new QueryTab(ConnectionProfile.Offline, null, "Consulta1.sql");
            owner.Content = tab;
            tab.SetText("SELECT 1;\nSELECT 22;\nFROM tabla_larga");
            await Ui.Settle();
            var area = tab.SqlEditor.TextArea;
            int end = tab.SqlEditor.Document.TextLength;

            void Press(System.Windows.Input.Key key) => area.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(area)!, 0, key)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });

            // Última línea, a mitad: abajo lleva al último carácter.
            tab.SqlEditor.CaretOffset = end - 5;
            Press(System.Windows.Input.Key.Down);
            Assert.Equal(end, tab.SqlEditor.CaretOffset);

            // Primera línea, a mitad: arriba lleva al primero.
            tab.SqlEditor.CaretOffset = 4;
            Press(System.Windows.Input.Key.Up);
            Assert.Equal(0, tab.SqlEditor.CaretOffset);

            // En una línea intermedia no cambia nada: la flecha sigue su camino normal.
            tab.SqlEditor.CaretOffset = 12;
            Press(System.Windows.Input.Key.Down);
            Assert.NotEqual(end, tab.SqlEditor.CaretOffset);
            tab.Close();
        }
        finally
        {
            owner.Close();
        }
    });
}

/// <summary>Menú de clic derecho del editor.</summary>
public class EditorMenuTests
{
    [Fact]
    public void Cortar_y_copiar_solo_se_ofrecen_con_texto_seleccionado() => Ui.Run(async () =>
    {
        var owner = Ui.HiddenOwner();
        try
        {
            var tab = new QueryTab(ConnectionProfile.Offline, null, "Consulta1.sql");
            owner.Content = tab;
            tab.SetText("SELECT 1;\nSELECT 2;");
            await Ui.Settle();
            var menu = tab.SqlEditor.ContextMenu!;
            var items = menu.Items.OfType<System.Windows.Controls.MenuItem>().ToDictionary(i => (string)i.Header);
            Assert.Equal(new[] { "Cortar", "Copiar", "Pegar", "Seleccionar todo" }, items.Keys.ToArray());

            // Se avisa al menú de que se abre, sin abrirlo en pantalla: con el escritorio de Windows bloqueado los
            // menús emergentes no llegan a abrirse, y la prueba no debe depender de eso. Se mira lo que decide el
            // menú (su valor propio de IsEnabled): el estado final combina eso con lo que diga la orden, que WPF
            // actualiza cuando le parece y haría la prueba intermitente.
            async Task<(bool Cut, bool Copy)> Open()
            {
                menu.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.ContextMenu.OpenedEvent, menu));
                await Ui.Settle();
                static bool Offered(System.Windows.Controls.MenuItem item) =>
                    item.ReadLocalValue(System.Windows.UIElement.IsEnabledProperty) is not false;
                return (Offered(items["Cortar"]), Offered(items["Copiar"]));
            }

            // Sin selección: ni cortar ni copiar.
            Assert.Equal((false, false), await Open());

            tab.SqlEditor.Select(0, 6);
            Assert.Equal((true, true), await Open());
            // Con algo seleccionado, el editor sí permite copiar.
            Assert.True(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, tab.SqlEditor.TextArea));

            tab.SqlEditor.SelectionLength = 0;
            Assert.Equal((false, false), await Open());
            tab.Close();
        }
        finally
        {
            owner.Close();
        }
    });
}

public class MainWindowTests
{
    [Fact]
    public void Ocultar_las_barras_se_recuerda_en_la_siguiente_ventana() => Ui.Run(async () =>
    {
        var settings = AppSettings.Current;
        var previous = (settings.ShowMenuBar, settings.ShowToolBar);
        try
        {
            (settings.ShowMenuBar, settings.ShowToolBar) = (true, true);
            var window = new MainWindowHarness().Window;
            var menu = (System.Windows.Controls.MenuItem)window.FindName("ShowMenuItem");
            var toolBar = (System.Windows.Controls.MenuItem)window.FindName("ShowToolBarItem");
            Assert.Equal((true, true), (menu.IsChecked, toolBar.IsChecked));

            // Desmarcar las dos opciones, como al pulsarlas.
            menu.IsChecked = toolBar.IsChecked = false;
            menu.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, menu));
            await Ui.Settle();

            Assert.Equal((false, false), (settings.ShowMenuBar, settings.ShowToolBar));
            foreach (var other in new[] { window, new MainWindowHarness().Window })
            {
                Assert.Equal(System.Windows.Visibility.Collapsed, ((System.Windows.UIElement)other.FindName("MainMenu")).Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, ((System.Windows.UIElement)other.FindName("MainToolBar")).Visibility);
            }
        }
        finally
        {
            (settings.ShowMenuBar, settings.ShowToolBar) = previous;
            settings.Save();
        }
    });

    [Fact]
    public void Las_opciones_guardadas_sin_las_barras_las_dejan_a_la_vista()
    {
        // Un archivo de opciones de una versión anterior (o recortado a mano) no puede dejar la ventana sin menú.
        var old = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{ "ShowExplorer": false }""")!;
        Assert.Equal((true, true, false), (old.ShowMenuBar, old.ShowToolBar, old.ShowExplorer));
    }

    [Theory]
    [InlineData(System.Windows.Input.Key.A, "_Archivo")]
    [InlineData(System.Windows.Input.Key.E, "_Editar")]
    [InlineData(System.Windows.Input.Key.C, "_Consulta")]
    [InlineData(System.Windows.Input.Key.V, "_Ventana")]
    [InlineData(System.Windows.Input.Key.H, "_Herramientas")]
    [InlineData(System.Windows.Input.Key.Y, "A_yuda")]
    [InlineData(System.Windows.Input.Key.Z, null)]
    [InlineData(System.Windows.Input.Key.F4, null)]        // Alt+F4 sigue cerrando la ventana
    [InlineData(System.Windows.Input.Key.Left, null)]      // Alt+flecha sigue dividiendo la vista
    [InlineData(System.Windows.Input.Key.Enter, null)]
    public void Alt_y_una_letra_abren_solo_el_menu_de_esa_letra(System.Windows.Input.Key key, string? menu) => Ui.Run(() =>
    {
        var found = (System.Windows.Controls.MenuItem?)new MainWindowHarness().Call("MenuFor", key);
        Assert.Equal(menu, found?.Header);
    });

    [Fact]
    public void El_menu_ensenado_con_Alt_vuelve_a_ocultarse_pero_el_fijo_no() => Ui.Run(async () =>
    {
        var settings = AppSettings.Current;
        bool previous = settings.ShowMenuBar;
        try
        {
            foreach (bool pinned in new[] { false, true })
            {
                settings.ShowMenuBar = pinned;
                var main = new MainWindowHarness();
                var menu = (System.Windows.UIElement)main.Window.FindName("MainMenu");
                main.Call("PeekMenu");
                Assert.Equal(System.Windows.Visibility.Visible, menu.Visibility);

                main.Call("HideMenuWhenUnused");   // ya nadie lo usa: ni foco ni submenús abiertos
                await Ui.Settle();

                Assert.Equal(pinned ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed, menu.Visibility);
                Assert.Equal(pinned, settings.ShowMenuBar);   // enseñarlo no cambia la preferencia
            }
        }
        finally
        {
            settings.ShowMenuBar = previous;
        }
    });

    [Fact]
    public void Salir_no_pide_guardar_y_los_cambios_vuelven_al_abrir_otra_vez() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        // Nombre propio para no mezclar su sesión con la de otras pruebas.
        var profile = new ConnectionProfile { Kind = DbKind.Sqlite, FilePath = db.Profile.FilePath, Database = "main", Alias = "salir-" + Guid.NewGuid().ToString("N")[..8] };
        string edited = folder.File("editado.sql"), clean = folder.File("intacto.sql");
        File.WriteAllText(edited, "SELECT 'en disco';");
        File.WriteAllText(clean, "SELECT 'sin tocar';");

        var before = new MainWindowHarness();
        before.AddConnection(profile, "main");
        var untitled = (QueryTab)before.Call("AddTab", profile, "main", null)!;
        untitled.SqlEditor.Document.Insert(0, "SELECT 'nunca guardada';");
        var changed = (QueryTab)before.Call("AddTab", profile, "main", null)!;
        changed.LoadFile(edited);
        changed.SqlEditor.Document.Insert(0, "-- cambio sin guardar\n");
        var unchanged = (QueryTab)before.Call("AddTab", profile, "main", null)!;
        unchanged.LoadFile(clean);
        var offline = (QueryTab)before.Call("AddTab", ConnectionProfile.Offline, null, null)!;
        offline.SqlEditor.Document.Insert(0, "SELECT 'sin conexión';");
        before.Call("AddTab", profile, "main", null);   // una consulta vacía: no hay nada que conservar

        // Salir: sin preguntas (una pregunta dejaría la prueba esperando) y sin cancelar el cierre.
        var closing = new System.ComponentModel.CancelEventArgs();
        before.Call("Window_Closing", null, closing);
        Assert.False(closing.Cancel);
        Assert.Empty(before.Tabs);
        Assert.Equal("SELECT 'en disco';", File.ReadAllText(edited));   // no se guardó nada en los archivos

        // Al volver: al conectar vuelven las pestañas de esa conexión, con sus cambios aún pendientes de guardar.
        var after = new MainWindowHarness();
        after.AddConnection(profile, "main");
        Assert.True((bool)after.Call("RestoreSession", profile, "main", null)!);
        var restored = after.Tabs;
        Assert.Equal(3, restored.Count);
        Assert.Equal(("SELECT 'nunca guardada';", true, (string?)null), (restored[0].SqlEditor.Text, restored[0].IsDirty, restored[0].FilePath));
        Assert.Equal(("-- cambio sin guardar\nSELECT 'en disco';", true, edited), (restored[1].SqlEditor.Text, restored[1].IsDirty, restored[1].FilePath));
        Assert.Equal(("SELECT 'sin tocar';", false, clean), (restored[2].SqlEditor.Text, restored[2].IsDirty, restored[2].FilePath));

        // Guardar la que tenía archivo lo escribe en ese archivo.
        restored[1].SaveFile(restored[1].FilePath!);
        Assert.Equal("-- cambio sin guardar\nSELECT 'en disco';", File.ReadAllText(edited));

        // Las que estaban sin conexión vuelven al arrancar, y solo una vez.
        after.Call("RestoreOfflineSession");
        var back = Assert.Single(after.Tabs, t => t.IsOffline);
        Assert.Equal(("SELECT 'sin conexión';", true), (back.SqlEditor.Text, back.IsDirty));
        after.Call("RestoreOfflineSession");
        Assert.Single(after.Tabs, t => t.IsOffline);

        foreach (var tab in after.Tabs) tab.Close();
    });

    [Fact]
    public void Desconectar_no_cierra_los_scripts_los_deja_sin_conexion() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        using var folder = new TempFolder();
        string file = folder.File("guardado.sql");
        File.WriteAllText(file, "SELECT 'de archivo';");
        var main = new MainWindowHarness();
        main.AddConnection(db.Profile, "main");

        var edited = (QueryTab)main.Call("AddTab", db.Profile, "main", null)!;
        edited.SqlEditor.Document.Insert(0, "SELECT 'sin guardar';");
        var fromFile = (QueryTab)main.Call("AddTab", db.Profile, "main", null)!;
        fromFile.LoadFile(file);
        main.Call("AddTab", db.Profile, "main", null);   // una consulta nueva, vacía

        await (Task)main.Call("DisconnectAsync", db.Profile)!;

        // Los dos scripts siguen abiertos, con su texto y su estado, pero ya sin conexión; la vacía se cerró sin preguntar.
        Assert.Equal(new[] { edited, fromFile }, main.Tabs);
        Assert.All(main.Tabs, tab => Assert.True(tab.IsOffline));
        Assert.Equal(("SELECT 'sin guardar';", true), (edited.SqlEditor.Text, edited.IsDirty));
        Assert.Equal(("SELECT 'de archivo';", false, file), (fromFile.SqlEditor.Text, fromFile.IsDirty, fromFile.FilePath));
        Assert.True(edited.SqlEditor.CanUndo);   // ni siquiera se pierde el historial de deshacer

        // Sin conexión no se ejecuta nada hasta volver a conectar.
        await edited.ExecuteAsync();
        Assert.Equal("Sin conexión.", edited.StatusText);
        foreach (var tab in main.Tabs) tab.Close();
    });

    [Fact]
    public void Abrir_dos_resultados_de_la_busqueda_abre_dos_pestanas_independientes() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        await db.RunAsync("CREATE TABLE cliente (id INTEGER PRIMARY KEY, nombre TEXT); CREATE TABLE pedido (id INTEGER PRIMARY KEY, cliente_id INTEGER);");
        var main = new MainWindowHarness();
        main.AddConnection(db.Profile, "main");

        var first = new SearchHit(SchemaObject.Table, "cliente", null, SearchHit.InColumn, "nombre  TEXT");
        var second = new SearchHit(SchemaObject.Table, "pedido", null, SearchHit.InColumn, "cliente_id  INTEGER");
        await (Task)main.Call("OpenSearchHitAsync", db.Profile, "main", first, "nombre")!;
        await (Task)main.Call("OpenSearchHitAsync", db.Profile, "main", second, "cliente")!;

        var tabs = main.Tabs;
        Assert.Equal(2, tabs.Count);
        Assert.StartsWith("CREATE TABLE cliente", tabs[0].SqlEditor.Text);
        Assert.StartsWith("CREATE TABLE pedido", tabs[1].SqlEditor.Text);
        // Sin nada seleccionado y con el cursor al final, en una línea nueva: lo siguiente que se escriba va después.
        foreach (var tab in tabs)
        {
            Assert.Equal("", tab.SqlEditor.SelectedText);
            Assert.Equal(tab.SqlEditor.Text.Length, tab.SqlEditor.CaretOffset);
            Assert.EndsWith("\n", tab.SqlEditor.Text);
            Assert.False(tab.IsDirty);
            tab.Close();
        }
    });
}
