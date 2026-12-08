using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MySmdb;

/// <summary>
/// Contextos: un nivel por encima de las ventanas y los grupos, para separar temas de trabajo. Cada contexto tiene su
/// ventana principal y sus ventanas flotantes; solo el activo se ve (las flotantes de los demás se ocultan) y las
/// consultas de los otros siguen vivas. La conexión y el explorador de objetos son comunes a todos.
/// </summary>
public partial class MainWindow
{
    private const string DefaultContextName = "General";

    private sealed class WorkContext
    {
        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        /// <summary>Índice en <see cref="SessionGroup.ColorNames"/>.</summary>
        public int Color { get; set; }
        /// <summary>El contexto "General": siempre existe y no se puede eliminar.</summary>
        public bool IsDefault { get; init; }
        public required GroupArea Main { get; init; }
        /// <summary>El panel en que se estaba trabajando al dejarlo.</summary>
        public TabGroup? LastGroup { get; set; }
        public string ColorKey => "Brush.Group" + Math.Clamp(Color, 0, SessionGroup.ColorNames.Length - 1);
    }

    private readonly List<WorkContext> _contexts = new();
    private WorkContext _activeContext = null!;

    private WorkContext DefaultContext => _contexts.First(c => c.IsDefault);

    /// <summary>Las zonas (ventana principal y flotantes) del contexto activo: las que se ven y se ofrecen en los menús.</summary>
    private IEnumerable<GroupArea> ActiveAreas => _areas.Where(a => a.Context == _activeContext);

    private static IEnumerable<GroupArea> AreasOf(IEnumerable<GroupArea> areas, WorkContext context) => areas.Where(a => a.Context == context);

    /// <summary>Crea un contexto con su ventana principal vacía. Solo el primero (General) empieza a la vista.</summary>
    private WorkContext AddContext(string name, int color = 0)
    {
        var grid = new Grid();
        GroupsGrid.Children.Add(grid);
        var area = new GroupArea { Grid = grid, SideBySide = AppSettings.Current.SplitSideBySide };
        var context = new WorkContext { Name = name, Color = color, IsDefault = _contexts.Count == 0, Main = area };
        area.Context = context;
        _contexts.Add(context);
        _areas.Add(area);
        CreateGroup(area);
        LayoutGroups(area);
        if (!context.IsDefault) SetShown(area, false);
        return context;
    }

