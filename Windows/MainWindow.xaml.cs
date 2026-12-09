using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MySmdb;

public partial class MainWindow : Window
{
    private enum NodeKind { Server, Database, Folder, Table, View, Procedure, Function, Trigger, Index }

    /// <summary>Nodo del explorador. <paramref name="Table"/>: tabla a la que pertenece un trigger o un índice.</summary>
    private record Node(NodeKind Kind, ConnectionProfile Profile, string? Database = null, string? Name = null, string? Table = null);

    private class TabEntry
    {
        public required QueryTab Tab { get; init; }
        public required Border Header { get; init; }
        public required TextBlock Title { get; init; }
        public required Button PinButton { get; init; }
        /// <summary>Línea inferior del color de su grupo de sesión.</summary>
        public required Border GroupMark { get; init; }
        public bool Pinned { get; set; }
        public required TabGroup Group { get; set; }
    }

    /// <summary>Un panel de la vista dividida, con sus propias franjas de pestañas (ancladas y normales).</summary>
    private class TabGroup
    {
        public required DockPanel Root { get; init; }
        public required Border PinnedRow { get; init; }
        public required WrapPanel PinnedStrip { get; init; }
        public required WrapPanel NormalStrip { get; init; }
        public required Grid Host { get; init; }
        public required GroupArea Area { get; init; }
        public TabEntry? Selected { get; set; }
    }

    /// <summary>
    /// Zona de pestañas de una ventana: la de la ventana principal o la de una ventana flotante
    /// (para llevar pestañas a otro monitor). Cada zona tiene uno o dos grupos (vista dividida).
    /// </summary>
    private class GroupArea
    {
        public required Grid Grid { get; init; }
        /// <summary>Cómo se llama la ventana en los menús y en el explorador de grupos.</summary>
        public string Name { get; set; } = "Ventana principal";
        public List<TabGroup> Groups { get; } = new();
        /// <summary>Vista dividida: true = izquierda/derecha; false = arriba/abajo.</summary>
        public bool SideBySide { get; set; } = true;
        /// <summary>Último grupo usado de la zona: el que se reactiva al volver a su ventana.</summary>
        public TabGroup? ActiveGroup { get; set; }
        /// <summary>Ventana flotante de la zona; null en la zona de la ventana principal.</summary>
        public Window? Window { get; init; }
        public StatusBarView? Status { get; init; }
        /// <summary>Botón Cancelar de la ventana flotante: solo activo mientras su pestaña ejecuta algo.</summary>
        public Button? CancelButton { get; set; }
        /// <summary>Ejecutar y Plan de la ventana flotante: se desactivan mientras su pestaña ejecuta algo.</summary>
        public Button? ExecuteButton { get; set; }
        public Button? PlanButton { get; set; }
        /// <summary>"Quitar división" de la ventana flotante: solo activo con la vista dividida.</summary>
        public Button? UnsplitButton { get; set; }
        /// <summary>Botones de dividir de la ventana flotante: se desactiva el de la orientación ya aplicada.</summary>
        public Button? SplitSideButton { get; set; }
        public Button? SplitStackButton { get; set; }
        /// <summary>El contexto al que pertenece la ventana.</summary>
        public WorkContext? Context { get; set; }
        /// <summary>La ventana principal de su contexto (las flotantes tienen ventana propia).</summary>
        public bool IsMain => Window == null;
        /// <summary>false mientras su contexto no es el activo: una flotante así está oculta.</summary>
        public bool Shown { get; set; } = true;
    }

    private const string FileFilter = "Archivos SQL (*.sql)|*.sql|Todos los archivos (*.*)|*.*";
    private static readonly object Placeholder = new();

    private readonly Dictionary<ConnectionProfile, List<string>> _databases = new();
    private readonly List<TabEntry> _tabs = new();
    /// <summary>La ventana principal del contexto activo.</summary>
    private GroupArea _main => _activeContext.Main;
    /// <summary>Todas las zonas, de todos los contextos.</summary>
    private readonly List<GroupArea> _areas = new();
    private TabGroup _activeGroup;

    private IEnumerable<TabGroup> AllGroups => _areas.SelectMany(a => a.Groups);
    private TabEntry? _dragCandidate;
    private Point _dragStart;
    private int _queryCounter;
    private bool _syncingCombo;
    private bool _suspendSessionSave;
    private GridLength _explorerWidth = new(270);

