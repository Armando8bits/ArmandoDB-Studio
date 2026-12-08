using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MySmdb;

/// <summary>
/// Grupos de sesión: crear, añadir y quitar pestañas, y la etiqueta de color que los muestra en la franja.
/// La pertenencia solo se cambia desde los menús (nunca arrastrando), para no perder una sesión sin querer.
/// </summary>
public partial class MainWindow
{
    private const string GroupDialogTitle = "Grupo de sesión";

    /// <summary>Lo que se arrastra al mover una etiqueta: el grupo y el panel donde están sus pestañas.</summary>
    private sealed class GroupDrag
    {
        public required SessionGroup Group { get; init; }
        public required TabGroup Pane { get; set; }
    }

    /// <summary>Cada cuánto se toca la conexión de los grupos libres, para que el servidor no la cierre.</summary>
    private readonly DispatcherTimer _keepAliveTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    /// <summary>Pregunta de sí o no antes de perder una sesión. (Las pruebas la sustituyen.)</summary>
    private Func<string, bool> _confirmSession = null!;

    /// <summary>Pregunta de sí o no antes de cerrar una vista duplicada con resultados. (Las pruebas la sustituyen.)</summary>
    private Func<string, bool> _confirmCloseCopy = null!;

    private void InitializeSessionGroups()
    {
        _confirmSession = text => MessageBox.Show(Current is { } tab ? OwnerOf(tab) : this, text, GroupDialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        _confirmCloseCopy = text => MessageBox.Show(Current is { } tab ? OwnerOf(tab) : this, text, "Vista duplicada", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        _keepAliveTimer.Tick += (_, _) =>
        {
            foreach (var group in SessionGroups()) group.Session.KeepAliveAsync().Watch("Mantener la sesión");
        };
        _keepAliveTimer.Start();
        Closed += (_, _) => _keepAliveTimer.Stop();
    }

    private List<SessionGroup> SessionGroups() => _tabs.Select(t => t.Tab.Group).OfType<SessionGroup>().Distinct().ToList();

    private List<TabEntry> MembersOf(SessionGroup group) => _tabs.Where(t => t.Tab.Group == group).ToList();

    private static string NameOf(QueryTab tab) => tab.Title + tab.ViewSuffix;

    // ---------- Pertenencia ----------

    /// <summary>Un grupo nuevo con la pestaña, que le aporta su sesión (con lo que ya tenga creado).</summary>
    private SessionGroup? CreateSessionGroup(TabEntry entry)
    {
        if (entry.Tab.IsOffline || entry.Tab.Group != null) return null;

        var used = SessionGroups().Select(g => g.Color).ToHashSet();
        int color = Enumerable.Range(0, SessionGroup.ColorNames.Length)
            .FirstOrDefault(c => !used.Contains(c), SessionGroups().Count % SessionGroup.ColorNames.Length);

        var group = NewSessionGroup(Guid.NewGuid().ToString("N")[..8], FreeGroupName(), color, entry.Tab.Session);
        Join(entry, group);
        return group;
    }

    /// <summary>El primer "Grupo N" que no esté en uso.</summary>
    private string FreeGroupName()
    {
        var names = SessionGroups().Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int number = 1;
        while (names.Contains($"Grupo {number}")) number++;
        return $"Grupo {number}";
    }

    private SessionGroup NewSessionGroup(string id, string name, int color, QuerySession session)
    {
        // Al quedar libre la sesión (quizá porque terminó una pestaña ya cerrada) cambian las demás del grupo.
        session.Released += UpdateChrome;
        return new SessionGroup { Id = id, Name = name, Color = color, Session = session };
    }

    private void AddToSessionGroup(TabEntry entry, SessionGroup group)
    {
        var tab = entry.Tab;
        if (tab.Group == group || tab.IsRunning || tab.Profile != group.Session.Profile) return;
        if (tab.Session.IsOpen && !_confirmSession(
                $"\"{NameOf(tab)}\" pasará a usar la sesión del grupo \"{group.Name}\": dejará de tener las tablas temporales " +
                "y las transacciones sin confirmar de su sesión actual.\n\n¿Continuar?"))
            return;
        Join(entry, group);
    }

    private void Join(TabEntry entry, SessionGroup group)
    {
        entry.Pinned = false;   // las pestañas agrupadas no se anclan
        // Va a continuación de las que el grupo ya tiene en su panel.
        if (_tabs.LastOrDefault(t => t != entry && t.Group == entry.Group && t.Tab.Group == group) is { } last)
        {
            _tabs.Remove(entry);
            _tabs.Insert(_tabs.IndexOf(last) + 1, entry);
        }
        entry.Tab.JoinGroup(group);
        group.Collapsed = false;
        GroupsChanged();
    }

    /// <summary>Devuelve una pestaña recién restaurada a su grupo, creándolo si es la primera que vuelve.</summary>
    private void RestoreMembership(TabEntry entry, SavedSessionGroup? saved, HashSet<SessionGroup> toCollapse)
    {
        // El archivo de sesiones puede estar editado o dañado: sin identificador no hay grupo; lo demás se repone.
        if (saved == null || string.IsNullOrEmpty(saved.Id) || entry.Tab.IsOffline) return;
        var group = SessionGroups().FirstOrDefault(g => g.Id == saved.Id && g.Session.Profile == entry.Tab.Profile)
            ?? NewSessionGroup(saved.Id, string.IsNullOrWhiteSpace(saved.Name) ? FreeGroupName() : saved.Name,
                Math.Clamp(saved.Color, 0, SessionGroup.ColorNames.Length - 1), entry.Tab.Session);
        entry.Pinned = false;
        entry.Tab.JoinGroup(group);
        if (saved.Collapsed) toCollapse.Add(group);
    }

    private void RemoveFromSessionGroup(TabEntry entry)
    {
        var tab = entry.Tab;
        if (tab.Group is not { } group || tab.IsRunning) return;
        // Si es la única, se lleva la sesión: no se pierde nada.
        if (group.Session.IsOpen && group.Session.Members.Count > 1 && !_confirmSession(
                $"\"{NameOf(tab)}\" recibirá una sesión nueva: dejará de ver las tablas temporales y las transacciones " +
                $"del grupo \"{group.Name}\".\n\n¿Continuar?"))
            return;
        tab.LeaveGroup();
        GroupsChanged();
    }

    /// <summary>Deshace el grupo. La sesión se queda en la pestaña actual si es del grupo, o en la primera.</summary>
    private void Ungroup(SessionGroup group)
    {
        var members = MembersOf(group);
        if (members.Count == 0 || group.Session.Owner != null) return;
        var keeper = ActiveEntry is { } active && members.Contains(active) ? active : members[0];
        if (group.Session.IsOpen && members.Count > 1 && !_confirmSession(
                $"La sesión del grupo (tablas temporales y transacciones) se queda en \"{NameOf(keeper.Tab)}\"; " +
                $"las demás pestañas recibirán una nueva.\n\n¿Desagrupar \"{group.Name}\"?"))
            return;
        // La que conserva la sesión sale la última, cuando ya no queda nadie más en ella.
        foreach (var entry in members.Where(m => m != keeper).Append(keeper)) entry.Tab.LeaveGroup();
        GroupsChanged();
    }

    /// <summary>Consulta nueva dentro del grupo, en el panel indicado.</summary>
    private void NewQueryInGroup(SessionGroup group, TabGroup pane)
    {
        _activeGroup = pane;
        var tab = AddTab(group.Session.Profile, group.Session.Database);
        Join(_tabs.First(t => t.Tab == tab), group);
    }

    private void RenameSessionGroup(SessionGroup group, Window owner)
    {
        if (PromptDialog.Ask(owner, GroupDialogTitle, "Nombre del grupo:", group.Name) is not { } name) return;
        group.Name = name;
        GroupsChanged();
    }

    private void CloseSessionGroup(SessionGroup group)
    {
        foreach (var entry in MembersOf(group))
            if (!CloseTab(entry)) break;
    }

    /// <summary>Tras cualquier cambio en los grupos: franjas, encabezados y lo guardado.</summary>
    private void GroupsChanged()
    {
        RefreshTabs();
        foreach (var entry in _tabs) UpdateHeader(entry);
        SaveSessions();
    }

    // ---------- Orden, plegado y arrastre ----------

    private static object? SharedOf(TabEntry entry) => entry.Tab.Group;
    private static object PaneOf(TabEntry entry) => entry.Group;
    /// <summary>De un grupo plegado: solo se ve la etiqueta.</summary>
    private static bool IsHidden(TabEntry entry) => entry.Tab.Group is { Collapsed: true };

    /// <summary>Reúne en cada panel las pestañas de cada grupo.</summary>
    private void NormalizeOrder()
    {
        var ordered = TabOrder.Contiguous(_tabs, SharedOf, PaneOf);
        _tabs.Clear();
        _tabs.AddRange(ordered);
    }

    /// <summary>
    /// La pestaña visible de cada panel no puede ser de un grupo plegado: se pasa a la más cercana que se vea y,
    /// si no queda ninguna, se despliega el grupo.
    /// </summary>
    private void EnsureSelectionVisible()
    {
        foreach (var pane in AllGroups.ToList())
        {
            if (pane.Selected is not { } selected || !IsHidden(selected)) continue;
            var order = VisualOrder(pane);
            int index = order.IndexOf(selected);
            pane.Selected = order.Skip(index + 1).FirstOrDefault(t => !IsHidden(t)) ?? order.Take(Math.Max(0, index)).LastOrDefault(t => !IsHidden(t));
            if (pane.Selected != null) continue;
            selected.Tab.Group!.Collapsed = false;
            pane.Selected = selected;
        }
    }

    /// <summary>Plegar no puede dejar ningún panel sin pestañas a la vista.</summary>
    private bool CanCollapse(SessionGroup group) => MembersOf(group).Select(m => m.Group).Distinct()
        .All(pane => _tabs.Any(t => t.Group == pane && t.Tab.Group != group && !IsHidden(t)));

    private void ToggleCollapsed(SessionGroup group)
    {
        if (!group.Collapsed && !CanCollapse(group)) return;
        group.Collapsed = !group.Collapsed;
        GroupsChanged();
        ActiveEntry?.Tab.FocusEditor();
    }

    private DragDropEffects DragTabOver(TabEntry source, TabEntry target, bool pastMiddle)
    {
        // Solo dentro de su misma franja (ancladas o normales), y sin sacar a nadie de su grupo.
        if (source.Pinned != target.Pinned || (source != target && !TabOrder.CanDrop(source, target, SharedOf, PaneOf)))
            return DragDropEffects.None;
        if (!TabOrder.DragTab(_tabs, source, target, pastMiddle, SharedOf, PaneOf)) return DragDropEffects.Move;

        if (source.Group == target.Group)
        {
            RebuildStrips(animate: true);
        }
        else
        {
            // Llega desde el otro panel de la vista dividida o desde otra ventana.
            MoveToGroup(source, target.Group);
            RemoveEmptyGroups();
            RefreshTabs(animate: true);
            SaveSessions();
        }
        return DragDropEffects.Move;
    }

    private List<TabEntry> BlockOf(GroupDrag drag) => _tabs.Where(t => t.Group == drag.Pane && t.Tab.Group == drag.Group).ToList();

    private DragDropEffects DragGroupOver(GroupDrag drag, TabEntry target, bool pastMiddle)
    {
        if (target.Pinned) return DragDropEffects.None;
        var block = BlockOf(drag);
        if (!TabOrder.DragBlock(_tabs, block, target, pastMiddle, SharedOf, PaneOf)) return DragDropEffects.Move;

        if (target.Group == drag.Pane) RebuildStrips(animate: true);
        else MoveBlock(drag, block, target.Group);
        return DragDropEffects.Move;
    }

    /// <summary>La etiqueta soltada en el hueco libre de otro panel: su bloque pasa al final de ese panel.</summary>
    private void MoveGroupToPane(GroupDrag drag, TabGroup pane)
    {
        if (drag.Pane == pane) return;
        var block = BlockOf(drag);
        if (block.Count == 0) return;
        _tabs.RemoveAll(block.Contains);
        _tabs.AddRange(block);
        MoveBlock(drag, block, pane);
    }

    private void MoveBlock(GroupDrag drag, List<TabEntry> block, TabGroup pane)
    {
        // La que se estaba viendo del bloque sigue siendo la visible al llegar.
        var seen = block.FirstOrDefault(t => t == drag.Pane.Selected) ?? block[0];
        foreach (var entry in block) MoveToGroup(entry, pane);
        pane.Selected = seen;
        drag.Pane = pane;
        RemoveEmptyGroups();
        RefreshTabs(animate: true);
        SaveSessions();
    }

    private string LabelText(SessionGroup group)
    {
        var members = MembersOf(group);
        return group.Name + (group.Collapsed ? $"  ▸ {members.Count}" : "") + (members.Any(m => m.Tab.IsRunning) ? " (ejecutando...)" : "");
    }

    private void UpdateGroupLabels()
    {
        foreach (var label in AllGroups.SelectMany(pane => pane.NormalStrip.Children.OfType<Border>()))
            if (label.Tag is SessionGroup group) ((TextBlock)label.Child).Text = LabelText(group);
    }

    // ---------- Menús y etiqueta ----------

    /// <summary>Opciones del submenú "Grupo de sesión" de una pestaña, según su situación en ese momento.</summary>
    private void FillSessionMenu(MenuItem menu, TabEntry entry)
    {
        menu.Items.Clear();
        var tab = entry.Tab;
        menu.IsEnabled = !tab.IsOffline;
        if (tab.IsOffline) return;

        if (tab.Group == null) menu.Items.Add(Item("Nuevo grupo con esta pestaña", () => CreateSessionGroup(entry)));
        foreach (var group in SessionGroups().Where(g => g != tab.Group && g.Session.Profile == tab.Profile))
        {
            var add = Item($"Añadir a \"{group.Name.Replace("_", "__")}\"", () => AddToSessionGroup(entry, group));
            add.IsEnabled = !tab.IsRunning;
            add.Icon = ColorSwatch(group.ColorKey);
            menu.Items.Add(add);
        }
        if (tab.Group != null)
        {
            var leave = Item("Quitar del grupo", () => RemoveFromSessionGroup(entry));
            leave.IsEnabled = !tab.IsRunning;
            menu.Items.Add(leave);
        }
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static Border ColorSwatch(string brushKey)
    {
        var swatch = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2) };
        swatch.SetResourceReference(Border.BackgroundProperty, brushKey);
        return swatch;
    }

    /// <summary>Opciones de un grupo, para su etiqueta y para el explorador de grupos.</summary>
    private ContextMenu BuildGroupMenu(SessionGroup group, Func<TabGroup> pane, Func<Window> owner)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Nueva consulta en el grupo", () => NewQueryInGroup(group, pane())));
        menu.Items.Add(Item("Cambiar nombre...", () => RenameSessionGroup(group, owner())));
        var colors = new MenuItem { Header = "Color" };
        for (int i = 0; i < SessionGroup.ColorNames.Length; i++)
        {
            int color = i;
            var item = Item(SessionGroup.ColorNames[i], () => { group.Color = color; GroupsChanged(); });
            item.Icon = ColorSwatch("Brush.Group" + color);
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
        var collapse = Item(group.Collapsed ? "Desplegar" : "Plegar", () => ToggleCollapsed(group));
        menu.Items.Add(collapse);
        var windows = new MenuItem { Header = "Mover el grupo a una ventana" };
        menu.Items.Add(windows);
        var contexts = new MenuItem { Header = "Mover el grupo a un contexto" };
        menu.Items.Add(contexts);
        menu.Items.Add(new Separator());
        var ungroup = Item("Desagrupar", () => Ungroup(group));
        menu.Items.Add(ungroup);
        menu.Items.Add(Item("Cerrar las pestañas del grupo", () => CloseSessionGroup(group)));
        menu.Opened += (_, _) =>
        {
            ungroup.IsEnabled = group.Session.Owner == null;
            collapse.IsEnabled = group.Collapsed || CanCollapse(group);
            collapse.Header = group.Collapsed ? "Desplegar" : "Plegar";
            FillWindowsMenu(windows, pane().Area, area => MoveGroupToArea(group, area));
            FillContextsMenu(contexts, pane().Area.Context, target => MoveGroupToContext(group, target));
        };
        MenuIcons.Apply(menu);
        return menu;
    }

    /// <summary>La etiqueta del grupo que va delante de sus pestañas en un panel.</summary>
    private Border CreateGroupLabel(SessionGroup group, TabGroup pane)
    {
        var text = new TextBlock { Text = LabelText(group), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.GroupText");
        var label = new Border
        {
            Child = text,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            Margin = new Thickness(3, 4, 3, 3),
            ToolTip = "",   // se escribe al mostrarlo: depende de cómo estén las pestañas en ese momento
            Tag = group,
            Cursor = Cursors.Hand,
        };
        label.SetResourceReference(Border.BackgroundProperty, group.ColorKey);

        label.ContextMenu = BuildGroupMenu(group, () => pane, () => GetWindow(label) ?? this);

        label.ToolTipOpening += (_, _) => label.ToolTip =
            $"Grupo de sesión \"{group.Name}\" ({group.Session.Profile.Name}).\nSus pestañas comparten tablas temporales, variables y transacciones.\n"
            + (group.Collapsed || CanCollapse(group) ? "Clic: plegar o desplegar." : "No se puede plegar: el panel se quedaría sin pestañas a la vista.")
            + " Clic derecho: más opciones.";

        // Un clic pliega o despliega; arrastrar mueve todas las pestañas del grupo.
        Point? pressed = null;
        label.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            pressed = e.GetPosition(this);
        };
        label.MouseLeftButtonUp += (_, _) =>
        {
            if (pressed == null) return;
            pressed = null;
            ToggleCollapsed(group);
        };
        label.MouseLeave += (_, _) => { if (Mouse.LeftButton != MouseButtonState.Pressed) pressed = null; };
        label.MouseMove += (_, e) =>
        {
            if (pressed is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(this) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressed = null;
            label.Opacity = 0.5;
            try
            {
                DragDrop.DoDragDrop(label, new DataObject(typeof(GroupDrag), new GroupDrag { Group = group, Pane = pane }), DragDropEffects.Move);
            }
            finally
            {
                label.Opacity = 1;
            }
        };
        return label;
    }
}