    /// <summary>Un nombre libre a partir del pedido ("Tema", "Tema 2"...); vacío se convierte en "Contexto N".</summary>
    private string FreeContextName(string? wanted, WorkContext? except = null)
    {
        string baseName = string.IsNullOrWhiteSpace(wanted) ? "Contexto" : wanted.Trim();
        var used = _contexts.Where(c => c != except).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(baseName)) return baseName;
        int number = 2;
        while (used.Contains($"{baseName} {number}")) number++;
        return $"{baseName} {number}";
    }

    /// <summary>Crea un contexto (sin pasar a él).</summary>
    private WorkContext CreateContext(string? name, int color = 0) => AddContext(FreeContextName(name), color);

    /// <summary>Cambia el nombre. false si queda vacío o ya lo tiene otro contexto.</summary>
    private bool RenameContext(WorkContext context, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || _contexts.Any(c => c != context && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return false;
        context.Name = name;
        UpdateChrome();
        SaveSessions();
        return true;
    }

    /// <summary>
    /// Elimina el contexto: sus pestañas pasan a General (con su orden, grupos de sesión y conexiones) y sus ventanas
    /// flotantes se cierran. General no se elimina.
    /// </summary>
    private bool DeleteContext(WorkContext context)
    {
        if (context.IsDefault || !_contexts.Contains(context)) return false;
        var general = DefaultContext;
        if (_activeContext == context) SwitchContext(general);

        MoveEntries(_tabs.Where(t => t.Group.Area.Context == context).ToList(), general, keepVisible: true);
        foreach (var area in _areas.Where(a => a.Context == context && !a.IsMain).ToList())
        {
            _areas.Remove(area);   // ya vacía: sus pestañas se fueron
            area.Window?.Close();
        }
        _areas.Remove(context.Main);
        GroupsGrid.Children.Remove(context.Main.Grid);
        _contexts.Remove(context);
        RemoveEmptyGroups();
        RefreshTabs();
        SaveSessions();
        return true;
    }

    /// <summary>Muestra u oculta una zona: la principal de un contexto se oculta con su cuadrícula; una flotante, con su ventana.</summary>
    private void SetShown(GroupArea area, bool shown)
    {
        area.Shown = shown;
        if (area.IsMain)
        {
            area.Grid.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (area.Window != null && _showNewWindows)
        {
            if (shown) area.Window.Show();
            else area.Window.Hide();
        }
    }

    /// <summary>Pasa a otro contexto: oculta lo del actual, muestra lo del nuevo y vuelve al panel en que se estaba.</summary>
    private void SwitchContext(WorkContext context)
    {
        if (context == _activeContext || !_contexts.Contains(context)) return;
        var previous = _activeContext;
        previous.LastGroup = _activeGroup;
        _activeContext = context;
        foreach (var area in _areas.ToList())
        {
            if (area.Context == previous) SetShown(area, false);
            else if (area.Context == context) SetShown(area, true);
        }
        _activeGroup = context.LastGroup is { } last && AllGroups.Contains(last) && last.Area.Context == context
            ? last
            : PaneFor(context.Main);
        ApplySelection();
        if (Current is { } current) Dispatcher.BeginInvoke(current.FocusEditor, DispatcherPriority.Input);
        SaveSessions();   // recuerda cuál es el activo
    }

    // ---------- Persistencia ----------

    /// <summary>El contexto con ese nombre (se crea si no existe); null o vacío, General.</summary>
    private WorkContext ContextNamed(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return DefaultContext;
        return _contexts.FirstOrDefault(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? CreateContext(name);
    }

    private SavedContexts CollectContexts() => new()
    {
        Active = _activeContext.Name,
        Contexts = _contexts.Select(c => new SavedContext { Name = c.Name, Color = c.Color, IsDefault = c.IsDefault }).ToList(),
    };

    /// <summary>Recrea los contextos guardados (General conserva su nombre y color) y pasa al que estaba activo.</summary>
    private void RestoreContexts(SavedContexts saved)
    {
        _suspendSessionSave = true;
        try
        {
            foreach (var item in saved.Contexts)
            {
                if (item.IsDefault)
                {
                    var general = DefaultContext;
                    // Su nombre no puede chocar con el de otro ya creado.
                    if (!_contexts.Any(c => c != general && string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase))) general.Name = item.Name;
                    general.Color = item.Color;
                }
                else if (!_contexts.Any(c => string.Equals(c.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    CreateContext(item.Name, item.Color);
                }
            }
            if (saved.Active != null && _contexts.FirstOrDefault(c => string.Equals(c.Name, saved.Active, StringComparison.OrdinalIgnoreCase)) is { } active)
                SwitchContext(active);
        }
        finally
        {
            _suspendSessionSave = false;
        }
        UpdateChrome();
    }

    /// <summary>
    /// Lleva las pestañas al panel visible de la ventana principal de otro contexto, conservando su orden. Si alguna está
    /// en un grupo de sesión, todo el grupo va con ellas: el grupo es uno solo.
    /// </summary>
    private void MoveEntries(List<TabEntry> entries, WorkContext target, bool keepVisible = false)
    {
        var all = entries.Concat(entries.Select(e => e.Tab.Group).OfType<SessionGroup>().Distinct().SelectMany(MembersOf)).Distinct()
            .OrderBy(e => _tabs.IndexOf(e)).ToList();
        all = all.Where(e => e.Group.Area.Context != target).ToList();
        if (all.Count == 0) return;

        var keep = _activeGroup;
        var pane = PaneFor(target.Main);
        var visible = pane.Selected;
        foreach (var entry in all)
        {
            MoveToGroup(entry, pane);
            _tabs.Remove(entry);
            _tabs.Add(entry);
        }
        // Al eliminar un contexto, lo que ya se veía en General sigue viéndose.
        if (keepVisible && visible != null && _tabs.Contains(visible)) pane.Selected = visible;
        // Moverlas no cambia dónde se está trabajando, salvo que se hayan llevado al contexto activo.
        _activeGroup = target == _activeContext ? pane : AllGroups.Contains(keep) ? keep : PaneFor(_main);
        RemoveEmptyGroups();
        RefreshTabs();
        SaveSessions();
    }

    private void MoveToContext(TabEntry entry, WorkContext target) => MoveEntries(new List<TabEntry> { entry }, target);

    private void MoveGroupToContext(SessionGroup group, WorkContext target) => MoveEntries(MembersOf(group), target);

    /// <summary>Lleva una ventana a otro contexto: una flotante, entera; la principal, con sus pestañas a la principal del otro.</summary>
    private void MoveAreaToContext(GroupArea area, WorkContext target)
    {
        if (area.Context == target) return;
        if (area.IsMain)
        {
            MoveEntries(_tabs.Where(t => t.Group.Area == area).ToList(), target);
            return;
        }

        string name = area.Name;
        area.Context = target;
        if (_areas.Any(a => a != area && a.Context == target && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
            area.Name = FreeWindowName(target);
        SetShown(area, target == _activeContext);
        if (_activeGroup.Area == area && target != _activeContext) _activeGroup = PaneFor(_main);
        RefreshTabs();
        SaveSessions();
    }

    // ---------- Selector y menús (explorador de grupos) ----------

    /// <summary>Pide el nombre de un contexto (el actual, de partida); null si se cancela. (Las pruebas la sustituyen.)</summary>
    private Func<Window, string, string?> _askContextName = (owner, current) =>
        PromptDialog.Ask(owner, "Contexto", "Nombre del contexto:", current, maxLength: 40);

    /// <summary>Pregunta de sí o no antes de eliminar un contexto con pestañas. (Las pruebas la sustituyen.)</summary>
    private Func<Window, string, bool> _confirmContext = (owner, text) =>
        MessageBox.Show(owner, text, "Contexto", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Avisa de algo al elegir contextos. (Las pruebas la sustituyen.)</summary>
    private Action<Window, string> _tellContext = (owner, text) =>
        MessageBox.Show(owner, text, "Contexto", MessageBoxButton.OK, MessageBoxImage.Information);

    private bool _syncingContexts;

    private IEnumerable<TabEntry> TabsOf(WorkContext context) => _tabs.Where(t => t.Group.Area.Context == context);

    /// <summary>"Tema A  (3)  ▶ *": el nombre, cuántas pestañas tiene y si algo ejecuta (▶) o está sin guardar (*).</summary>
    private string ContextText(WorkContext context)
    {
        var tabs = TabsOf(context).ToList();
        return $"{context.Name}  ({tabs.Count})"
            + (tabs.Any(t => t.Tab.IsRunning) ? "  ▶" : "")
            + (tabs.Any(t => t.Tab.IsDirty && t.Tab.HasText) ? "  *" : "");
    }

    /// <summary>Rehace la lista de contextos y deja elegido el activo. Devuelve lo que muestra, para saber si cambió algo.</summary>
    private string RefreshContextSelector()
    {
        string signature = string.Join("|", _contexts.Select(c => $"{c.Id}/{ContextText(c)}/{c.Color}/{c == _activeContext}"));
        _syncingContexts = true;
        try
        {
            ContextCombo.Items.Clear();
            foreach (var context in _contexts)
            {
                var item = new ComboBoxItem { Content = ContextText(context), Tag = context };
                item.SetResourceReference(Control.ForegroundProperty, context.ColorKey);
                ContextCombo.Items.Add(item);
                if (context == _activeContext) ContextCombo.SelectedItem = item;
            }
        }
        finally
        {
            _syncingContexts = false;
        }
        return signature;
    }

    private void ContextCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingContexts || ContextCombo.SelectedItem is not ComboBoxItem { Tag: WorkContext context }) return;
        SwitchContext(context);
        RefreshGroupsView(force: true);
    }

    private void ContextMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = BuildContextMenu(_activeContext);
        menu.PlacementTarget = ContextMenuButton;
        menu.IsOpen = true;
    }

    private ContextMenu BuildContextMenu(WorkContext context)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Nuevo contexto...", () => NewContextAsk()));
        menu.Items.Add(Item("Cambiar nombre...", () => RenameContextAsk(context)));
        var colors = new MenuItem { Header = "Color" };
        for (int i = 0; i < SessionGroup.ColorNames.Length; i++)
        {
            int color = i;
            var item = Item(SessionGroup.ColorNames[i], () => { context.Color = color; UpdateChrome(); });
            item.Icon = ColorSwatch("Brush.Group" + color);
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
        menu.Items.Add(new Separator());
        var delete = Item("Eliminar el contexto", () => DeleteContextAsk(context));
        delete.IsEnabled = !context.IsDefault;
        delete.ToolTip = context.IsDefault ? "General siempre existe" : "Sus pestañas pasan a General";
        menu.Items.Add(delete);
        MenuIcons.Apply(menu);
        return menu;
    }

    /// <summary>Pide un nombre y crea el contexto; false si se cancela.</summary>
    private WorkContext? NewContextAsk(bool switchTo = true)
    {
        if (_askContextName(this, "") is not { } name) return null;
        var context = CreateContext(name);
        if (switchTo) SwitchContext(context);
        UpdateChrome();
        SaveSessions();
        return context;
    }

    private void RenameContextAsk(WorkContext context)
    {
        if (_askContextName(this, context.Name) is not { } name) return;
        if (!RenameContext(context, name))
            _tellContext(this, "El nombre está vacío o ya lo tiene otro contexto.");
    }

    private bool DeleteContextAsk(WorkContext context)
    {
        if (context.IsDefault) return false;
        int count = TabsOf(context).Count();
        var detail = count > 0
            ? $"\n\nSus {count} pestañas pasarán a {DefaultContext.Name}; sus ventanas se cierran."
            : "";
        if (!_confirmContext(this, $"¿Eliminar el contexto \"{context.Name}\"?{detail}"))
            return false;
        return DeleteContext(context);
    }

    /// <summary>Rellena un submenú con los contextos a los que se puede mover algo, y uno nuevo.</summary>
    private void FillContextsMenu(MenuItem menu, WorkContext? current, Action<WorkContext> move)
    {
        menu.Items.Clear();
        foreach (var context in _contexts.Where(c => c != current).ToList())
        {
            var item = Item(context.Name.Replace("_", "__"), () => move(context));
            item.Icon = ColorSwatch(context.ColorKey);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(Item("Contexto nuevo...", () =>
        {
            if (NewContextAsk(switchTo: false) is { } created) move(created);
        }));
    }
}
