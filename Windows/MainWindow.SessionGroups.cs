using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MySmdb;

/// <summary>
/// Grupos de sesión: crear, añadir y quitar pestañas, y la etiqueta de color que los muestra en la franja.
/// La pertenencia solo se cambia desde los menús (nunca arrastrando), para no perder una sesión sin querer.
/// </summary>
public partial class MainWindow
{
    private const string GroupDialogTitle = "Grupo de sesión";

    /// <summary>Cada cuánto se toca la conexión de los grupos libres, para que el servidor no la cierre.</summary>
    private readonly DispatcherTimer _keepAliveTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    /// <summary>Pregunta de sí o no antes de perder una sesión. (Las pruebas la sustituyen.)</summary>
    private Func<string, bool> _confirmSession = null!;

    private void InitializeSessionGroups()
    {
        _confirmSession = text => MessageBox.Show(this, text, GroupDialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Warning,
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

        var names = SessionGroups().Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int number = 1;
        while (names.Contains($"Grupo {number}")) number++;
        var used = SessionGroups().Select(g => g.Color).ToHashSet();
        int color = Enumerable.Range(0, SessionGroup.ColorNames.Length).FirstOrDefault(c => !used.Contains(c), (number - 1) % SessionGroup.ColorNames.Length);

        var group = NewSessionGroup(Guid.NewGuid().ToString("N")[..8], $"Grupo {number}", color, entry.Tab.Session);
        Join(entry, group);
        return group;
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
        entry.Tab.JoinGroup(group);
        group.Collapsed = false;
        GroupsChanged();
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

    /// <summary>La etiqueta del grupo que va delante de sus pestañas en un panel.</summary>
    private Border CreateGroupLabel(SessionGroup group, TabGroup pane)
    {
        var text = new TextBlock { Text = group.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.GroupText");
        var label = new Border
        {
            Child = text,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            Margin = new Thickness(3, 4, 3, 3),
            ToolTip = $"Grupo de sesión \"{group.Name}\" ({group.Session.Profile.Name}).\nSus pestañas comparten tablas temporales, variables y transacciones.",
            Tag = group,
        };
        label.SetResourceReference(Border.BackgroundProperty, group.ColorKey);

        var menu = new ContextMenu();
        menu.Items.Add(Item("Nueva consulta en el grupo", () => NewQueryInGroup(group, pane)));
        menu.Items.Add(Item("Cambiar nombre...", () => RenameSessionGroup(group, GetWindow(label) ?? this)));
        var colors = new MenuItem { Header = "Color" };
        for (int i = 0; i < SessionGroup.ColorNames.Length; i++)
        {
            int color = i;
            var item = Item(SessionGroup.ColorNames[i], () => { group.Color = color; GroupsChanged(); });
            item.Icon = ColorSwatch("Brush.Group" + color);
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);
        menu.Items.Add(new Separator());
        var ungroup = Item("Desagrupar", () => Ungroup(group));
        menu.Items.Add(ungroup);
        menu.Items.Add(Item("Cerrar las pestañas del grupo", () => CloseSessionGroup(group)));
        menu.Opened += (_, _) => ungroup.IsEnabled = group.Session.Owner == null;
        MenuIcons.Apply(menu);
        label.ContextMenu = menu;
        return label;
    }
}
