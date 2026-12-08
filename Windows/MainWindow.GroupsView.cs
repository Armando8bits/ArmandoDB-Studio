using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MySmdb;

/// <summary>
/// El explorador de grupos: en la pestaña "Grupos" del panel izquierdo, cada ventana con sus grupos de sesión y las
/// pestañas de cada uno, y las sueltas aparte. Con doble clic se va a una pestaña; los menús de clic derecho ofrecen
/// lo mismo que en las pestañas y en las etiquetas, y llevar pestañas o grupos enteros a otra ventana.
/// </summary>
public partial class MainWindow
{
    /// <summary>Nodos que se plegaron a mano en el explorador de grupos; los demás se ven desplegados.</summary>
    private readonly HashSet<string> _foldedNodes = new();

    /// <summary>Lo que hay dibujado, para no rehacer el árbol (y perder el desplazamiento) si nada cambió.</summary>
    private string _groupsSignature = "";

    private void InitializeGroupsView()
    {
        // Doble clic en un elemento (o Intro): ir a su pestaña. La flecha de plegar y desplegar conserva su función.
        GroupsTree.PreviewMouseLeftButtonDown += (_, e) => e.Handled |= TreeClicked(e.OriginalSource, e.ClickCount);
        GroupsTree.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && GroupsTree.SelectedItem is TreeViewItem item && OpenNode(item)) e.Handled = true;
        };
        // El clic derecho no selecciona en un árbol: sin esto el menú saldría sobre el elemento anterior.
        GroupsTree.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (ItemAt(e.OriginalSource) is not { } item) return;
            item.IsSelected = true;
            item.Focus();
        };
    }

    /// <summary>Clic en el árbol: con doble clic sobre un elemento (no sobre su flecha) va a su pestaña. true si lo atendió.</summary>
    private bool TreeClicked(object? source, int clickCount) =>
        clickCount == 2 && !IsExpander(source) && ItemAt(source) is { } item && OpenNode(item);

    /// <summary>¿Es la flecha que pliega o despliega un nodo? (Está dentro de un botón de la plantilla del elemento.)</summary>
    private static bool IsExpander(object? source)
    {
        for (var element = source as DependencyObject; element != null;
             element = element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is System.Windows.Controls.Primitives.ToggleButton) return true;
        return false;
    }

    /// <summary>
    /// "Ir a la pestaña" desde cualquier nodo: la pestaña misma; de una ventana o un grupo, la que se está viendo en él
    /// (la actual si está entre sus pestañas, si no la visible de su panel, si no la primera). false si no tiene ninguna.
    /// </summary>
    private bool OpenNode(TreeViewItem item)
    {
        var entry = item.Tag as TabEntry;
        if (entry == null)
        {
            var tabs = DescendantTabs(item).ToList();
            entry = tabs.FirstOrDefault(t => t == ActiveEntry) ?? tabs.FirstOrDefault(t => t.Group.Selected == t) ?? tabs.FirstOrDefault();
        }
        if (entry == null) return false;
        GoTo(entry);
        return true;
    }

    private static IEnumerable<TabEntry> DescendantTabs(TreeViewItem item) =>
        item.Items.OfType<TreeViewItem>().SelectMany(child => child.Tag is TabEntry tab ? new[] { tab } : DescendantTabs(child));

    /// <summary>El nodo del árbol (el más interno) que contiene al elemento, sea cual sea su nivel.</summary>
    private static TreeViewItem? ItemAt(object? source)
    {
        for (var element = source as DependencyObject; element != null;
             element = element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is TreeViewItem item) return item;
        return null;
    }

    private void LeftTab_Click(object sender, RoutedEventArgs e) => ShowLeftTab(sender == GroupsTabButton);

    /// <summary>Alterna el panel izquierdo entre el explorador de objetos y el de grupos.</summary>
    private void ShowLeftTab(bool groups)
    {
        ObjectsTabButton.IsChecked = !groups;
        GroupsTabButton.IsChecked = groups;
        ObjectsView.Visibility = groups ? Visibility.Collapsed : Visibility.Visible;
        GroupsView.Visibility = groups ? Visibility.Visible : Visibility.Collapsed;
        if (groups) RefreshGroupsView(force: true);
    }

    /// <summary>Ir a una pestaña, en la ventana que esté. Si su grupo estaba plegado, se despliega.</summary>
    private void GoTo(TabEntry entry)
    {
        Select(entry);
        BringToFront(entry.Group.Area);
        entry.Tab.FocusEditor();
    }

    private string TabText(TabEntry entry)
    {
        var tab = entry.Tab;
        return $"{NameOf(tab)}{(tab.IsDirty ? "*" : "")}  ·  {TargetLabel(tab)}{(tab.IsRunning ? "  ▶ ejecutando..." : "")}";
    }

    private static string GroupText(SessionGroup group, List<TabEntry> members) =>
        $"{group.Name}  ({members.Count}){(group.Collapsed ? " · plegado" : "")}{(members.Any(m => m.Tab.IsRunning) ? "  ▶" : "")}";

    /// <summary>Rehace el árbol si algo de lo que muestra cambió. No hace nada mientras la pestaña no se ve.</summary>
    private void RefreshGroupsView(bool force = false)
    {
        if (GroupsView.Visibility != Visibility.Visible) return;

        var current = ActiveEntry;
        string contexts = RefreshContextSelector();
        var windows = ActiveAreas.Select(area => (Area: area, Tabs: _tabs.Where(t => t.Group.Area == area).ToList())).ToList();
        string signature = contexts + "\n" + string.Join("\n", windows.Select(w => $"w|{w.Area.Name}|" + string.Join("|", w.Tabs.Select(t =>
            $"{t.Tab.Group?.Id}/{t.Tab.Group?.Name}/{t.Tab.Group?.Color}/{t.Tab.Group?.Collapsed}/{TabText(t)}/{t == current}"))));
        if (!force && signature == _groupsSignature) return;
        _groupsSignature = signature;

        GroupsTree.Items.Clear();
        foreach (var (area, tabs) in windows)
        {
            var windowItem = GroupNode($"w:{area.Name}", Header(area.Name, bold: true), area);
            windowItem.ContextMenu = WindowNodeMenu(area);
            var groups = tabs.Select(t => t.Tab.Group).OfType<SessionGroup>().Distinct().ToList();
            foreach (var group in groups)
            {
                var members = tabs.Where(t => t.Tab.Group == group).ToList();
                var groupItem = GroupNode($"g:{area.Name}:{group.Id}", Header(GroupText(group, members), colorKey: group.ColorKey), group);
                groupItem.ContextMenu = BuildGroupMenu(group, () => PaneFor(area), () => this);
                foreach (var entry in members) groupItem.Items.Add(TabNode(entry, current));
                windowItem.Items.Add(groupItem);
            }

            // Con grupos, las sueltas van en su propio nodo; sin ellos, directamente bajo la ventana.
            var loose = tabs.Where(t => t.Tab.Group == null).ToList();
            var parent = windowItem;
            if (groups.Count > 0 && loose.Count > 0)
            {
                parent = GroupNode($"l:{area.Name}", Header("Sin grupo"), null);
                windowItem.Items.Add(parent);
            }
            foreach (var entry in loose) parent.Items.Add(TabNode(entry, current));
            GroupsTree.Items.Add(windowItem);
        }
    }

    private TreeViewItem GroupNode(string key, object header, object? tag)
    {
        var item = new TreeViewItem { Header = header, Tag = tag, IsExpanded = !_foldedNodes.Contains(key) };
        // Solo las del propio nodo: Expanded y Collapsed suben desde los hijos.
        item.Expanded += (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) _foldedNodes.Remove(key); };
        item.Collapsed += (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) _foldedNodes.Add(key); };
        return item;
    }

    private TreeViewItem TabNode(TabEntry entry, TabEntry? current)
    {
        var item = new TreeViewItem { Header = Header(TabText(entry)), Tag = entry, IsSelected = entry == current };
        item.ToolTip = $"{entry.Tab.FilePath ?? entry.Tab.Title}\n{entry.Tab.Profile.Name}\nDoble clic para ir a la pestaña";
        item.ContextMenu = TabNodeMenu(entry);
        return item;
    }

    private static StackPanel Header(string text, bool bold = false, string? colorKey = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        if (colorKey != null)
        {
            var swatch = ColorSwatch(colorKey);
            swatch.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(swatch);
        }
        panel.Children.Add(new TextBlock { Text = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private ContextMenu TabNodeMenu(TabEntry entry)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Ir a la pestaña", () => GoTo(entry)));
        var rename = Item("Cambiar nombre...", () => RenameTab(entry));
        menu.Items.Add(rename);
        var session = new MenuItem { Header = "Grupo de sesión" };
        var windows = new MenuItem { Header = "Mover a una ventana" };
        var contexts = new MenuItem { Header = "Mover a un contexto" };
        menu.Items.Add(new Separator());
        menu.Items.Add(session);
        menu.Items.Add(windows);
        menu.Items.Add(contexts);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Cerrar", () => CloseTab(entry)));
        menu.Opened += (_, _) =>
        {
            rename.IsEnabled = entry.Tab.CanRename;
            FillSessionMenu(session, entry);
            FillWindowsMenu(windows, entry.Group.Area, area => MoveToArea(entry, area));
            FillContextsMenu(contexts, entry.Group.Area.Context, target => MoveToContext(entry, target));
        };
        MenuIcons.Apply(menu);
        return menu;
    }

    private ContextMenu WindowNodeMenu(GroupArea area)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Traer al frente", () => BringToFront(area)));
        var contexts = new MenuItem { Header = "Mover a un contexto" };
        menu.Items.Add(contexts);
        menu.Opened += (_, _) => FillContextsMenu(contexts, area.Context, target => MoveAreaToContext(area, target));
        MenuIcons.Apply(menu);
        return menu;
    }
}