    public MainWindow()
    {
        InitializeComponent();
        RestorePlacement();
        _activeContext = AddContext(DefaultContextName);
        _activeGroup = _activeContext.Main.Groups[0];
        // Al volver a esta ventana desde una flotante, sus menús y botones actúan sobre sus propias pestañas.
        Activated += (_, _) => ActivateArea(_main);
        SetExplorerVisible(AppSettings.Current.ShowExplorer);

        UpdateThemeMenu();
        // Los mismos iconos que en la pantalla de conexión.
        ConnectButton.Content = ExplorerIcons.Header(ExplorerIcon.Connect, "Conectar");
        DisconnectButton.Content = ExplorerIcons.Header(ExplorerIcon.Disconnect, "Desconectar");
        ConnectMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Connect);
        DisconnectMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Disconnect);

        // Las acciones llevan el mismo icono en la barra, en los menús y en las ventanas flotantes.
        ExecuteButton.Content = ExplorerIcons.Header(ExplorerIcon.Execute, "Ejecutar");
        ExplainButton.Content = ExplorerIcons.Header(ExplorerIcon.Plan, "Plan");
        CancelButton.Content = ExplorerIcons.Header(ExplorerIcon.Cancel, "Cancelar");
        NewQueryButton.Content = ExplorerIcons.Header(ExplorerIcon.NewQuery, "Nueva consulta");
        UpdateRecentMenu();
        SaveButton.Content = ExplorerIcons.Create(ExplorerIcon.Save);
        SaveAllButton.Content = ExplorerIcons.Create(ExplorerIcon.SaveAll);
        UndoButton.Content = ExplorerIcons.Create(ExplorerIcon.Undo);
        RedoButton.Content = ExplorerIcons.Create(ExplorerIcon.Redo);
        ExecuteMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Execute);
        ExecuteStatementMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Execute);
        ExplainMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Plan);
        CancelMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Cancel);
        DiagramMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Diagram);
        SplitSideMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.SplitSide);
        SplitStackMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.SplitStack);
        UnsplitMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Unsplit);
        MoveToWindowMenuItem.Icon = ExplorerIcons.Create(ExplorerIcon.Float);
        // El resto de opciones del menú principal toman su icono por el texto (ver MenuIcons).
        MenuIcons.Apply(MainMenu);
        EnableExplorerDrag();
        HistoryEnabledItem.IsChecked = AppSettings.Current.HistoryEnabled;
        UpdateHistoryMenu();
        SnippetsEnabledItem.IsChecked = AppSettings.Current.SnippetsEnabled;
        AutoCompleteItem.IsChecked = AppSettings.Current.AutoCompleteEnabled;
        ConfirmDangerousItem.IsChecked = AppSettings.Current.ConfirmDangerous;
        ConfirmProductionItem.IsChecked = AppSettings.Current.ConfirmProductionWrites;
        InitializeBars();
        InitializeSessionGroups();
        InitializeGroupsView();
        Theme.Changed += Theme_Changed;
        // Al volver a la aplicación se da por visto el aviso de una consulta larga que falló.
        Activated += (_, _) =>
        {
            if (!_failedUnseen) return;
            _failedUnseen = false;
            UpdateTaskbarProgress();
        };
        Closed += (_, _) => Theme.Changed -= Theme_Changed;
    }

    // ---------- Tema ----------

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        var choice = Theme.Parse((string)((MenuItem)sender).Tag);
        AppSettings.Current.Theme = choice.ToString();
        try { AppSettings.Current.Save(); } catch { }
        Theme.Apply(choice);
    }

    private void Theme_Changed()
    {
        UpdateThemeMenu();
        foreach (var entry in _tabs)
        {
            entry.Tab.ApplyTheme();
            StyleHeader(entry);
        }
    }

    private void UpdateThemeMenu()
    {
        ThemeSystemItem.IsChecked = Theme.Choice == ThemeChoice.System;
        ThemeLightItem.IsChecked = Theme.Choice == ThemeChoice.Light;
        ThemeDarkItem.IsChecked = Theme.Choice == ThemeChoice.Dark;
    }

    private void ToggleExplorer_Click(object sender, RoutedEventArgs e)
    {
        bool show = ExplorerPanel.Visibility != Visibility.Visible;
        SetExplorerVisible(show);
        AppSettings.Current.ShowExplorer = show;
        try { AppSettings.Current.Save(); } catch { }
    }

    /// <summary>Tamaño, posición y ancho del explorador como se dejaron al salir (si siguen cabiendo en pantalla).</summary>
    private void RestorePlacement()
    {
        var settings = AppSettings.Current;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (WindowPlacement.Fit(settings.WindowBounds, screen) is { } bounds)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        }
        WindowState = settings.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        _explorerWidth = new GridLength(Math.Clamp(settings.ExplorerWidth, 80, 1200));
    }

    /// <summary>Al salir: tamaño y posición (los de sin maximizar, aunque esté maximizada) y ancho del explorador.</summary>
    private void SavePlacement()
    {
        var settings = AppSettings.Current;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0) settings.WindowBounds = new[] { bounds.Left, bounds.Top, bounds.Width, bounds.Height };
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        double explorer = ExplorerPanel.Visibility == Visibility.Visible ? ExplorerColumn.ActualWidth : _explorerWidth.Value;
        if (explorer > 0) settings.ExplorerWidth = explorer;
        try { settings.Save(); } catch { }
    }

    private void SetExplorerVisible(bool show)
    {
        // Al ocultarlo se recuerda el ancho que el usuario le había dado.
        if (!show && ExplorerPanel.Visibility == Visibility.Visible)
            _explorerWidth = ExplorerColumn.Width;

        ExplorerPanel.Visibility = ExplorerSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ExplorerColumn.MinWidth = show ? 80 : 0;
        ExplorerColumn.Width = show ? _explorerWidth : new GridLength(0);
        ExplorerToggle.IsChecked = show;
    }

    /// <summary>Pestaña seleccionada del grupo activo: sobre ella actúan los menús y atajos.</summary>
    private TabEntry? ActiveEntry => _activeGroup.Selected;

    private QueryTab? Current => ActiveEntry?.Tab;

    /// <summary>Pestañas de un grupo en el orden en que se ven: primero las ancladas.</summary>
    private List<TabEntry> VisualOrder(TabGroup group) =>
        _tabs.Where(t => t.Group == group && t.Pinned).Concat(_tabs.Where(t => t.Group == group && !t.Pinned)).ToList();

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        StartRecovery();
        RestoreContexts(ContextStore.Load());
        RestoreOfflineSession();
        // Directamente al diálogo: conectar no debe llevarse a la conexión elegida una pestaña restaurada sin conexión.
        await ConnectCoreAsync(emptyTab: true);
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(App.DataFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(App.DataFolder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo abrir la carpeta de datos", ex);
        }
    }

    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromSeconds(20) };

    /// <summary>
    /// Copia de recuperación de las consultas sin guardar (ver RecoveryStore): avisa si la ejecución anterior
    /// dejó alguna y empieza a guardar las de esta cada pocos segundos.
    /// </summary>
    private void StartRecovery()
    {
        var recovered = RecoveryStore.CollectFromCrashes();
        RecoveryStore.Start(() => _tabs
            .Where(t => t.Tab.IsDirty && t.Tab.SqlEditor.Text.Trim().Length > 0)
            .DistinctBy(t => t.Tab.Script)   // un script con varias vistas se guarda una vez
            .Select(t => new UnsavedQuery(t.Tab.Title, t.Tab.Profile.Name, t.Tab.FilePath, t.Tab.SqlEditor.Text)).ToList());
        _recoveryTimer.Tick += (_, _) => RecoveryStore.SaveIfChanged();
        _recoveryTimer.Start();

        if (recovered is not { } found) return;
        var answer = MessageBox.Show(this,
            $"La última vez {App.Name} no se cerró correctamente.\n\nSe recuperaron {found.Count} consulta(s) con cambios sin guardar en:\n{found.Folder}\n\n" +
            "Puedes abrirlas con Archivo → Abrir. ¿Abrir ahora esa carpeta?",
            "Consultas recuperadas", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer != MessageBoxResult.Yes) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(found.Folder) { UseShellExecute = true }); }
        catch (Exception ex) { Errors.Show(this, "No se pudo abrir la carpeta", ex); }
    }

    // ---------- Atajos de teclado ----------

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleHiddenMenuKey(sender, e)) return;
        var modifiers = Keyboard.Modifiers;
        if ((modifiers == ModifierKeys.Control && e.Key == Key.E) || (modifiers == ModifierKeys.None && e.Key == Key.F5))
        {
            e.Handled = true;
            await ExecuteCurrentAsync();
        }
        else if (modifiers == ModifierKeys.Control && e.Key is Key.Enter or Key.Return
                 && Keyboard.FocusedElement is ICSharpCode.AvalonEdit.Editing.TextArea)   // en otros controles, Ctrl+Intro es suyo
        {
            e.Handled = true;
            await ExecuteCurrentStatementAsync();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.N)
        {
            e.Handled = true;
            NewQueryFromCurrent();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.L)
        {
            e.Handled = true;
            await ExplainCurrentAsync();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.B)
        {
            e.Handled = true;
            ToggleExplorer_Click(sender, e);
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            // Aunque el foco esté en la cuadrícula o en Mensajes, se busca en el editor SQL.
            e.Handled = true;
            Current?.OpenSearch();
        }
        // Reemplazar pasó a Ctrl+Mayús+H: Ctrl+H es ahora el historial de consultas.
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.H)
        {
            e.Handled = true;
            OpenReplace();
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.L)
        {
            e.Handled = true;
            Current?.ToggleResultFilter();
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            e.Handled = true;
            FormatCurrent();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.T)
        {
            e.Handled = true;
            Current?.ToggleResultsAsText();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.Space)
        {
            e.Handled = true;
            Current?.ShowCompletion(forced: true);
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            e.Handled = true;
            OpenFile();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            e.Handled = true;
            if (Current != null) Save(Current, saveAs: false);
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S)
        {
            e.Handled = true;
            SaveAll();
        }
        else if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.B)
        {
            e.Handled = true;
            SearchDatabase();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.H)
        {
            e.Handled = true;
            ShowHistory();
        }
        else if (modifiers == ModifierKeys.None && e.Key == Key.F2 && ActiveEntry is { } toRename
                 && Keyboard.FocusedElement is not (System.Windows.Controls.TextBox or PasswordBox))
        {
            e.Handled = true;
            RenameTab(toRename);
        }
        else if (modifiers == ModifierKeys.Alt && (e.Key == Key.System ? e.SystemKey : e.Key) is Key.Left or Key.Right or Key.Up or Key.Down
                 && Keyboard.FocusedElement is not (ComboBox or ComboBoxItem))   // en un desplegable, Alt+↓ lo abre
        {
            // Alt + flecha: la pestaña actual se va a ese lado y las demás al contrario.
            // (Ctrl + flechas no vale: en el editor es saltar por palabras y desplazar el texto.)
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            SplitToward(sideBySide: key is Key.Left or Key.Right, activeSecond: key is Key.Right or Key.Down);
        }
        else if (modifiers == ModifierKeys.Alt && (e.Key == Key.System ? e.SystemKey : e.Key) is Key.Enter or Key.Return)
        {
            // Alt+Intro: quitar la división, sin tener que recordar hacia dónde se dividió.
            // (Alt+Espacio no vale: es el menú de sistema de la ventana en Windows.)
            e.Handled = true;
            Unsplit();
        }
        else if (e.Key == Key.R && modifiers == ModifierKeys.Control)
        {
            // Como en SSMS: Ctrl+R oculta o muestra el panel de resultados.
            e.Handled = true;
            Current?.ToggleMinimizeResults();
        }
        else if (e.Key == Key.R && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            Current?.ToggleMaximizeResults();
        }
        else if (modifiers == ModifierKeys.Control && e.Key == Key.W)
        {
            e.Handled = true;
            if (ActiveEntry != null) CloseTab(ActiveEntry);
        }
        else if (TabNavigationStep(e.Key, modifiers, Keyboard.FocusedElement) is { } step)
        {
            e.Handled = true;
            SelectRelative(step);
        }
        else if (modifiers == ModifierKeys.Alt && (e.SystemKey == Key.Pause || e.SystemKey == Key.Cancel))
        {
            e.Handled = true;
            Current?.Cancel();
        }
    }

    /// <summary>
    /// Pasos para moverse entre pestañas con el teclado: Ctrl+Tab y Ctrl+AvPág siguen, con Mayús (o Ctrl+RePág) vuelven;
    /// Ctrl+→ y Ctrl+← también, salvo donde se escribe (en el editor y en los cuadros de texto son saltar por palabras).
    /// Null si la combinación no es de navegación.
    /// </summary>
    public static int? TabNavigationStep(Key key, ModifierKeys modifiers, object? focused)
    {
        bool typing = focused is ICSharpCode.AvalonEdit.Editing.TextArea or System.Windows.Controls.TextBox or PasswordBox
            or ComboBox or ComboBoxItem;
        return (key, modifiers) switch
        {
            (Key.Tab, ModifierKeys.Control) => 1,
            (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift) => -1,
            (Key.PageDown, ModifierKeys.Control) => 1,
            (Key.PageUp, ModifierKeys.Control) => -1,
            (Key.Right, ModifierKeys.Control) when !typing => 1,
            (Key.Left, ModifierKeys.Control) when !typing => -1,
            _ => null,
        };
    }

    // ---------- Menú y barra de herramientas ----------

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ConnectAsync();
    private void NewQuery_Click(object sender, RoutedEventArgs e) => NewQueryFromCurrent();
    private void Open_Click(object sender, RoutedEventArgs e) => OpenFile();
    private void Save_Click(object sender, RoutedEventArgs e) { if (Current != null) Save(Current, saveAs: false); }
    private void SaveAs_Click(object sender, RoutedEventArgs e) { if (Current != null) Save(Current, saveAs: true); }
    private void SaveAll_Click(object sender, RoutedEventArgs e) => SaveAll();

    /// <summary>
    /// Cierra todas las pestañas de todas las ventanas, menos las ancladas. Se detiene si en alguna se cancela
    /// el "¿guardar los cambios?".
    /// </summary>
    private void CloseAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in _tabs.Where(t => !t.Pinned && t.Group.Area.Context == _activeContext).ToList())
            if (!CloseTab(entry)) break;
    }
    private void CloseTab_Click(object sender, RoutedEventArgs e) { if (ActiveEntry != null) CloseTab(ActiveEntry); }
    private void MinimizeResults_Click(object sender, RoutedEventArgs e) => Current?.ToggleMinimizeResults();
    private void MaximizeResults_Click(object sender, RoutedEventArgs e) => Current?.ToggleMaximizeResults();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private async void Execute_Click(object sender, RoutedEventArgs e) => await ExecuteCurrentAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Current?.Cancel();

    private async void Explain_Click(object sender, RoutedEventArgs e) => await ExplainCurrentAsync();
    private void Find_Click(object sender, RoutedEventArgs e) => Current?.OpenSearch();
    private void Replace_Click(object sender, RoutedEventArgs e) => OpenReplace();

    private ReplaceDialog? _replaceDialog;

    /// <summary>Ventana de reemplazar, única y no modal; siempre actúa sobre la pestaña activa.</summary>
    private void OpenReplace()
    {
        if (_replaceDialog == null)
        {
            _replaceDialog = new ReplaceDialog(this, () => Current?.SqlEditor);
            _replaceDialog.Closed += (_, _) => _replaceDialog = null;
            _replaceDialog.Show();
        }
        _replaceDialog.Prefill(Current?.SqlEditor.SelectedText);
        _replaceDialog.Activate();
    }

    private void Format_Click(object sender, RoutedEventArgs e) => FormatCurrent();
    private void Complete_Click(object sender, RoutedEventArgs e) => Current?.ShowCompletion(forced: true);

    private void FormatCurrent()
    {
        if (Current?.FormatSql() is { } warning)
            MessageBox.Show(this, warning, "Formatear SQL", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void AutoComplete_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.AutoCompleteEnabled = AutoCompleteItem.IsChecked;
        try { AppSettings.Current.Save(); } catch { }
    }

    private void SnippetsEnabled_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.SnippetsEnabled = SnippetsEnabledItem.IsChecked;
        try { AppSettings.Current.Save(); } catch { }
    }

    private void ConfirmSettings_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ConfirmDangerous = ConfirmDangerousItem.IsChecked;
        AppSettings.Current.ConfirmProductionWrites = ConfirmProductionItem.IsChecked;
        try { AppSettings.Current.Save(); } catch { }
    }

    private void Snippets_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            "Escribe la abreviatura en el editor y pulsa Tab:\n\n" + Snippets.Describe()
                + (AppSettings.Current.SnippetsEnabled ? "" : "\n\nAhora están desactivados: actívalos en el menú Editar."),
            "Fragmentos de código", MessageBoxButton.OK, MessageBoxImage.Information);

    private void TogglePin_Click(object sender, RoutedEventArgs e) { if (ActiveEntry != null) TogglePin(ActiveEntry); }
    private void NextTab_Click(object sender, RoutedEventArgs e) => SelectRelative(1);
    private void PreviousTab_Click(object sender, RoutedEventArgs e) => SelectRelative(-1);

    private void Font_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FontSettingsDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        foreach (var entry in _tabs)
            entry.Tab.ApplyFont();
    }

    private async Task ExecuteCurrentAsync()
    {
        if (Current is { } tab && await EnsureTabConnectedAsync(tab, "ejecutar la consulta"))
            await tab.ExecuteAsync();
    }

    /// <summary>Ctrl+Intro: la sentencia donde está el cursor (o la selección).</summary>
    private async Task ExecuteCurrentStatementAsync()
    {
        if (Current is { } tab && await EnsureTabConnectedAsync(tab, "ejecutar la consulta"))
            await tab.ExecuteCurrentStatementAsync();
    }

    private void ExecuteStatement_Click(object sender, RoutedEventArgs e) => ExecuteCurrentStatementAsync().Watch("Ejecutar la sentencia actual");

    private async Task ExplainCurrentAsync()
    {
        if (Current is { } tab && await EnsureTabConnectedAsync(tab, "obtener el plan de ejecución"))
            await tab.ExplainAsync();
    }

    /// <summary>
    /// Una pestaña abierta sin conexión la pide en el momento de necesitarla (ejecutar, plan). Si se cancela,
    /// la pestaña lo deja escrito como error y devuelve false.
    /// </summary>
    private async Task<bool> EnsureTabConnectedAsync(QueryTab tab, string action)
    {
        if (!tab.IsOffline) return true;
        if (tab.IsRunning) return false;

        var target = await ConnectCoreAsync(emptyTab: false);
        if (target == null)
        {
            tab.ReportNotConnected(action);
            return false;
        }
        // Al conectar se restaura la sesión de esa conexión: si este archivo estaba en ella, ya quedó conectado.
        if (tab.IsOffline) await tab.ChangeConnectionAsync(target.Value.Profile, target.Value.Database);
        SaveSessions();
        // La sesión restaurada pudo dejar a la vista otra pestaña: se vuelve a la que pidió la conexión.
        if (_tabs.FirstOrDefault(t => t.Tab == tab) is { } entry) Select(entry);
        return !tab.IsOffline;
    }

    /// <summary>Una base de datos de una conexión abierta, como se muestra en el desplegable: "base (conexión)".</summary>
    private sealed record DbTarget(ConnectionProfile Profile, string Database)
    {
        public override string ToString() => $"{Database}  ({Profile.Name})";
    }

    private async void DatabaseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombo || Current is not { } tab || DatabaseCombo.SelectedItem is not DbTarget target) return;
        if (target.Profile == tab.Profile)
        {
            await tab.ChangeDatabaseAsync(target.Database);
        }
        else if (tab.Group is { } group && !_confirmSession(
                     $"Cambiar \"{NameOf(tab)}\" a otra conexión la saca del grupo de sesión \"{group.Name}\".\n\n¿Continuar?"))
        {
            UpdateChrome();   // el desplegable vuelve a lo que la pestaña tiene
            return;
        }
        else
        {
            // Otra conexión: la pestaña (con su texto) pasa a ejecutarse contra ella.
            await tab.ChangeConnectionAsync(target.Profile, target.Database);
            RefreshTabs();
        }
        SaveSessions();
        tab.FocusEditor();
    }

    /// <summary>
    /// Cortar y Copiar del menú Editar: en un editor de texto solo se ofrecen si hay algo seleccionado. (El editor
    /// los da siempre por posibles, porque con el teclado y sin selección cortan o copian la línea entera.)
    /// </summary>
    private void EditMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;   // el aviso de un submenú de dentro no cuenta
        // Lo que tenía el teclado antes de abrir el menú: sobre eso actúan las órdenes.
        bool available = FocusManager.GetFocusedElement(this) is not ICSharpCode.AvalonEdit.Editing.TextArea area || !area.Selection.IsEmpty;
        CutMenuItem.IsEnabled = CopyMenuItem.IsEnabled = available;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Current?.SqlEditor.Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Current?.SqlEditor.Redo();
    private void ToggleResultFilter_Click(object sender, RoutedEventArgs e) => Current?.ToggleResultFilter();
    private void ToggleResultsText_Click(object sender, RoutedEventArgs e) => Current?.ToggleResultsAsText();
    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow(this).ShowDialog();

    private void Shortcuts_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this,
            "Ctrl+E / F5\t\tEjecutar la selección o todo\n" +
            "Ctrl+Intro\t\tEjecutar la sentencia donde está el cursor\n" +
            "Ctrl+L\t\t\tPlan de ejecución\n" +
            "Alt+Pausa\t\tCancelar la ejecución\n\n" +
            "Ctrl+N / Ctrl+O / Ctrl+S\tNueva consulta / Abrir / Guardar\n" +
            "Ctrl+Mayús+S\t\tGuardar todas las consultas con cambios\n" +
            "Ctrl+H\t\t\tHistorial de consultas\n" +
            "Ctrl+Mayús+B\t\tBuscar en la base de datos\n" +
            "Ctrl+W\t\t\tCerrar la pestaña\n" +
            "Ctrl+Tab / Ctrl+AvPág\tPestaña siguiente (con Mayús / RePág, anterior)\n" +
            "Ctrl+→ / Ctrl+←\t\tPestaña siguiente / anterior (fuera del editor)\n\n" +
            "Ctrl+Z / Ctrl+Y\t\tDeshacer / Rehacer\n" +
            "Ctrl+F / Ctrl+Mayús+H\tBuscar / Reemplazar\n" +
            "Ctrl+Mayús+F\t\tFormatear SQL\n" +
            "Ctrl+Espacio\t\tAutocompletar\n" +
            "Tab\t\t\tExpandir un fragmento (sel, upd, ij...)\n\n" +
            "Ctrl+Mayús+L\t\tFiltrar los resultados\n" +
            "Ctrl+T\t\t\tResultados como texto o cuadrículas\n" +
            "Ctrl+B\t\t\tMostrar u ocultar el explorador\n" +
            "Alt o F10\t\t\tMostrar el menú si está oculto\n" +
            "F2 o doble clic\tCambiar el nombre de la pestaña (si no tiene archivo)\n" +
            "Alt+← / →\t\tPaneles: la pestaña actual a la izquierda o a la derecha, el resto al otro lado\n" +
            "Alt+↑ / ↓\t\tPaneles: la pestaña actual arriba o abajo, el resto al otro lado\n" +
            "Alt+Intro\t\tUn solo panel\n" +
            "Ctrl+R\t\t\tMinimizar o restaurar el panel de resultados\n" +
            "Ctrl+Mayús+R\t\tMaximizar o restaurar el panel de resultados",
            "Atajos de teclado", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------- Conexión ----------

    /// <summary>
    /// Conectar desde el menú o la barra. Si la pestaña actual está sin conexión, conectar es conectarla a ella
    /// (no se abre además una consulta vacía).
    /// </summary>
    /// <param name="emptyTab">Abrir una consulta vacía al conectar; false si a continuación se va a abrir un archivo.</param>
    private async Task ConnectAsync(bool emptyTab = true)
    {
        var offline = Current is { IsOffline: true, IsRunning: false } tab ? tab : null;
        var target = await ConnectCoreAsync(emptyTab && offline == null);
        if (target == null || offline == null) return;
        if (offline.IsOffline) await offline.ChangeConnectionAsync(target.Value.Profile, target.Value.Database);
        SaveSessions();
        if (_tabs.FirstOrDefault(t => t.Tab == offline) is { } entry) Select(entry);
    }

    /// <summary>Muestra el diálogo de conexión y abre la elegida. Devuelve null si se canceló.</summary>
    private async Task<(ConnectionProfile Profile, string? Database)?> ConnectCoreAsync(bool emptyTab)
    {
        var dialog = new ConnectionDialog { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Profile == null) return null;

        // Si ya hay una conexión con el mismo nombre, se reutiliza su nodo.
        var profile = _databases.Keys.FirstOrDefault(p => p.Name == dialog.Profile.Name);
        if (profile == null)
        {
            profile = dialog.Profile;
            _databases[profile] = new();
            var root = MakeNode(profile.Name, new Node(NodeKind.Server, profile), expandable: true);
            root.ToolTip = profile.DefaultName;
            Explorer.Items.Add(root);
            await LoadChildrenAsync(root, (Node)root.Tag);
            root.IsExpanded = true;

            if (RestoreSession(profile, dialog.Profile.Database)) return (profile, dialog.Profile.Database);
        }
        else if (!profile.SameTarget(dialog.Profile))
        {
            // La conexión ya abierta se editó y ahora apunta a otro sitio (servidor, puerto, usuario, túnel...):
            // todo lo abierto con ella pasa al nuevo destino.
            if (_tabs.Any(t => t.Tab.Profile == profile && t.Tab.IsRunning))
            {
                MessageBox.Show(this,
                    $"La conexión \"{profile.Name}\" ha cambiado de servidor, puerto o usuario, pero tiene una consulta en curso.\n\n" +
                    "Espera a que termine (o cancélala) y vuelve a conectar para aplicar el cambio.",
                    App.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            SshTunnels.Close(profile);   // antes de copiar: el túnel abierto es el del destino anterior
            profile.CopyFrom(dialog.Profile);
            SchemaCache.Invalidate(profile);
            foreach (var entry in _tabs.Where(t => t.Tab.Profile == profile))
            {
                entry.Tab.ResetConnection();
                StyleHeader(entry);
            }
            var root = Explorer.Items.Cast<TreeViewItem>().FirstOrDefault(i => (i.Tag as Node)?.Profile == profile);
            if (root != null)
            {
                root.Header = ServerHeader(profile);
                root.ToolTip = profile.DefaultName;
                await RefreshAsync(root, (Node)root.Tag);
            }
        }
        else
        {
            profile.Password = dialog.Profile.Password;
            // Si se marcó o desmarcó como producción, se refleja en lo ya abierto.
            if (profile.IsProduction != dialog.Profile.IsProduction)
            {
                profile.IsProduction = dialog.Profile.IsProduction;
                var root = Explorer.Items.Cast<TreeViewItem>().FirstOrDefault(i => (i.Tag as Node)?.Profile == profile);
                if (root != null) root.Header = ServerHeader(profile);
                foreach (var entry in _tabs) StyleHeader(entry);
            }
        }

        if (emptyTab) AddTab(profile, dialog.Profile.Database);
        return (profile, dialog.Profile.Database);
    }

    /// <summary>Encabezado del nodo de una conexión; las de producción, en rojo y rotuladas.</summary>
    private static StackPanel ServerHeader(ConnectionProfile profile)
    {
        if (!profile.IsProduction)
            return ExplorerIcons.Header(ExplorerIcon.Server, profile.Name);

        var header = ExplorerIcons.Header(ExplorerIcon.Server, $"{profile.Name}  ·  PRODUCCIÓN");
        var text = (TextBlock)header.Children[1];
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.ProdText");
        text.FontWeight = FontWeights.SemiBold;
        return header;
    }

    /// <summary>La conexión del nodo seleccionado en el explorador; si no hay, la de la pestaña actual.</summary>
    private ConnectionProfile? SelectedProfile()
    {
        for (var item = Explorer.SelectedItem as TreeViewItem; item != null; item = item.Parent as TreeViewItem)
            if (item.Tag is Node node) return node.Profile;
        return Current?.Profile;
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile() is { } profile)
            Disconnect(profile);
    }

    /// <summary>Base seleccionada en el explorador (ella o cualquier objeto suyo) o, si no hay, la de la pestaña actual.</summary>
    private (ConnectionProfile Profile, string Database)? SelectedDatabase()
    {
        for (var item = Explorer.SelectedItem as TreeViewItem; item != null; item = item.Parent as TreeViewItem)
            if (item.Tag is Node { Database: { } database } node) return (node.Profile, database);
        return Current is { CurrentDatabase: { Length: > 0 } current } tab ? (tab.Profile, current) : null;
    }

    private void Diagram_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDatabase() is not { } target)
        {
            MessageBox.Show(this, "Selecciona una base de datos en el explorador (o abre una pestaña conectada a ella).",
                "Diagrama de la base de datos", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new DiagramWindow(target.Profile, target.Database, Icon).Show();
    }

    // ---------- Buscar en la base de datos ----------

    private void SearchDatabase_Click(object sender, RoutedEventArgs e) => SearchDatabase();

    /// <summary>Busca en la base seleccionada en el explorador (o en la de la pestaña actual).</summary>
    private void SearchDatabase()
    {
        if (SelectedDatabase() is not { } target)
        {
            MessageBox.Show(this, "Selecciona una base de datos en el explorador (o abre una pestaña conectada a ella).",
                "Buscar en la base de datos", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SearchDatabase(target.Profile, target.Database);
    }

    private void SearchDatabase(ConnectionProfile profile, string database) =>
        new SearchDatabaseWindow(this, profile, database, (hit, text) => OpenSearchHitAsync(profile, database, hit, text)).Show();

    /// <summary>Abre el script del objeto encontrado en una pestaña nueva y señala en él el texto buscado.</summary>
    private async Task OpenSearchHitAsync(ConnectionProfile profile, string database, SearchHit hit, string text)
    {
        if (!_databases.ContainsKey(profile))
        {
            MessageBox.Show(this, $"La conexión \"{profile.Name}\" ya no está abierta.", App.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var kind = hit.Kind switch
        {
            SchemaObject.View => NodeKind.View,
            SchemaObject.Procedure => NodeKind.Procedure,
            SchemaObject.Function => NodeKind.Function,
            SchemaObject.Trigger => NodeKind.Trigger,
            _ => NodeKind.Table,
        };
        int before = _tabs.Count;
        _activeGroup = _main.ActiveGroup is { } last && _main.Groups.Contains(last) ? last : _main.Groups[0];
        await ScriptCreateAsync(new Node(kind, profile, database, hit.Name, hit.Table));
        if (_tabs.Count == before) return;   // no se pudo generar el script: ya se mostró el error

        var tab = _tabs[^1].Tab;
        // Se deja a la vista lo encontrado (en una coincidencia de columna, la columna), con el cursor al final.
        if (!(hit.Where == SearchHit.InColumn && tab.ShowFirst(hit.Detail.Split(' ')[0]) > 0)) tab.ShowFirst(text);
        FocusFromOtherWindow(tab);
    }

    /// <summary>
    /// Trae la ventana principal al frente con el teclado en el editor de la pestaña, cuando la acción vino de
    /// otra ventana (búsqueda, historial). Se hace al terminar el clic: si no, la ventana de origen recupera el
    /// foco al soltar el botón y los atajos del editor (Ctrl+Z...) no llegarían a ninguna parte.
    /// </summary>
    private void FocusFromOtherWindow(QueryTab tab) => Dispatcher.BeginInvoke(() =>
    {
        Activate();
        tab.FocusEditor();
    }, DispatcherPriority.Input);

    // ---------- Historial de consultas ----------

    private HistoryWindow? _historyWindow;

    private void History_Click(object sender, RoutedEventArgs e) => ShowHistory();

    /// <summary>Ventana del historial, única: si ya está abierta se trae al frente con los datos al día.</summary>
    private void ShowHistory()
    {
        if (_historyWindow != null)
        {
            _historyWindow.Reload();
            _historyWindow.Activate();
            return;
        }
        _historyWindow = new HistoryWindow(this, OpenFromHistory);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow.Show();
    }

    private void HistoryEnabled_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.HistoryEnabled = HistoryEnabledItem.IsChecked;
        try { AppSettings.Current.Save(); } catch { }
    }

    /// <summary>Marca en el menú el tiempo de conservación elegido.</summary>
    private void UpdateHistoryMenu()
    {
        foreach (var item in new[] { HistorySessionItem, History30Item, History90Item, HistoryForeverItem })
            item.IsChecked = (string)item.Tag == AppSettings.Current.HistoryRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void HistoryRetention_Click(object sender, RoutedEventArgs e)
    {
        int days = int.Parse((string)((MenuItem)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        int previous = AppSettings.Current.HistoryRetentionDays;
        int stored = QueryHistory.Load().Count;
        AppSettings.Current.HistoryRetentionDays = days;
        int kept = QueryHistory.Load().Count;
        // Acortar el plazo borra lo que queda fuera: se avisa antes, porque no se puede deshacer.
        if (kept < stored)
        {
            var answer = MessageBox.Show(this,
                $"Con \"{((string)((MenuItem)sender).Header).Replace("_", "")}\" se borrarán {stored - kept:N0} consultas antiguas del historial. No se puede deshacer.\n\n¿Continuar?",
                "Historial de consultas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                AppSettings.Current.HistoryRetentionDays = previous;
                UpdateHistoryMenu();
                return;
            }
        }
        try { AppSettings.Current.Save(); } catch { }
        QueryHistory.ApplyRetention(sessionBoundary: false);
        UpdateHistoryMenu();
        _historyWindow?.Reload();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        int count = QueryHistory.Load().Count;
        if (count == 0)
        {
            MessageBox.Show(this, "El historial ya está vacío.", "Historial de consultas", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var answer = MessageBox.Show(this, $"¿Borrar las {count:N0} consultas del historial? No se puede deshacer.",
            "Historial de consultas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        QueryHistory.Clear();
        _historyWindow?.Reload();
    }

    /// <summary>
    /// Abre una consulta del historial en una pestaña nueva: en su conexión si sigue abierta; si no, en la de
    /// la pestaña actual; y si no hay ninguna, sin conexión (se pedirá al ejecutar).
    /// </summary>
    private void OpenFromHistory(HistoryEntry entry)
    {
        var current = Current is { IsOffline: false } connected ? connected : null;
        var own = _databases.Keys.FirstOrDefault(p => p.Name == entry.Connection);
        var profile = own ?? current?.Profile ?? _databases.Keys.FirstOrDefault() ?? ConnectionProfile.Offline;
        string? database = own != null ? entry.Database : profile == current?.Profile ? current.CurrentDatabase : null;

        _activeGroup = _main.ActiveGroup is { } last && _main.Groups.Contains(last) ? last : _main.Groups[0];
        var tab = AddTab(profile, database);
        tab.SetText(entry.Sql);
        FocusFromOtherWindow(tab);
    }

    private void ProcessMonitor_Click(object sender, RoutedEventArgs e)
    {
        var profile = SelectedProfile();
        if (profile is not { Kind: DbKind.MySql })
        {
            MessageBox.Show(this, "Selecciona una conexión MySQL en el explorador (o abre una pestaña de ella).",
                "Monitor de procesos", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new ProcessMonitorWindow(this, profile).Show();
    }

    private void Disconnect(ConnectionProfile profile) => DisconnectAsync(profile).Watch("Desconectar");

    /// <summary>
    /// Cierra la conexión y la quita del explorador, sin cerrar los scripts: sus pestañas se quedan abiertas, sin
    /// conexión, con su texto y sus cambios (como en SSMS). Se puede seguir editando y guardando; al ejecutar se
    /// pedirá de nuevo la conexión. La sesión de la conexión se conserva para la próxima vez.
    /// </summary>
    private async Task DisconnectAsync(ConnectionProfile profile)
    {
        if (!_databases.ContainsKey(profile)) return;

        var entries = _tabs.Where(t => t.Tab.Profile == profile).ToList();
        if (entries.Any(t => t.Tab.IsRunning))
        {
            MessageBox.Show(this,
                $"La conexión \"{profile.Name}\" tiene una consulta en curso.\n\nEspera a que termine (o cancélala) antes de desconectar.",
                App.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Como al salir: la sesión se guarda con lo que hay abierto ahora; lo que sigue no la vacía.
        SaveSessions();
        _suspendSessionSave = true;
        try
        {
            foreach (var entry in entries)
            {
                // Una consulta nueva vacía no aporta nada sin conexión: se cierra (no hay nada que preguntar).
                if (entry.Tab.FilePath == null && !entry.Tab.HasText) CloseTab(entry);
                else await entry.Tab.ChangeConnectionAsync(ConnectionProfile.Offline, null);
            }
        }
        finally
        {
            _suspendSessionSave = false;
        }

        var root = Explorer.Items.Cast<TreeViewItem>().FirstOrDefault(i => (i.Tag as Node)?.Profile == profile);
        if (root != null) Explorer.Items.Remove(root);
        _databases.Remove(profile);
        SshTunnels.Close(profile);
        RefreshTabs();   // sin conexión ya no hay grupos de sesión
    }

    // ---------- Sesiones ----------

    /// <summary>
    /// Reabre las pestañas que esta conexión tenía la última vez: sus archivos y, si al salir había cambios sin
    /// guardar (o consultas que nunca se guardaron), su texto tal como estaba, todavía pendiente de guardar.
    /// </summary>
    /// <param name="key">Sesión a restaurar; por defecto, la de la conexión (su nombre).</param>
    private bool RestoreSession(ConnectionProfile profile, string? defaultDatabase, string? key = null)
    {
        bool restored = false;
        var toCollapse = new HashSet<SessionGroup>();
        var startContext = _activeContext;
        _suspendSessionSave = true;
        try
        {
            foreach (var saved in SessionStore.Load(key ?? profile.Name))
            {
                bool hasFile = saved.Path.Length > 0;
                // Sin cambios pendientes, la pestaña es su archivo: si ya no existe, no hay nada que reabrir.
                if (saved.Text == null && (!hasFile || !File.Exists(saved.Path))) continue;
                // Ya está abierto (p. ej. se abrió sin conexión y ahora se conecta): no se abre otra vez.
                // Las pestañas que lo tenían sin conexión pasan a esta.
                var open = hasFile
                    ? _tabs.Where(t => string.Equals(t.Tab.FilePath, saved.Path, StringComparison.OrdinalIgnoreCase)).ToList()
                    : new List<TabEntry>();
                if (open.Count > 0)
                {
                    if (!profile.IsOffline)
                        foreach (var entry in open.Where(t => t.Tab.IsOffline))
                        {
                            // La pestaña queda ya en la sesión nueva antes de que termine de cerrarse la anterior.
                            entry.Tab.ChangeConnectionAsync(profile, saved.Database ?? defaultDatabase).Watch("Conectar la pestaña");
                            RestoreMembership(entry, saved.SessionGroup, toCollapse);
                        }
                    restored = true;
                    continue;
                }
                try
                {
                    // Cada archivo vuelve a su contexto, y en él al grupo de la vista dividida en el que estaba.
                    SwitchContext(ContextNamed(saved.Context));
                    if (saved.Group == 1 && _main.Groups.Count == 1)
                    {
                        CreateGroup(_main);
                        LayoutGroups(_main);
                    }
                    _activeGroup = _main.Groups[Math.Clamp(saved.Group, 0, _main.Groups.Count - 1)];
                    var tab = AddTab(profile, saved.Database ?? defaultDatabase);
                    try
                    {
                        if (saved.Text != null) tab.RestoreUnsaved(hasFile ? saved.Path : null, saved.Text);
                        else tab.LoadFile(saved.Path);
                        if (!hasFile && saved.Title != null) tab.Rename(saved.Title);
                    }
                    catch
                    {
                        // Un archivo ilegible no impide restaurar el resto, y no deja una pestaña vacía de recuerdo.
                        CloseTab(_tabs[^1]);
                        continue;
                    }
                    var added = _tabs[^1];
                    added.Pinned = saved.Pinned;
                    RestoreMembership(added, saved.SessionGroup, toCollapse);
                    // El reparto entre editor y resultados, y el panel minimizado o maximizado, como estaban.
                    if (saved.EditorShare is { } share) tab.ApplyEditorShare(share);
                    if (Enum.TryParse<QueryTab.ResultsPaneState>(saved.ResultsPane, out var pane)) tab.SetResultsPane(pane);
                    restored = true;
                }
                catch
                {
                    // Cualquier otro fallo con este archivo: se sigue con los demás.
                }
            }
        }
        finally
        {
            SwitchContext(startContext);   // restaurar no cambia el contexto en que se estaba
            _suspendSessionSave = false;
        }

        if (restored)
        {
            // Plegar al final: mientras se abrían las pestañas, cada una pasaba a ser la visible.
            foreach (var group in toCollapse) group.Collapsed = true;
            _activeGroup = _main.Groups[0];
            RemoveEmptyGroups();
            RefreshTabs();
            ActiveEntry?.Tab.FocusEditor();
        }
        return restored;
    }

    /// <summary>
    /// Guarda, por cada conexión abierta, las pestañas que tiene. Mientras se trabaja, solo sus archivos.
    /// Al salir (<paramref name="includeUnsaved"/>), también el texto con cambios sin guardar y las consultas que
    /// nunca se guardaron, y las pestañas sin conexión: salir no obliga a guardar y no se pierde nada.
    /// </summary>
    private void SaveSessions(bool includeUnsaved = false)
    {
        if (_suspendSessionSave) return;
        List<SessionTab> TabsOf(ConnectionProfile profile) => AllGroups.SelectMany(VisualOrder)
            .Where(t => t.Tab.Profile == profile && (t.Tab.FilePath != null || (includeUnsaved && t.Tab.HasText)))
            .DistinctBy(t => t.Tab.Script)   // las vistas duplicadas no se restauran: una pestaña por script
            .Select(t => new SessionTab
            {
                Path = t.Tab.FilePath ?? "",
                Text = includeUnsaved && t.Tab.IsDirty && t.Tab.HasText ? t.Tab.SqlEditor.Text : null,
                Pinned = t.Pinned,
                Database = t.Tab.CurrentDatabase,
                ResultsPane = t.Tab.ResultsPane.ToString(),
                EditorShare = Math.Round(t.Tab.EditorShare, 3),
                Title = t.Tab.FilePath == null ? t.Tab.Title : null,
                // Las pestañas de ventanas flotantes vuelven al primer grupo de la principal al restaurar.
                Group = Math.Max(0, (t.Group.Area.Context?.Main ?? _main).Groups.IndexOf(t.Group)),
                Context = t.Group.Area.Context is { IsDefault: false } context ? context.Name : null,
                SessionGroup = t.Tab.Group is { } shared
                    ? new SavedSessionGroup { Id = shared.Id, Name = shared.Name, Color = shared.Color, Collapsed = shared.Collapsed }
                    : null,
            })
            .ToList();

        ContextStore.Save(CollectContexts());
        var sessions = _databases.Keys.ToDictionary(profile => profile.Name, TabsOf);
        if (includeUnsaved) sessions[SessionStore.OfflineKey] = TabsOf(ConnectionProfile.Offline);
        SessionStore.Save(sessions);
    }

    /// <summary>
    /// Al arrancar: las pestañas que estaban sin conexión al salir. La sesión se vacía en cuanto se restauran
    /// (desde aquí en adelante viven en sus pestañas), para no volver a abrirlas por duplicado.
    /// </summary>
    private void RestoreOfflineSession()
    {
        RestoreSession(ConnectionProfile.Offline, null, SessionStore.OfflineKey);
        SessionStore.Save(new Dictionary<string, List<SessionTab>> { [SessionStore.OfflineKey] = new() });
    }

    // ---------- Pestañas ----------

    private void NewQueryFromCurrent()
    {
        // Una pestaña sin conexión no sirve de referencia para la nueva.
        var current = Current is { IsOffline: false } connected ? connected : null;
        if (current != null)
            AddTab(current.Profile, current.CurrentDatabase);
        else if (_databases.Count > 0)
            AddTab(_databases.Keys.First(), null);
        else if (Current != null)
            ConnectCoreAsync(emptyTab: true).Watch("Conectar");   // consulta nueva, sin tocar la pestaña sin conexión
        else
            ConnectAsync().Watch("Conectar");
    }

    private static Button HeaderButton(string content, string toolTip) => new()
    {
        Content = content,
        FontSize = 9,
        Padding = new Thickness(3, 0, 3, 1),
        Margin = new Thickness(6, 0, 0, 0),
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Focusable = false,
        VerticalAlignment = VerticalAlignment.Center,
        ToolTip = toolTip,
    };

    /// <param name="script">Script ya abierto del que la pestaña será otra vista; null para una consulta nueva.</param>
    private QueryTab AddTab(ConnectionProfile profile, string? database, ScriptFile? script = null)
    {
        var tab = script != null ? new QueryTab(profile, database, script)
            : new QueryTab(profile, database, $"Consulta{++_queryCounter}.sql");
        tab.StateChanged += Tab_StateChanged;

        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var pin = HeaderButton("📌", "Anclar pestaña");
        // La chincheta en color (la misma del menú): viva en las pestañas ancladas, atenuada en las demás.
        pin.Content = new Viewbox { Width = 13, Height = 13, Child = ExplorerIcons.Create(ExplorerIcon.Pin) };
        var close = HeaderButton("✕", "Cerrar (Ctrl+W)");
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(title);
        panel.Children.Add(pin);
        panel.Children.Add(close);

        var mark = new Border { Height = 3, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-9, 0, -4, -4), Visibility = Visibility.Collapsed };
        var content = new Grid();
        content.Children.Add(panel);
        content.Children.Add(mark);

        var header = new Border
        {
            Child = content,
            Padding = new Thickness(9, 3, 4, 4),
            Margin = new Thickness(0, 0, 1, 0),
            BorderThickness = new Thickness(0, 2, 0, 0),
            AllowDrop = true,
        };
        var entry = new TabEntry { Tab = tab, Header = header, Title = title, PinButton = pin, GroupMark = mark, Group = _activeGroup };

        pin.Click += (_, _) => TogglePin(entry);
        close.Click += (_, _) => CloseTab(entry);

        header.MouseLeftButtonDown += (_, e) => e.Handled |= HeaderPressed(entry, e.ClickCount, e.GetPosition(this));
        header.MouseLeftButtonUp += (_, _) => _dragCandidate = null;
        header.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle) return;
            e.Handled = true;
            CloseTab(entry);
        };
        header.MouseMove += (_, e) =>
        {
            if (_dragCandidate != entry || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(this) - _dragStart;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragCandidate = null;
            header.Opacity = 0.5;
            try
            {
                DragDrop.DoDragDrop(header, new DataObject(typeof(TabEntry), entry), DragDropEffects.Move);
            }
            finally
            {
                header.Opacity = 1;
            }
        };
        // La pestaña arrastrada se recoloca en vivo: al pasar de la mitad de otra, intercambian sitio.
        header.DragOver += (_, e) =>
        {
            e.Handled = true;
            bool pastMiddle = e.GetPosition(header).X > header.ActualWidth / 2;
            e.Effects = e.Data.GetData(typeof(GroupDrag)) is GroupDrag drag ? DragGroupOver(drag, entry, pastMiddle)
                : e.Data.GetData(typeof(TabEntry)) is TabEntry source ? DragTabOver(source, entry, pastMiddle)
                : DragDropEffects.None;
        };
        header.Drop += (_, e) => e.Handled = true;

        var menu = new ContextMenu();
        void AddMenu(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        // Cierra varias pestañas de este grupo; se detiene si en alguna se cancela el "¿guardar los cambios?".
        // Las ancladas nunca se cierran en bloque: para eso se anclan.
        void CloseMany(Func<TabEntry, bool> which)
        {
            foreach (var other in VisualOrder(entry.Group).Where(t => !t.Pinned && which(t)).ToList())
                if (!CloseTab(other)) break;
        }
        // Pestañas a la derecha de esta, en el orden en que se ven.
        List<TabEntry> ToTheRight() => VisualOrder(entry.Group).SkipWhile(t => t != entry).Skip(1).ToList();
        // Sin cambios pendientes: cerrarla no pierde nada.
        static bool Unmodified(TabEntry t) => !(t.Tab.IsDirty && t.Tab.HasText);
        // Su archivo ya no existe en disco (se borró o se movió desde fuera).
        static bool FileDeleted(TabEntry t) => t.Tab.FilePath is { Length: > 0 } path && !File.Exists(path);

        AddMenu("Anclar o desanclar", () => TogglePin(entry));
        var pinItem = (MenuItem)menu.Items[^1];
        AddMenu("Cambiar nombre...", () => RenameTab(entry));
        var renameItem = (MenuItem)menu.Items[^1];
        renameItem.InputGestureText = "F2";
        var sessionItem = new MenuItem { Header = "Grupo de sesión" };
        menu.Items.Add(sessionItem);
        var contextItem = new MenuItem { Header = "Mover a un contexto" };
        menu.Items.Add(contextItem);
        AddMenu("Cerrar", () => CloseTab(entry));
        ((MenuItem)menu.Items[^1]).InputGestureText = "Ctrl+W";
        AddMenu("Cerrar las demás (excepto ancladas)", () => CloseMany(t => t != entry));
        var closeOthers = (MenuItem)menu.Items[^1];
        AddMenu("Cerrar todas (excepto ancladas)", () => CloseMany(_ => true));
        var closeAll = (MenuItem)menu.Items[^1];
        AddMenu("Cerrar las de la derecha", () => { var right = ToTheRight(); CloseMany(right.Contains); });
        var closeRight = (MenuItem)menu.Items[^1];
        AddMenu("Cerrar las que no tienen cambios", () => CloseMany(Unmodified));
        var closeUnmodified = (MenuItem)menu.Items[^1];
        AddMenu("Cerrar las de la derecha que no tienen cambios", () => { var right = ToTheRight(); CloseMany(t => right.Contains(t) && Unmodified(t)); });
        var closeUnmodifiedRight = (MenuItem)menu.Items[^1];
        AddMenu("Cerrar las de archivos borrados", () => CloseMany(FileDeleted));
        var closeDeleted = (MenuItem)menu.Items[^1];
        closeDeleted.ToolTip = "Pestañas cuyo archivo ya no existe en disco";
        menu.Items.Add(new Separator());
        AddMenu("Paneles: izquierda / derecha", () => { Select(entry); Split(sideBySide: true); });
        var splitSideItem = (MenuItem)menu.Items[^1];
        splitSideItem.InputGestureText = "Alt+← / Alt+→";
        AddMenu("Paneles: arriba / abajo", () => { Select(entry); Split(sideBySide: false); });
        var splitStackItem = (MenuItem)menu.Items[^1];
        splitStackItem.InputGestureText = "Alt+↑ / Alt+↓";
        AddMenu("Duplicar vista a la derecha", () => DuplicateView(entry, sideBySide: true));
        ((MenuItem)menu.Items[^1]).ToolTip = "Abre el mismo script en otra pestaña al lado: lo que se escribe en una aparece en la otra";
        AddMenu("Duplicar vista abajo", () => DuplicateView(entry, sideBySide: false));
        ((MenuItem)menu.Items[^1]).ToolTip = "Abre el mismo script en otra pestaña debajo: lo que se escribe en una aparece en la otra";
        AddMenu("Duplicar vista en una ventana nueva", () => DuplicateViewToWindow(entry));
        ((MenuItem)menu.Items[^1]).ToolTip = "Abre el mismo script en otra ventana (para otro monitor): lo que se escribe en una aparece en la otra";
        AddMenu("Mover al otro panel", () => { Select(entry); MoveActiveToOtherGroup(); });
        AddMenu("Un solo panel", () => { Select(entry); Unsplit(); });
        menu.Items.Add(new Separator());
        var windowItem = new MenuItem { Header = "Mover a una ventana" };
        menu.Items.Add(windowItem);
        // Las opciones de paneles de grupo solo tienen sentido con dos paneles.
        var otherGroupItem = menu.Items.OfType<MenuItem>().First(i => i.Header as string == "Mover al otro panel");
        var unsplitItem = menu.Items.OfType<MenuItem>().First(i => i.Header as string == "Un solo panel");
        menu.Opened += (_, _) =>
        {
            pinItem.IsEnabled = entry.Tab.Group == null;
            FillSessionMenu(sessionItem, entry);
            FillContextsMenu(contextItem, entry.Group.Area.Context, target => MoveToContext(entry, target));
            FillWindowsMenu(windowItem, entry.Group.Area, area => MoveToArea(entry, area));
            renameItem.IsEnabled = entry.Tab.CanRename;
            renameItem.ToolTip = entry.Tab.CanRename ? null : "Esta pestaña se llama como su archivo; para cambiarlo, usa Guardar como";
            bool split = entry.Group.Area.Groups.Count > 1;
            otherGroupItem.Visibility = unsplitItem.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            splitSideItem.IsEnabled = CanSplit(entry.Group.Area, sideBySide: true);
            splitStackItem.IsEnabled = CanSplit(entry.Group.Area, sideBySide: false);

            // Cada "cerrar varias" solo está disponible si hay alguna pestaña a la que afecte.
            var closable = VisualOrder(entry.Group).Where(t => !t.Pinned).ToList();
            var right = ToTheRight();
            closeOthers.IsEnabled = closable.Any(t => t != entry);
            closeAll.IsEnabled = closable.Count > 0;
            closeRight.IsEnabled = closable.Any(right.Contains);
            closeUnmodified.IsEnabled = closable.Any(Unmodified);
            closeUnmodifiedRight.IsEnabled = closable.Any(t => right.Contains(t) && Unmodified(t));
            closeDeleted.IsEnabled = closable.Any(FileDeleted);
        };
        MenuIcons.Apply(menu);
        header.ContextMenu = menu;

        tab.Visibility = Visibility.Collapsed;
        entry.Group.Host.Children.Add(tab);
        _tabs.Add(entry);
        UpdateHeader(entry);
        RebuildStrips();
        Select(entry);
        return tab;
    }

    /// <summary>
    /// Se pulsó el encabezado de una pestaña: la selecciona y puede empezar un arrastre. Con doble clic la renombra (como F2)
    /// y no hay arrastre. Devuelve true si el doble clic ya está atendido.
    /// </summary>
    private bool HeaderPressed(TabEntry entry, int clickCount, Point position)
    {
        Select(entry);
        if (clickCount == 2)
        {
            _dragCandidate = null;
            RenameTab(entry);
            return true;
        }
        _dragCandidate = entry;
        _dragStart = position;
        return false;
    }

    private void RebuildStrips(bool animate = false)
    {
        // Posición de cada encabezado (dentro de su ventana) antes del cambio, para deslizarlo hasta la nueva.
        var before = new Dictionary<TabEntry, (Window Window, Point Position)>();
        if (animate)
        {
            foreach (var entry in _tabs.Where(t => t.Header.IsVisible))
                if (GetWindow(entry.Header) is { } window)
                    before[entry] = (window, entry.Header.TranslatePoint(new Point(), window));
        }

        NormalizeOrder();
        foreach (var group in AllGroups)
        {
            group.PinnedStrip.Children.Clear();
            group.NormalStrip.Children.Clear();
        }
        var labelled = new HashSet<(TabGroup, SessionGroup)>();
        foreach (var entry in _tabs)
        {
            entry.Header.RenderTransform = null;
            // Si venía de un grupo ya eliminado, sigue colgando de su franja antigua.
            (entry.Header.Parent as Panel)?.Children.Remove(entry.Header);
            var strip = entry.Pinned ? entry.Group.PinnedStrip : entry.Group.NormalStrip;
            if (entry.Tab.Group is { } shared && labelled.Add((entry.Group, shared)))
                strip.Children.Add(CreateGroupLabel(shared, entry.Group));
            entry.Header.Visibility = IsHidden(entry) ? Visibility.Collapsed : Visibility.Visible;
            strip.Children.Add(entry.Header);
        }
        foreach (var group in AllGroups)
            group.PinnedRow.Visibility = group.PinnedStrip.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (before.Count == 0) return;
        UpdateLayout();
        foreach (var area in _areas) area.Window?.UpdateLayout();
        var duration = TimeSpan.FromMilliseconds(180);
        foreach (var (entry, (oldWindow, oldPosition)) in before)
        {
            // Si cambió de ventana no hay trayecto que animar.
            if (GetWindow(entry.Header) != oldWindow) continue;
            var delta = oldPosition - entry.Header.TranslatePoint(new Point(), oldWindow);
            if (Math.Abs(delta.X) < 0.5 && Math.Abs(delta.Y) < 0.5) continue;

            var transform = new TranslateTransform(delta.X, delta.Y);
            entry.Header.RenderTransform = transform;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
            transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
        }
    }

    private void TogglePin(TabEntry entry)
    {
        if (entry.Tab.Group != null) return;   // las pestañas agrupadas no se anclan
        entry.Pinned = !entry.Pinned;
        // Al cambiar de grupo pasa al final de su nueva franja.
        _tabs.Remove(entry);
        _tabs.Add(entry);
        StyleHeader(entry);
        RebuildStrips(animate: true);
        CloseAllMenuItem.IsEnabled = _tabs.Any(t => !t.Pinned);
        SaveSessions();
    }

    private void Select(TabEntry entry)
    {
        // Ir a una pestaña de otro contexto lleva a ese contexto.
        if (entry.Group.Area.Context is { } context && context != _activeContext) SwitchContext(context);
        // Ir a una pestaña de un grupo plegado lo despliega.
        if (entry.Tab.Group is { Collapsed: true } shared)
        {
            shared.Collapsed = false;
            RebuildStrips();
        }
        entry.Group.Selected = entry;
        entry.Group.Area.ActiveGroup = entry.Group;
        _activeGroup = entry.Group;
        ApplySelection();
        Dispatcher.BeginInvoke(entry.Tab.FocusEditor, DispatcherPriority.Input);
    }

    /// <summary>Muestra la pestaña seleccionada de cada grupo y actualiza estilos, barra de estado y título.</summary>
    private void ApplySelection()
    {
        foreach (var entry in _tabs)
        {
            entry.Tab.Visibility = entry.Group.Selected == entry ? Visibility.Visible : Visibility.Collapsed;
            StyleHeader(entry);
        }
        UpdateChrome();
    }

    private void RefreshTabs(bool animate = false)
    {
        NormalizeOrder();
        EnsureSelectionVisible();
        RebuildStrips(animate);
        ApplySelection();
    }

    private void SelectRelative(int step)
    {
        var order = VisualOrder(_activeGroup).Where(t => !IsHidden(t)).ToList();
        if (order.Count < 2 || ActiveEntry == null) return;
        int index = (order.IndexOf(ActiveEntry) + step + order.Count) % order.Count;
        Select(order[index]);
    }

    // ---------- Vista dividida ----------

    /// <summary>Crea un grupo de pestañas y lo añade a la zona.</summary>
    private TabGroup CreateGroup(GroupArea area)
    {
        var pinnedStrip = new WrapPanel();
        var normalStrip = new WrapPanel { MinHeight = 27 };
        var pinnedRow = new Border
        {
            Child = pinnedStrip,
            Visibility = Visibility.Collapsed,
            AllowDrop = true,
        };
        pinnedRow.SetResourceReference(Border.BackgroundProperty, "Brush.TabStripPinned");
        var normalRow = new Border
        {
            Child = normalStrip,
            BorderThickness = new Thickness(0, 0, 0, 1),
            AllowDrop = true,
        };
        normalRow.SetResourceReference(Border.BackgroundProperty, "Brush.TabStrip");
        normalRow.SetResourceReference(Border.BorderBrushProperty, "Brush.TabStripBorder");
        var host = new Grid();

        var root = new DockPanel();
        DockPanel.SetDock(pinnedRow, Dock.Top);
        DockPanel.SetDock(normalRow, Dock.Top);
        root.Children.Add(pinnedRow);
        root.Children.Add(normalRow);
        root.Children.Add(host);

        var group = new TabGroup { Root = root, PinnedRow = pinnedRow, PinnedStrip = pinnedStrip, NormalStrip = normalStrip, Host = host, Area = area };
        area.Groups.Add(group);

        // El grupo en el que se trabaja es el activo: recibe las pestañas nuevas y los atajos.
        root.PreviewMouseDown += (_, _) => Activate(group);
        root.GotKeyboardFocus += (_, _) => Activate(group);

        // Soltar una pestaña del otro grupo sobre el hueco libre de las franjas la trae al final de este.
        DragEventHandler dragOver = (sender, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(typeof(GroupDrag)) is GroupDrag drag)
            {
                // Los grupos no van en la franja de ancladas.
                e.Effects = sender == pinnedRow ? DragDropEffects.None : DragDropEffects.Move;
                if (e.Effects != DragDropEffects.None) MoveGroupToPane(drag, group);
                return;
            }
            if (e.Data.GetData(typeof(TabEntry)) is not TabEntry source)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            e.Effects = DragDropEffects.Move;
            if (source.Group == group) return;

            MoveToGroup(source, group);
            _tabs.Remove(source);
            _tabs.Add(source);
            RemoveEmptyGroups();
            RefreshTabs(animate: true);
            SaveSessions();
        };
        pinnedRow.DragOver += dragOver;
        normalRow.DragOver += dragOver;
        return group;
    }

    private void Activate(TabGroup group)
    {
        if (!AllGroups.Contains(group)) return;
        group.Area.ActiveGroup = group;
        if (_activeGroup == group) return;
        _activeGroup = group;
        ApplySelection();
    }

    /// <summary>Al pasar a una ventana, se activa el último grupo usado en ella.</summary>
    private void ActivateArea(GroupArea area)
    {
        if (_activeGroup.Area == area || area.Groups.Count == 0) return;
        Activate(area.ActiveGroup is { } last && area.Groups.Contains(last) ? last : area.Groups[0]);
    }

    /// <summary>Coloca los grupos de una zona: uno solo, o dos separados por un divisor arrastrable.</summary>
    private void LayoutGroups(GroupArea area)
    {
        var grid = area.Grid;
        var groups = area.Groups;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        foreach (var group in groups)
        {
            Grid.SetRow(group.Root, 0);
            Grid.SetColumn(group.Root, 0);
            grid.Children.Add(group.Root);
        }
        if (groups.Count < 2) return;

        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
        };
        splitter.SetResourceReference(BackgroundProperty, "Brush.Splitter");
        if (area.SideBySide)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 120 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 120 });
            splitter.Width = 5;
            splitter.ResizeDirection = GridResizeDirection.Columns;
            Grid.SetColumn(splitter, 1);
            Grid.SetColumn(groups[1].Root, 2);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition { MinHeight = 100 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { MinHeight = 100 });
            splitter.Height = 5;
            splitter.ResizeDirection = GridResizeDirection.Rows;
            Grid.SetRow(splitter, 1);
            Grid.SetRow(groups[1].Root, 2);
        }
        grid.Children.Add(splitter);
    }

    /// <summary>Cambia la pestaña de grupo (sin tocar su posición en la lista ni refrescar la pantalla).</summary>
    private void MoveToGroup(TabEntry entry, TabGroup target)
    {
        var source = entry.Group;
        if (source == target) return;

        source.Host.Children.Remove(entry.Tab);
        target.Host.Children.Add(entry.Tab);
        entry.Group = target;
        if (source.Selected == entry)
            source.Selected = VisualOrder(source).FirstOrDefault();
        target.Selected = entry;
        target.Area.ActiveGroup = target;
        _activeGroup = target;
    }

    /// <summary>
    /// Quita los grupos que se quedaron sin pestañas: deshace la división de su zona y cierra las ventanas
    /// flotantes vacías. La ventana principal siempre conserva un grupo, aunque esté vacío.
    /// </summary>
    private void RemoveEmptyGroups()
    {
        foreach (var area in _areas.ToList())
        {
            var empty = area.Groups.Where(g => !_tabs.Any(t => t.Group == g)).ToList();
            if (area.IsMain && empty.Count == area.Groups.Count && empty.Count > 0)
                empty.RemoveAt(0);
            if (empty.Count == 0) continue;

            foreach (var group in empty) area.Groups.Remove(group);
            if (area.Groups.Count == 0)
            {
                _areas.Remove(area);
                area.Window?.Close();
            }
            else
            {
                LayoutGroups(area);
            }
        }

        if (!AllGroups.Contains(_activeGroup))
            _activeGroup = _activeGroup.Area.Groups.FirstOrDefault() ?? _main.Groups[0];
    }

    /// <summary>
    /// ¿Tiene efecto dividir la zona en esa orientación? No, si ya está dividida así; sí, si no está dividida
    /// o lo está en la otra (entonces cambia la orientación).
    /// </summary>
    private static bool CanSplit(GroupArea area, bool sideBySide) => !(area.Groups.Count > 1 && area.SideBySide == sideBySide);

    /// <summary>
    /// Divide en dos grupos la zona de la pestaña actual (botones y menús), o cambia la orientación si ya está dividida.
    /// </summary>
    private void Split(bool sideBySide)
    {
        SplitCore(sideBySide);
        // Botones y menús de dividir dependen de cómo quedó la zona.
        UpdateFloatingWindows();
        UpdateGroupMenu();
    }

    /// <summary>
    /// Divide la zona llevando la pestaña actual al lado indicado y todas las demás al contrario (Alt + flecha).
    /// Si ya estaba dividida, se reordena igual: la actual sola a ese lado. Con una única pestaña, al otro lado
    /// se abre una consulta nueva para que no quede vacío.
    /// </summary>
    /// <param name="activeSecond">true: derecha o abajo; false: izquierda o arriba.</param>
    private void SplitToward(bool sideBySide, bool activeSecond)
    {
        var active = ActiveEntry;
        if (active == null) return;

        var area = active.Group.Area;
        area.SideBySide = sideBySide;
        if (area.IsMain && area == _main)
        {
            AppSettings.Current.SplitSideBySide = sideBySide;
            try { AppSettings.Current.Save(); } catch { }
        }
        if (area.Groups.Count < 2) CreateGroup(area);

        // El primer grupo es el de la izquierda (o arriba); el segundo, el de la derecha (o abajo).
        var target = area.Groups[activeSecond ? 1 : 0];
        var other = area.Groups[activeSecond ? 0 : 1];
        foreach (var entry in _tabs.Where(t => t.Group.Area == area && t != active && t.Group != other).ToList())
            MoveToGroup(entry, other);
        MoveToGroup(active, target);
        if (!_tabs.Any(t => t.Group == other))
        {
            _activeGroup = other;
            AddTab(active.Tab.Profile, active.Tab.CurrentDatabase);
        }

        LayoutGroups(area);
        RefreshTabs();
        SaveSessions();
        Select(active);   // el foco sigue en la pestaña que se movió
        UpdateFloatingWindows();
        UpdateGroupMenu();
    }

    /// <summary>
    /// Abre otra vista del mismo script en el otro grupo de su zona (dividiéndola si hace falta), para ver dos
    /// partes del script a la vez. Comparten texto, archivo y deshacer; cada una tiene su cursor, sus resultados
    /// y su conexión. La vista nueva es una pestaña más: se puede mover de grupo o a otra ventana.
    /// </summary>
    private void DuplicateView(TabEntry source, bool sideBySide)
    {
        Select(source);
        var area = source.Group.Area;
        area.SideBySide = sideBySide;
        if (area.IsMain && area == _main)
        {
            AppSettings.Current.SplitSideBySide = sideBySide;
            try { AppSettings.Current.Save(); } catch { }
        }
        if (area.Groups.Count < 2) CreateGroup(area);

        // La pestaña nueva nace en el grupo activo: el otro de la zona.
        _activeGroup = area.Groups.First(g => g != source.Group);
        var tab = AddTab(source.Tab.Profile, source.Tab.CurrentDatabase, source.Tab.Script);
        var copy = _tabs.First(t => t.Tab == tab);
        if (source.Tab.Group is { } shared) tab.JoinGroup(shared);
        tab.ShowSamePlaceAs(source.Tab);

        LayoutGroups(area);
        RefreshTabs();
        UpdateHeader(source);   // ahora lleva ":1" para distinguirse de la vista nueva
        SaveSessions();
        Select(copy);
        UpdateFloatingWindows();
        UpdateGroupMenu();
    }

    /// <summary>Abre otra vista del mismo script directamente en una ventana propia, sin dividir la zona actual.</summary>
    private void DuplicateViewToWindow(TabEntry source)
    {
        Select(source);
        _activeGroup = source.Group;
        var tab = AddTab(source.Tab.Profile, source.Tab.CurrentDatabase, source.Tab.Script);
        var copy = _tabs.First(t => t.Tab == tab);
        if (source.Tab.Group is { } shared) tab.JoinGroup(shared);
        tab.ShowSamePlaceAs(source.Tab);
        FloatTab(copy);
        // Al irse la copia, el grupo de origen vuelve a mostrar la pestaña original.
        source.Group.Selected = source;
        RefreshTabs();
        UpdateHeader(source);   // ahora lleva ":1" para distinguirse de la vista nueva
    }

    private void SplitCore(bool sideBySide)
    {
        var area = _activeGroup.Area;
        area.SideBySide = sideBySide;
        if (area.IsMain && area == _main)
        {
            AppSettings.Current.SplitSideBySide = sideBySide;
            try { AppSettings.Current.Save(); } catch { }
        }

        if (area.Groups.Count == 2)
        {
            LayoutGroups(area);
            return;
        }

        // Sin flechas no hay lado elegido: por defecto, la pestaña actual va a la derecha (en columnas)
        // o arriba (en filas), y las demás al lado contrario.
        SplitToward(sideBySide, activeSecond: sideBySide);
    }

    private void MoveActiveToOtherGroup()
    {
        var entry = ActiveEntry;
        if (entry == null || entry.Group.Area.Groups.Count < 2) return;
        MoveEntry(entry, entry.Group.Area.Groups.First(g => g != entry.Group));
    }

    /// <summary>Pasa la pestaña al final de otro grupo (de su ventana o de otra) y refresca todo.</summary>
    private void MoveEntry(TabEntry entry, TabGroup target)
    {
        MoveToGroup(entry, target);
        _tabs.Remove(entry);
        _tabs.Add(entry);
        RemoveEmptyGroups();
        RefreshTabs();
        SaveSessions();
        entry.Tab.FocusEditor();
    }

    /// <summary>Quita la división de la zona de la pestaña actual: sus pestañas pasan al primer grupo.</summary>
    private void Unsplit()
    {
        var area = _activeGroup.Area;
        if (area.Groups.Count < 2) return;

        var active = ActiveEntry;
        var first = area.Groups[0];
        var moved = _tabs.Where(t => t.Group.Area == area && t.Group != first).ToList();
        foreach (var entry in moved) MoveToGroup(entry, first);

        // Las vistas duplicadas del panel que se quita sobran: el script ya se ve en el panel que queda.
        var survivors = new Dictionary<TabEntry, TabEntry>();
        foreach (var copy in DuplicateViewsToClose(moved))
        {
            var original = _tabs.First(t => t != copy && t.Tab.Script == copy.Tab.Script);
            if (!ConfirmCloseCopy(copy)) continue;
            survivors[copy] = original;
            CloseTab(copy, ask: false);
        }
        if (active != null && survivors.TryGetValue(active, out var kept)) active = kept;   // la que se miraba era la copia

        if (active != null) first.Selected = active;
        RemoveEmptyGroups();
        RefreshTabs();
        SaveSessions();
        active?.Tab.FocusEditor();
    }

    /// <summary>
    /// De las pestañas que llegan al quitar un panel, las que son otra vista de un script que ya se ve en el panel
    /// que queda (o en una de las que llegan antes). Siempre sobrevive una vista de cada script.
    /// </summary>
    private List<TabEntry> DuplicateViewsToClose(List<TabEntry> moved)
    {
        var copies = new List<TabEntry>();
        foreach (var entry in moved)
        {
            bool otherStays = _tabs.Any(t => t != entry && t.Tab.Script == entry.Tab.Script && !copies.Contains(t)
                && (!moved.Contains(t) || moved.IndexOf(t) < moved.IndexOf(entry)));
            if (otherStays) copies.Add(entry);
        }
        return copies;
    }

    /// <summary>
    /// ¿Se cierra esta copia? Sin resultados, sí, sin preguntar; con ellos se pregunta, porque al cerrarla se pierden
    /// (el texto no: lo conserva la otra vista). Una copia que está ejecutando no se toca.
    /// </summary>
    private bool ConfirmCloseCopy(TabEntry copy)
    {
        var tab = copy.Tab;
        if (tab.IsRunning) return false;
        if (!tab.HasResults) return true;
        return _confirmCloseCopy($"La vista duplicada \"{NameOf(tab)}\" tiene resultados que se perderán al cerrarla (el texto no: lo conserva la otra vista).\n\n¿Cerrarla?");
    }

    // ---------- Ventanas flotantes ----------

    /// <summary>
    /// Saca la pestaña a una ventana propia (para otro monitor). La ventana tiene sus botones de minimizar,
    /// maximizar y cerrar, admite vista dividida y los mismos atajos; al cerrarla, sus pestañas vuelven a la principal.
    /// </summary>
    private void FloatTab(TabEntry entry) => MoveEntry(entry, NewFloatingPane());

    /// <summary>Devuelve la pestaña a la ventana principal.</summary>
    private void DockToMain(TabEntry entry) => MoveToArea(entry, entry.Group.Area.Context!.Main);

    private GroupArea CreateFloatingArea()
    {
        var grid = new Grid();
        var statusBar = new StatusBarView();   // la misma barra de estado que la ventana principal

        var window = new Window
        {
            Title = App.Name,
            Icon = Icon,
            Width = 1100,
            Height = 720,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
        };
        var area = new GroupArea { Grid = grid, Window = window, Status = statusBar, Name = FreeWindowName(), Context = _activeContext };

        // Barra propia con lo esencial: los botones actúan sobre la pestaña de esta ventana.
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 3, 4, 3) };
        void AddButton(ExplorerIcon icon, string text, string toolTip, Action action)
        {
            // Mismo icono y texto que la acción equivalente de la ventana principal.
            var button = new Button { Content = ExplorerIcons.Header(icon, text), ToolTip = toolTip, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0) };
            // El tema no atenúa los iconos de color de un botón deshabilitado.
            button.IsEnabledChanged += (_, _) => button.Opacity = button.IsEnabled ? 1 : 0.4;
            button.Click += (_, _) =>
            {
                ActivateArea(area);
                action();
                UpdateFloatingWindows();   // lo que hizo el botón puede cambiar qué botones tienen sentido
            };
            bar.Children.Add(button);
        }
        // Orden: ejecutar, cancelar y plan (el mismo que en la ventana principal).
        AddButton(ExplorerIcon.Execute, "Ejecutar", "Ejecutar (Ctrl+E o F5)", () => ExecuteCurrentAsync().Watch("Ejecutar la consulta"));
        area.ExecuteButton = (Button)bar.Children[^1];
        AddButton(ExplorerIcon.Cancel, "Cancelar", "Cancelar la ejecución (Alt+Pausa)", () => Current?.Cancel());
        area.CancelButton = (Button)bar.Children[^1];
        area.CancelButton.IsEnabled = false;
        AddButton(ExplorerIcon.Plan, "Plan", "Plan de ejecución (Ctrl+L)", () => ExplainCurrentAsync().Watch("Plan de ejecución"));
        area.PlanButton = (Button)bar.Children[^1];
        AddButton(ExplorerIcon.SplitSide, "Izquierda / derecha", "Mostrar esta ventana en dos paneles, en columnas: la pestaña actual va a la derecha (con Alt+← o Alt+→ eliges el lado)", () => Split(sideBySide: true));
        area.SplitSideButton = (Button)bar.Children[^1];
        AddButton(ExplorerIcon.SplitStack, "Arriba / abajo", "Mostrar esta ventana en dos paneles, en filas: la pestaña actual va arriba (con Alt+↑ o Alt+↓ eliges el lado)", () => Split(sideBySide: false));
        area.SplitStackButton = (Button)bar.Children[^1];
        AddButton(ExplorerIcon.Unsplit, "Un solo panel", "Volver a un solo panel de pestañas en esta ventana (Alt+Intro)", Unsplit);
        area.UnsplitButton = (Button)bar.Children[^1];
        area.UnsplitButton.IsEnabled = false;   // una ventana nueva empieza sin dividir
        AddButton(ExplorerIcon.DockBack, "Devolver a la principal", "Devuelve la pestaña actual a la ventana principal",
            () => { if (ActiveEntry is { } entry) DockToMain(entry); });

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(statusBar);
        root.Children.Add(grid);
        window.Content = root;

        window.PreviewKeyDown += Window_PreviewKeyDown;   // los mismos atajos que en la principal
        window.Activated += (_, _) => ActivateArea(area);
        window.Closing += (_, _) =>
        {
            // Cerrar la ventana (X) no cierra las pestañas: vuelven a la principal.
            if (!_areas.Remove(area)) return;   // ya se había vaciado y retirado
            var target = area.Context!.Main.Groups[0];
            foreach (var entry in _tabs.Where(t => t.Group.Area == area).ToList())
            {
                MoveToGroup(entry, target);
                _tabs.Remove(entry);
                _tabs.Add(entry);
            }
            area.Groups.Clear();
            if (_activeGroup.Area == area) _activeGroup = target;
            RefreshTabs();
            SaveSessions();
        };
        return area;
    }

    private void SplitSideBySide_Click(object sender, RoutedEventArgs e) => Split(sideBySide: true);
    private void SplitStacked_Click(object sender, RoutedEventArgs e) => Split(sideBySide: false);
    /// <summary>"Mover al otro grupo" y "Quitar la división" solo valen con la vista dividida.</summary>
    private void UpdateGroupMenu()
    {
        var area = ActiveEntry?.Group.Area ?? _main;
        bool split = area.Groups.Count > 1;
        MoveGroupMenuItem.IsEnabled = split && ActiveEntry != null;
        PinMenuItem.IsEnabled = ActiveEntry is { Tab.Group: null };
        UnsplitMenuItem.IsEnabled = split;
        // La orientación que ya está puesta no se puede volver a elegir; la otra sirve para cambiarla.
        SplitSideMenuItem.IsEnabled = CanSplit(area, sideBySide: true);
        SplitStackMenuItem.IsEnabled = CanSplit(area, sideBySide: false);
    }

    // Al abrir el menú, por si la división cambió sin pasar por una actualización general.
    private void WindowMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        UpdateGroupMenu();
        MoveToWindowMenuItem.IsEnabled = ActiveEntry != null;
        if (ActiveEntry is { } entry) FillWindowsMenu(MoveToWindowMenuItem, entry.Group.Area, area => MoveToArea(entry, area));
    }

    private void MoveToOtherGroup_Click(object sender, RoutedEventArgs e) => MoveActiveToOtherGroup();
    private void Unsplit_Click(object sender, RoutedEventArgs e) => Unsplit();

    private void StyleHeader(TabEntry entry)
    {
        bool selected = entry == entry.Group.Selected;
        if (selected)
            entry.Header.SetResourceReference(Border.BackgroundProperty, "Brush.TabSelected");
        else
            entry.Header.Background = Brushes.Transparent;

        // Línea superior: roja siempre en producción; si no, azul en el grupo activo y gris en el otro grupo.
        if (entry.Tab.Profile.IsProduction)
            entry.Header.SetResourceReference(Border.BorderBrushProperty, "Brush.ProdAccent");
        else if (selected)
            entry.Header.SetResourceReference(Border.BorderBrushProperty,
                entry.Group == _activeGroup ? "Brush.TabAccent" : "Brush.TabInactiveAccent");
        else
            entry.Header.BorderBrush = Brushes.Transparent;
        entry.Title.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        entry.PinButton.Opacity = entry.Pinned ? 1 : 0.35;
        entry.PinButton.Visibility = entry.Tab.Group == null ? Visibility.Visible : Visibility.Collapsed;
        if (entry.Tab.Group is { } shared)
        {
            entry.GroupMark.SetResourceReference(Border.BackgroundProperty, shared.ColorKey);
            entry.GroupMark.Visibility = Visibility.Visible;
        }
        else
        {
            entry.GroupMark.Visibility = Visibility.Collapsed;
        }
        entry.PinButton.ToolTip = entry.Pinned ? "Desanclar pestaña" : "Anclar pestaña";
    }

    /// <summary>Pestañas con el aviso de "¿guardar los cambios?" abierto.</summary>
    private readonly HashSet<TabEntry> _closing = new();

    /// <summary>"¿Guardar los cambios?": Sí, No o Cancelar, sobre la ventana dada. (Las pruebas la sustituyen.)</summary>
    private Func<Window, string, MessageBoxResult> _askSave = (owner, text) =>
        MessageBox.Show(owner, text, App.Name, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

    /// <summary>La ventana que contiene a la pestaña: dueña de los avisos y diálogos que salen de ella.</summary>
    private Window OwnerOf(QueryTab tab) => Window.GetWindow(tab) ?? this;

    /// <param name="ask">
    /// false al salir de la aplicación: los cambios sin guardar ya quedaron en la sesión y se recuperan al volver.
    /// </param>
    private bool CloseTab(TabEntry entry, bool ask = true)
    {
        var tab = entry.Tab;
        // Si quedan otras vistas del mismo script, cerrar esta no pierde nada: no se pregunta.
        if (ask && tab.IsDirty && tab.HasText && tab.IsLastView)
        {
            // Ya hay un aviso abierto para esta pestaña (se pidió cerrarla otra vez sin contestar): no se abre otro.
            if (!_closing.Add(entry)) return false;
            try
            {
                Select(entry);
                BringToFront(entry.Group.Area);   // el aviso sale sobre la ventana donde está la pestaña, no tapado por ella
                var answer = _askSave(OwnerOf(tab), $"¿Guardar los cambios de {tab.Title}?");
                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes && !Save(tab, saveAs: false)) return false;
            }
            finally
            {
                _closing.Remove(entry);
            }
        }

        // Al cerrar la pestaña visible de su grupo se pasa a la vecina.
        var group = entry.Group;
        if (group.Selected == entry)
        {
            var order = VisualOrder(group);
            int index = order.IndexOf(entry);
            order.RemoveAt(index);
            group.Selected = order.Count > 0 ? order[Math.Min(index, order.Count - 1)] : null;
        }

        tab.StateChanged -= Tab_StateChanged;
        if (_runningTabs.Remove(tab)) UpdateTaskbarProgress();
        tab.Close();
        _tabs.Remove(entry);
        group.Host.Children.Remove(tab);
        RemoveEmptyGroups();
        RefreshTabs();
        if (ActiveEntry != null)
            Dispatcher.BeginInvoke(ActiveEntry.Tab.FocusEditor, DispatcherPriority.Input);
        SaveSessions();
        return true;
    }

    /// <summary>
    /// Salir no pregunta por los cambios sin guardar: se guardan en la sesión, con las consultas que nunca se
    /// guardaron, y la próxima vez vuelven tal cual (todavía pendientes de guardar). Solo pregunta cerrar una
    /// pestaña a mano.
    /// </summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (IsLoaded) SavePlacement();   // una ventana que nunca llegó a mostrarse no tiene disposición que guardar
        SaveSessions(includeUnsaved: true);
        // Cerrar las pestañas al salir no debe vaciar la sesión que se acaba de guardar.
        _suspendSessionSave = true;
        foreach (var entry in _tabs.ToList())
            CloseTab(entry, ask: false);
    }

    // ---------- Aviso al terminar una consulta larga ----------

    /// <summary>Desde esta duración, al terminar se avisa si la ventana no está a la vista.</summary>
    private const double LongRunSeconds = 10;

    /// <summary>Pestañas que estaban ejecutando, para notar cuándo terminan.</summary>
    private readonly HashSet<QueryTab> _runningTabs = new();

    /// <summary>Terminó con errores una consulta larga mientras no se miraba: el icono queda en rojo hasta volver.</summary>
    private bool _failedUnseen;

    private void TrackRun(QueryTab tab)
    {
        if (tab.IsRunning)
        {
            _runningTabs.Add(tab);
        }
        else if (_runningTabs.Remove(tab))
        {
            var window = Window.GetWindow(tab) ?? this;
            if (tab.LastRunSeconds >= LongRunSeconds && !window.IsActive)
            {
                TaskbarFlash.Flash(window);
                if (tab.LastRunFailed) _failedUnseen = true;
            }
        }
        UpdateTaskbarProgress();
    }

    /// <summary>Icono de la barra de tareas: en movimiento mientras algo se ejecuta; en rojo si falló sin verlo.</summary>
    private void UpdateTaskbarProgress()
    {
        TaskbarItemInfo ??= new System.Windows.Shell.TaskbarItemInfo();
        TaskbarItemInfo.ProgressState = _runningTabs.Count > 0 ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate
            : _failedUnseen ? System.Windows.Shell.TaskbarItemProgressState.Error
            : System.Windows.Shell.TaskbarItemProgressState.None;
        TaskbarItemInfo.ProgressValue = 1;
    }

    private void Tab_StateChanged(QueryTab tab)
    {
        TrackRun(tab);
        // Las de su grupo de sesión comparten base de datos: sus títulos cambian a la vez.
        foreach (var entry in _tabs.Where(t => t.Tab == tab || (tab.Group != null && t.Tab.Group == tab.Group)))
        {
            UpdateHeader(entry);
            StyleHeader(entry);   // la pestaña puede haber cambiado a (o desde) una conexión de producción
        }
        if (tab.Group != null) UpdateGroupLabels();
        // Siempre todo: la pestaña puede no ser la actual y aun así estar a la vista (en la ventana principal
        // mientras el foco está en una flotante, o al revés), y su barra de estado debe reflejar el cambio.
        UpdateChrome();
    }

    /// <summary>Título y línea de estado de cada ventana flotante, según su pestaña visible.</summary>
    private void UpdateFloatingWindows()
    {
        foreach (var area in _areas)
        {
            if (area.Window == null || area.Status == null) continue;
            var tab = VisibleTab(area);
            area.Window.Title = tab != null ? $"{area.Name} · {tab.Title} - {TitleConnection(tab)} - {App.Name}" : $"{area.Name} - {App.Name}";
            area.Status.Update(tab, "Listo");
            if (area.CancelButton != null) area.CancelButton.IsEnabled = tab is { IsRunning: true };
            if (area.ExecuteButton != null) area.ExecuteButton.IsEnabled = tab is { IsRunning: false };
            if (area.PlanButton != null) area.PlanButton.IsEnabled = tab is { IsRunning: false };
            if (area.UnsplitButton != null) area.UnsplitButton.IsEnabled = area.Groups.Count > 1;
            if (area.SplitSideButton != null) area.SplitSideButton.IsEnabled = CanSplit(area, sideBySide: true);
            if (area.SplitStackButton != null) area.SplitStackButton.IsEnabled = CanSplit(area, sideBySide: false);
        }
    }

    /// <summary>
    /// A qué apunta la pestaña, para su título. En SQLite la base siempre se llama "main", así que se usa
    /// el nombre de la conexión; en MySQL, la base, y la conexión si hay más de una abierta.
    /// </summary>
    /// <summary>La conexión de la pestaña para el título de la ventana: su nombre y el usuario conectado.</summary>
    internal static string TitleConnection(QueryTab tab) =>
        tab.Profile.UserLabel is { } user ? $"{tab.Profile.Name} ({user})" : tab.Profile.Name;

    private string TargetLabel(QueryTab tab) =>
        tab.IsOffline ? "sin conexión"
        : tab.Profile.Kind == DbKind.Sqlite ? tab.Profile.Name
        : (tab.CurrentDatabase ?? "(sin base)") + (_databases.Count > 1 ? $" ({tab.Profile.Name})" : "");

    private void UpdateHeader(TabEntry entry)
    {
        var tab = entry.Tab;
        entry.Title.Text = $"{tab.Title}{tab.ViewSuffix}{(tab.IsDirty ? "*" : "")} - {TargetLabel(tab)}"
            + (tab.IsRunning ? " (ejecutando...)" : "");
        entry.Header.ToolTip = $"{tab.FilePath ?? tab.Title}\n{tab.Profile.Name}"
            + (tab.Group is { } shared ? $"\nGrupo de sesión: {shared.Name}" : "");
    }

    /// <summary>Sincroniza barra de estado, título y combo de bases de datos con la pestaña actual.</summary>
    private void UpdateChrome()
    {
        var tab = Current;

        // Bases de todas las conexiones abiertas, cada una con el nombre de su conexión para distinguirlas
        // (en SQLite todas se llaman "main"). Solo se reasigna la lista si cambió.
        _syncingCombo = true;
        var targets = _databases.SelectMany(pair => pair.Value.Select(database => new DbTarget(pair.Key, database))).ToList();
        if (DatabaseCombo.ItemsSource is not List<DbTarget> shown || !shown.SequenceEqual(targets))
        {
            DatabaseCombo.ItemsSource = targets;
            foreach (var entry in _tabs) UpdateHeader(entry);   // el título depende de cuántas conexiones hay
        }
        DatabaseCombo.SelectedItem = tab == null ? null
            : targets.FirstOrDefault(t => t.Profile == tab.Profile && t.Database == tab.CurrentDatabase);
        DatabaseCombo.IsEnabled = tab is { IsRunning: false, Session.Owner: null };
        _syncingCombo = false;

        // Mientras una consulta está en curso solo se puede cancelar; ejecutar y plan vuelven al terminar.
        ExecuteButton.IsEnabled = ExplainButton.IsEnabled = ExecuteMenuItem.IsEnabled = ExecuteStatementMenuItem.IsEnabled = ExplainMenuItem.IsEnabled = tab is { IsRunning: false };
        CancelButton.IsEnabled = CancelMenuItem.IsEnabled = tab is { IsRunning: true };
        DisconnectButton.IsEnabled = DiagramMenuItem.IsEnabled = SearchDatabaseMenuItem.IsEnabled = _databases.Count > 0;
        UpdateGroupMenu();
        // El tema atenúa el texto de un botón deshabilitado, pero no sus iconos de color: se atenúan aquí.
        foreach (var button in new[] { ExecuteButton, ExplainButton, CancelButton })
            ((UIElement)button.Content).Opacity = button.IsEnabled ? 1 : 0.4;

        // La barra de la principal muestra la pestaña visible de esta ventana (no la de una flotante).
        StatusView.Update(VisibleTab(_main), _databases.Count > 0 ? "Listo" : "Sin conexión");
        var mainTab = VisibleTab(_main);
        string context = _activeContext.IsDefault ? "" : $"[{_activeContext.Name}] ";
        Title = mainTab != null ? $"{context}{mainTab.Title} - {TitleConnection(mainTab)} - {App.Name}" : context + App.Name;

        // Deshacer y Rehacer solo están disponibles si hay algo que deshacer o rehacer.
        UndoButton.IsEnabled = UndoMenuItem.IsEnabled = tab?.SqlEditor.CanUndo == true;
        RedoButton.IsEnabled = RedoMenuItem.IsEnabled = tab?.SqlEditor.CanRedo == true;
        // En la barra, el tema apenas distingue un botón deshabilitado: se atenúa a propósito.
        UndoButton.Opacity = UndoButton.IsEnabled ? 1 : 0.35;
        RedoButton.Opacity = RedoButton.IsEnabled ? 1 : 0.35;
        // Guardar: la pestaña actual, si tiene cambios; Guardar todo: si alguna los tiene.
        SaveButton.IsEnabled = tab is { IsDirty: true };
        SaveAllButton.IsEnabled = SaveAllMenuItem.IsEnabled = _tabs.Any(NeedsSaving);
        CloseAllMenuItem.IsEnabled = _tabs.Any(t => !t.Pinned);
        SaveButton.Opacity = SaveButton.IsEnabled ? 1 : 0.35;
        SaveAllButton.Opacity = SaveAllButton.IsEnabled ? 1 : 0.35;
        UpdateFloatingWindows();
        RefreshGroupsView();
    }

    /// <summary>La pestaña que se ve en una zona: la seleccionada de su último grupo usado.</summary>
    private static QueryTab? VisibleTab(GroupArea area)
    {
        var group = area.ActiveGroup is { } last && area.Groups.Contains(last) ? last : area.Groups.FirstOrDefault();
        return group?.Selected?.Tab;
    }

    // ---------- Archivos ----------

    private void OpenFile() => OpenFileAsync().Watch("Abrir archivo");

    private async Task OpenFileAsync()
    {
        var dialog = new OpenFileDialog { Filter = FileFilter, Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        await OfferConnectionAsync();
        OpenFiles(dialog.FileNames);
    }

    /// <summary>
    /// Al abrir un archivo sin ninguna conexión se ofrece conectar, como en SSMS. Si se cancela, el archivo se
    /// abre igualmente, sin conexión: se pedirá otra vez al ejecutar.
    /// </summary>
    private async Task OfferConnectionAsync()
    {
        if (_databases.Count == 0) await ConnectCoreAsync(emptyTab: false);
    }

    /// <summary>
    /// Abre cada archivo en una pestaña de la conexión actual (o sin conexión, si no hay ninguna) y lo anota
    /// en "Abrir reciente".
    /// </summary>
    private void OpenFiles(IEnumerable<string> paths)
    {
        // Una pestaña sin conexión no sirve de referencia: se usa la primera conexión abierta, si la hay.
        var current = Current is { IsOffline: false } connected ? connected : null;
        var profile = current?.Profile ?? _databases.Keys.FirstOrDefault() ?? ConnectionProfile.Offline;
        foreach (string path in paths)
        {
            // Si ya está abierto, se va a su pestaña: dos pestañas del mismo archivo se pisarían al guardar.
            if (_tabs.FirstOrDefault(t => string.Equals(t.Tab.FilePath, path, StringComparison.OrdinalIgnoreCase)) is { } open)
            {
                Select(open);
                continue;
            }
            try
            {
                AddTab(profile, current?.CurrentDatabase).LoadFile(path);
                RememberRecent(path);
            }
            catch (Exception ex)
            {
                // La pestaña que se creó para el archivo no debe quedar vacía de recuerdo.
                if (_tabs.Count > 0 && _tabs[^1].Tab is { FilePath: null, HasText: false }) CloseTab(_tabs[^1]);
                Errors.Show(this, "No se pudo abrir el archivo", ex);
            }
        }
        SaveSessions();
    }

    // ---------- Abrir reciente ----------

    private void RememberRecent(string path)
    {
        AppSettings.Current.AddRecentFile(path);
        try { AppSettings.Current.Save(); } catch { }
        UpdateRecentMenu();
    }

    /// <summary>Rellena el submenú "Abrir reciente" con la lista guardada.</summary>
    private void UpdateRecentMenu()
    {
        var recent = AppSettings.Current.RecentFiles;
        RecentMenuItem.Items.Clear();
        RecentMenuItem.IsEnabled = recent.Count > 0;
        for (int i = 0; i < recent.Count; i++)
        {
            string path = recent[i];
            // "__": en un menú, un solo "_" marcaría la letra siguiente como tecla de acceso.
            string label = $"{Path.GetFileName(path)}   ({Path.GetDirectoryName(path)})".Replace("_", "__");
            var item = new MenuItem { Header = i < 9 ? $"_{i + 1}  {label}" : $"{i + 1}  {label}", ToolTip = path };
            item.Click += (_, _) => OpenRecentAsync(path).Watch("Abrir archivo reciente");
            RecentMenuItem.Items.Add(item);
        }
        if (recent.Count == 0) return;

        RecentMenuItem.Items.Add(new Separator());
        var clear = new MenuItem { Header = "_Borrar la lista" };
        clear.Click += (_, _) =>
        {
            AppSettings.Current.RecentFiles.Clear();
            try { AppSettings.Current.Save(); } catch { }
            UpdateRecentMenu();
        };
        RecentMenuItem.Items.Add(clear);
    }

    private async Task OpenRecentAsync(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"El archivo ya no existe y se quita de la lista:\n{path}", App.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            AppSettings.Current.RemoveRecentFile(path);
            try { AppSettings.Current.Save(); } catch { }
            UpdateRecentMenu();
            return;
        }
        await OfferConnectionAsync();
        OpenFiles(new[] { path });
        // Si ya estaba abierto solo se fue a su pestaña: igualmente pasa a ser el más reciente.
        RememberRecent(path);
    }

    private bool Save(QueryTab tab, bool saveAs)
    {
        string? path = tab.FilePath;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog { Filter = FileFilter, FileName = SuggestedFileName(tab.Title), DefaultExt = ".sql" };
            if (dialog.ShowDialog(OwnerOf(tab)) != true) return false;
            path = dialog.FileName;
        }

        try
        {
            tab.SaveFile(path);
            SaveSessions();
            RememberRecent(path);
            return true;
        }
        catch (Exception ex)
        {
            Errors.Show(OwnerOf(tab), "No se pudo guardar el archivo", ex);
            return false;
        }
    }

    /// <summary>Con cambios sin guardar y algo escrito (una consulta nueva vacía no cuenta).</summary>
    private static bool NeedsSaving(TabEntry entry) => entry.Tab.IsDirty && entry.Tab.HasText;

    /// <summary>
    /// Guarda todas las consultas con cambios, también las de las ventanas flotantes. Las que aún no tienen
    /// archivo preguntan dónde guardarse; cancelar esa pregunta detiene el resto.
    /// </summary>
    private void SaveAll()
    {
        var active = ActiveEntry;
        foreach (var entry in _tabs.Where(NeedsSaving).ToList())
        {
            if (!NeedsSaving(entry)) continue;   // otra vista del mismo script ya lo guardó
            // Se muestra la pestaña antes de preguntar dónde guardarla, para saber cuál es.
            if (entry.Tab.FilePath == null) Select(entry);
            if (!Save(entry.Tab, saveAs: false)) break;
        }
        if (active != null && _tabs.Contains(active) && ActiveEntry != active) Select(active);
    }

    // ---------- Explorador de objetos ----------

    /// <summary>Elemento del explorador que no es un Node (una columna) pero se puede arrastrar al editor.</summary>
    private sealed record DraggableName(string Text);

    private Point _explorerDragStart;
    private string? _explorerDragText;

    /// <summary>
    /// Arrastrar un elemento del explorador al editor escribe su nombre. El editor mueve su cursor siguiendo al
    /// ratón mientras se arrastra, así que el nombre queda justo donde se suelta.
    /// </summary>
    private void EnableExplorerDrag()
    {
        Explorer.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _explorerDragText = null;
            // El triángulo de desplegar no inicia un arrastre.
            for (var element = e.OriginalSource as DependencyObject; element != null && element != Explorer; element = VisualTreeHelper.GetParent(element))
            {
                if (element is System.Windows.Controls.Primitives.ToggleButton) return;
                if (element is not TreeViewItem item) continue;
                _explorerDragText = item.Tag switch
                {
                    DraggableName column => column.Text,
                    Node { Kind: NodeKind.Database, Database: { } database } node => ExplorerDrag.Text(node.Profile.Kind, database, qualified: false),
                    Node { Kind: NodeKind.Table or NodeKind.View or NodeKind.Procedure or NodeKind.Function or NodeKind.Trigger, Name: { } name } node
                        => ExplorerDrag.Text(node.Profile.Kind, name, qualified: Db.IsTSql(node.Profile.Kind)),
                    Node { Kind: NodeKind.Index, Name: { } name } node => ExplorerDrag.Text(node.Profile.Kind, name, qualified: false),
                    _ => null,   // la conexión, las carpetas y "Cargando..." no tienen un nombre que escribir
                };
                _explorerDragStart = e.GetPosition(Explorer);
                return;
            }
        };
        Explorer.PreviewMouseMove += (_, e) =>
        {
            if (_explorerDragText is not { } text) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _explorerDragText = null;
                return;
            }
            var delta = e.GetPosition(Explorer) - _explorerDragStart;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            _explorerDragText = null;
            DragDrop.DoDragDrop(Explorer, ExplorerDrag.Data(text), DragDropEffects.Copy);
        };
    }

    private TreeViewItem MakeNode(string header, Node node, bool expandable)
    {
        var icon = node.Kind switch
        {
            NodeKind.Server => ExplorerIcon.Server,
            NodeKind.Database => ExplorerIcon.Database,
            NodeKind.Folder => ExplorerIcon.Folder,
            NodeKind.View => ExplorerIcon.View,
            NodeKind.Procedure => ExplorerIcon.Procedure,
            NodeKind.Function => ExplorerIcon.Function,
            NodeKind.Trigger => ExplorerIcon.Trigger,
            NodeKind.Index => ExplorerIcon.Index,
            _ => ExplorerIcon.Table,
        };
        var item = new TreeViewItem
        {
            Header = node.Kind == NodeKind.Server ? ServerHeader(node.Profile) : ExplorerIcons.Header(icon, header),
            Tag = node,
        };
        if (expandable)
            item.Items.Add(new TreeViewItem { Header = "Cargando...", Tag = Placeholder });
        item.ContextMenu = BuildMenu(item, node);
        return item;
    }

    private ContextMenu? BuildMenu(TreeViewItem item, Node node)
    {
        var menu = new ContextMenu();

        void Add(string header, Action action)
        {
            var menuItem = new MenuItem { Header = header };
            menuItem.Click += (_, _) => action();
            menu.Items.Add(menuItem);
        }

        switch (node.Kind)
        {
            case NodeKind.Server:
            case NodeKind.Database:
                Add("Nueva consulta", () => AddTab(node.Profile, node.Database));
                if (node.Kind == NodeKind.Database)
                {
                    Add("Ver diagrama", () => new DiagramWindow(node.Profile, node.Database!, Icon).Show());
                    Add("Buscar en esta base...", () => SearchDatabase(node.Profile, node.Database!));
                    // Sybase: todavía no (falta probar la generación del script contra un servidor real).
                    if (node.Profile.Kind != DbKind.Sybase)
                    {
                        Add("Copia de seguridad (.sql)...", () => BackupAsync(node).Watch("Copia de seguridad"));
                        Add("Restaurar desde .sql...", () => RestoreAsync(item, node).Watch("Restaurar"));
                    }
                }
                Add("Actualizar", () => RefreshAsync(item, node).Watch("Actualizar el explorador"));
                menu.Items.Add(new Separator());
                Add("Desconectar", () => Disconnect(node.Profile));
                ((MenuItem)menu.Items[^1]).Icon = ExplorerIcons.Create(ExplorerIcon.Disconnect);
                break;

            case NodeKind.Folder:
                return null;

            case NodeKind.Table:
            case NodeKind.View:
                var dialect = node.Profile.Kind;
                string fullName = Db.FullName(node.Profile, node.Database, node.Name!);
                Add("Seleccionar las primeras 1000 filas", () =>
                {
                    var tab = AddTab(node.Profile, node.Database);
                    tab.SetText(ScriptTemplates.SelectTop(dialect, fullName));
                    tab.ExecuteAsync().Watch("Ejecutar la consulta");
                });

                // "Generar script como", como en SSMS. Se abre en una pestaña nueva, sin ejecutar.
                var scriptAs = new MenuItem { Header = "Generar script como" };
                void AddScript(string header, Func<IReadOnlyList<ColumnInfo>, string>? template)
                {
                    var scriptItem = new MenuItem { Header = header };
                    scriptItem.Click += (_, _) => _ = template == null
                        ? ScriptCreateAsync(node)
                        : ScriptFromColumnsAsync(node, columns => template(columns));
                    scriptAs.Items.Add(scriptItem);
                }
                AddScript("CREATE", null);
                AddScript("SELECT", columns => ScriptTemplates.Select(dialect, fullName, columns));
                if (node.Kind == NodeKind.Table)
                {
                    AddScript("INSERT", columns => ScriptTemplates.Insert(dialect, fullName, columns));
                    AddScript("UPDATE", columns => ScriptTemplates.Update(dialect, fullName, columns));
                    AddScript("DELETE", columns => ScriptTemplates.Delete(dialect, fullName, columns));
                }
                menu.Items.Add(scriptAs);
                if (node.Kind == NodeKind.Table && node.Profile.Kind != DbKind.Sybase)
                    Add("Importar datos (CSV, Excel)...", () => ImportAsync(node).Watch("Importar datos"));
                Add("Actualizar", () => RefreshAsync(item, node).Watch("Actualizar el explorador"));
                break;

            case NodeKind.Procedure:
                Add("Generar script CREATE", () => ScriptCreateAsync(node).Watch("Generar script"));
                // SQL Server ejecuta los procedimientos con EXEC; MySQL, con CALL.
                bool exec = Db.IsTSql(node.Profile.Kind);
                Add(exec ? "Generar llamada (EXEC)" : "Generar llamada (CALL)", () =>
                    AddTab(node.Profile, node.Database).SetText(exec
                        ? $"EXEC {Db.FullName(node.Profile, node.Database, node.Name!)};\n"
                        : $"CALL {Db.FullName(node.Profile, node.Database, node.Name!)}();\n"));
                break;

            case NodeKind.Function:
                Add("Generar script CREATE", () => ScriptCreateAsync(node).Watch("Generar script"));
                Add("Generar llamada (SELECT)", () =>
                    AddTab(node.Profile, node.Database).SetText($"SELECT {Db.FullName(node.Profile, node.Database, node.Name!)}();\n"));
                break;

            default:
                Add("Generar script CREATE", () => ScriptCreateAsync(node).Watch("Generar script"));
                break;
        }
        MenuIcons.Apply(menu);
        return menu;
    }

    // ---------- Copia de seguridad y restauración ----------

    /// <summary>Ejecuta un trabajo largo mostrando la ventana de progreso (con Cancelar) y bloqueando la principal.</summary>
    private async Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<BackupProgress>, CancellationToken, Task<T>> work)
    {
        using var cancellation = new CancellationTokenSource();
        var dialog = new ProgressDialog(this, title, cancellation);
        var progress = new Progress<BackupProgress>(p => dialog.Report(p.Step, p.Done, p.Total));
        IsEnabled = false;
        dialog.Show();
        try
        {
            return await Task.Run(() => work(progress, cancellation.Token));
        }
        finally
        {
            IsEnabled = true;
            dialog.Finish();
        }
    }

    private static string DatabaseLabel(Node node) =>
        node.Profile.Kind == DbKind.Sqlite ? node.Profile.Name : $"{node.Database} ({node.Profile.Name})";

    private async Task BackupAsync(Node node)
    {
        string database = node.Database!;
        try
        {
            var tables = (await Db.ListTablesAsync(node.Profile, database)).Where(t => !t.IsView).Select(t => t.Name).ToList();
            string baseName = node.Profile.Kind == DbKind.Sqlite ? Path.GetFileNameWithoutExtension(node.Profile.FilePath) ?? "base" : database;
            string suggested = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"{baseName}_{DateTime.Now:yyyyMMdd_HHmm}.sql");

            var dialog = new BackupDialog(this, DatabaseLabel(node), tables, suggested);
            if (dialog.ShowDialog() != true || dialog.Options == null) return;
            string path = dialog.FilePath;
            if (File.Exists(path) && MessageBox.Show(this, $"El archivo ya existe:\n{path}\n\n¿Reemplazarlo?", "Copia de seguridad",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            try
            {
                var summary = await RunWithProgressAsync("Creando la copia de seguridad",
                    (progress, token) => DatabaseBackup.ExportAsync(node.Profile, database, dialog.Options, path, progress, token));
                MessageBox.Show(this,
                    $"Copia creada.\n\nTablas: {summary.Tables:N0}\nFilas: {summary.Rows:N0}\nVistas, rutinas y triggers: {summary.OtherObjects:N0}\n\n" +
                    $"{path}\n({new FileInfo(path).Length / 1024.0:N0} KB)",
                    "Copia de seguridad", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(path); } catch { }   // un archivo a medias no sirve como copia
            }
            catch
            {
                // Tampoco si se interrumpió por un error: que nadie lo tome por una copia completa.
                try { File.Delete(path); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo crear la copia", ex);
        }
    }

    private async Task RestoreAsync(TreeViewItem item, Node node)
    {
        var open = new OpenFileDialog { Filter = FileFilter, Title = "Elegir el archivo .sql a restaurar" };
        if (open.ShowDialog(this) != true) return;
        string path = open.FileName;

        try
        {
            var statements = await Task.Run(() => DatabaseBackup.ReadScript(path, node.Profile.Kind));
            if (statements.Count == 0)
            {
                MessageBox.Show(this, "El archivo no contiene ninguna sentencia.", "Restaurar", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string target = DatabaseLabel(node) + (node.Profile.IsProduction ? "  —  PRODUCCIÓN" : "");
            var answer = MessageBox.Show(this,
                $"Vas a ejecutar {statements.Count:N0} sentencias de\n{path}\n\nsobre: {target}\n\n" +
                "Si es una copia de seguridad, las tablas que contenga se borrarán y se volverán a crear con los datos del archivo. " +
                "No se puede deshacer.\n\n¿Continuar?",
                node.Profile.IsProduction ? "Restaurar en PRODUCCIÓN" : "Restaurar", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            var result = await RunWithProgressAsync("Restaurando",
                (progress, token) => DatabaseBackup.RestoreAsync(node.Profile, node.Database!, statements, progress, token));
            if (result.Error != null)
                Errors.Show(this, "Restauración incompleta",
                    $"Se detuvo en la sentencia de la línea {result.ErrorLine} (se ejecutaron {result.Executed:N0} de {result.Total:N0}).", result.Error);
            else
                MessageBox.Show(this, $"Restauración completada: {result.Executed:N0} sentencias ejecutadas.", "Restaurar", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "Restauración cancelada. La base puede haber quedado a medias.", "Restaurar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo restaurar", ex);
        }

        // La estructura pudo cambiar: se refrescan el árbol y el autocompletado.
        SchemaCache.Invalidate(node.Profile);
        await RefreshAsync(item, node);
    }

    private async Task ImportAsync(Node node)
    {
        try
        {
            var columns = await Db.GetColumnsAsync(node.Profile, node.Database!, node.Name!);
            new ImportDialog(this, node.Profile, node.Database!, node.Name!, columns).ShowDialog();
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo preparar la importación", ex);
        }
    }

    private static SchemaObject ObjectKind(NodeKind kind) => kind switch
    {
        NodeKind.View => SchemaObject.View,
        NodeKind.Procedure => SchemaObject.Procedure,
        NodeKind.Function => SchemaObject.Function,
        NodeKind.Trigger => SchemaObject.Trigger,
        NodeKind.Index => SchemaObject.Index,
        _ => SchemaObject.Table,
    };

    private async Task ScriptFromColumnsAsync(Node node, Func<IReadOnlyList<ColumnInfo>, string> build)
    {
        try
        {
            var columns = await Db.GetColumnsAsync(node.Profile, node.Database!, node.Name!);
            var tab = AddTab(node.Profile, node.Database);
            string script = build(columns);
            tab.SetText(script.EndsWith('\n') ? script : script + "\n");
            tab.MoveCaretToEnd();
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo generar el script", ex);
        }
    }

    /// <summary>Carpeta del árbol ("Tablas (12)") con sus elementos ya cargados.</summary>
    private TreeViewItem MakeFolder(string title, ConnectionProfile profile, IReadOnlyCollection<TreeViewItem> children)
    {
        var folder = MakeNode($"{title} ({children.Count})", new Node(NodeKind.Folder, profile, Name: title), expandable: false);
        foreach (var child in children) folder.Items.Add(child);
        return folder;
    }

    private async void Explorer_Expanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not TreeViewItem item || item.Tag is not Node node) return;
        if (item.Items.Count == 1 && item.Items[0] is TreeViewItem { Tag: var tag } && tag == Placeholder)
            await LoadChildrenAsync(item, node);
    }

    private async Task RefreshAsync(TreeViewItem item, Node node)
    {
        item.Items.Clear();
        item.Items.Add(new TreeViewItem { Header = "Cargando...", Tag = Placeholder });
        await LoadChildrenAsync(item, node);
        item.IsExpanded = true;
    }

    private async Task LoadChildrenAsync(TreeViewItem item, Node node)
    {
        var placeholder = (TreeViewItem)item.Items[0];
        placeholder.Header = "Cargando...";
        placeholder.Tag = null;   // evita cargas simultáneas del mismo nodo

        try
        {
            var children = new List<TreeViewItem>();
            switch (node.Kind)
            {
                case NodeKind.Server:
                    var names = await Db.ListDatabasesAsync(node.Profile);
                    // Si se desconectó mientras cargaba, no se la vuelve a dar por abierta.
                    if (!_databases.ContainsKey(node.Profile)) return;
                    _databases[node.Profile] = names;
                    foreach (string name in names)
                        children.Add(MakeNode(name, new Node(NodeKind.Database, node.Profile, name), expandable: true));
                    UpdateChrome();
                    break;

                case NodeKind.Database:
                {
                    // Carpetas como en SSMS: Tablas, Vistas, Procedimientos, Funciones y Triggers.
                    var profile = node.Profile;
                    string database = node.Database!;
                    var objects = await Db.ListTablesAsync(profile, database);
                    var routines = await Db.ListRoutinesAsync(profile, database);
                    var triggers = await Db.ListTriggersAsync(profile, database);

                    TreeViewItem Leaf(NodeKind kind, string name, string? table = null, bool expandable = false) =>
                        MakeNode(name, new Node(kind, profile, database, name, table), expandable);

                    var tables = MakeFolder("Tablas", profile, objects.Where(o => !o.IsView).Select(o => Leaf(NodeKind.Table, o.Name, expandable: true)).ToList());
                    tables.IsExpanded = true;
                    children.Add(tables);
                    children.Add(MakeFolder("Vistas", profile, objects.Where(o => o.IsView).Select(o => Leaf(NodeKind.View, o.Name, expandable: true)).ToList()));
                    if (profile.Kind != DbKind.Sqlite)
                    {
                        children.Add(MakeFolder("Procedimientos", profile, routines.Where(r => !r.IsFunction).Select(r => Leaf(NodeKind.Procedure, r.Name)).ToList()));
                        children.Add(MakeFolder("Funciones", profile, routines.Where(r => r.IsFunction).Select(r => Leaf(NodeKind.Function, r.Name)).ToList()));
                    }
                    children.Add(MakeFolder("Triggers", profile, triggers.Select(t =>
                    {
                        var trigger = Leaf(NodeKind.Trigger, t.Name, t.Table);
                        trigger.ToolTip = $"Sobre la tabla {t.Table}";
                        return trigger;
                    }).ToList()));
                    break;
                }

                default:
                {
                    // Tabla o vista: sus columnas y, en las tablas, sus índices.
                    foreach (var column in await Db.GetColumnsAsync(node.Profile, node.Database!, node.Name!))
                    {
                        var columnItem = new TreeViewItem
                        {
                            Header = ExplorerIcons.Header(column.PrimaryKey ? ExplorerIcon.KeyColumn : ExplorerIcon.Column, column.ToString()),
                            // Lo que se escribe al arrastrarla al editor: solo el nombre, sin el tipo.
                            Tag = new DraggableName(ExplorerDrag.Text(node.Profile.Kind, column.Name, qualified: false)),
                        };
                        columnItem.SetResourceReference(ForegroundProperty, "Brush.SecondaryText");
                        children.Add(columnItem);
                    }
                    if (node.Kind == NodeKind.Table)
                    {
                        var indexes = await Db.ListIndexesAsync(node.Profile, node.Database!, node.Name!);
                        if (indexes.Count > 0)
                            children.Add(MakeFolder("Índices", node.Profile, indexes.Select(i =>
                            {
                                var index = MakeNode(i.ToString(), new Node(NodeKind.Index, node.Profile, node.Database, i.Name, node.Name), expandable: false);
                                return index;
                            }).ToList()));
                    }
                    break;
                }
            }

            item.Items.Clear();
            foreach (var child in children)
                item.Items.Add(child);
            ApplyExplorerFilter();
        }
        catch (Exception ex)
        {
            placeholder.Header = "Error: " + ex.Message;
            placeholder.Tag = Placeholder;
        }
    }

    private void ExplorerFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        ExplorerFilterHint.Visibility = ExplorerFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyExplorerFilter();
    }

    /// <summary>
    /// Oculta tablas, vistas, rutinas y triggers que no contienen el texto del filtro (en las bases ya cargadas).
    /// No entra en las tablas: sus columnas e índices no se filtran.
    /// </summary>
    private void ApplyExplorerFilter()
    {
        string filter = ExplorerFilter.Text.Trim();

        void Walk(ItemCollection items)
        {
            foreach (var item in items.OfType<TreeViewItem>())
            {
                switch (item.Tag)
                {
                    case Node { Kind: NodeKind.Table or NodeKind.View or NodeKind.Procedure or NodeKind.Function or NodeKind.Trigger, Name: { } name }:
                        bool visible = filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);
                        item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                        break;
                    case Node { Kind: NodeKind.Server or NodeKind.Database or NodeKind.Folder }:
                        Walk(item.Items);
                        break;
                }
            }
        }

        Walk(Explorer.Items);
    }

    private async Task ScriptCreateAsync(Node node)
    {
        try
        {
            string script = await Db.GetCreateScriptAsync(node.Profile, node.Database!, ObjectKind(node.Kind), node.Name!, node.Table);
            var tab = AddTab(node.Profile, node.Database);
            tab.SetText(script + "\n");
            tab.MoveCaretToEnd();
        }
        catch (Exception ex)
        {
            Errors.Show(this, "No se pudo generar el script", ex);
        }
    }
}
