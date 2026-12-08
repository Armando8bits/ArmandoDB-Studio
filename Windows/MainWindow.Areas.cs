using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace MySmdb;

/// <summary>
/// Ventanas: cómo se llama cada una, llevar pestañas o grupos enteros de una a otra (a una nueva o a una que ya
/// existe) y el nombre de las pestañas.
/// </summary>
public partial class MainWindow
{
    /// <summary>"Ventana 2", "Ventana 3"...: el primer número libre. La principal es la "Ventana principal".</summary>
    private string FreeWindowName(WorkContext? context = null)
    {
        var used = AreasOf(_areas, context ?? _activeContext).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int number = 2;
        while (used.Contains($"Ventana {number}")) number++;
        return $"Ventana {number}";
    }

    /// <summary>Si las ventanas nuevas se muestran. Solo las pruebas lo apagan: no deben abrir ventanas de verdad.</summary>
    private bool _showNewWindows = true;

    /// <summary>Un panel nuevo en una ventana nueva.</summary>
    private TabGroup NewFloatingPane()
    {
        var area = CreateFloatingArea();
        _areas.Add(area);
        var pane = CreateGroup(area);
        LayoutGroups(area);
        if (_showNewWindows) area.Window!.Show();
        return pane;
    }

    /// <summary>El panel de la ventana que se está usando (o el primero).</summary>
    private static TabGroup PaneFor(GroupArea area) =>
        area.ActiveGroup is { } last && area.Groups.Contains(last) ? last : area.Groups[0];

    private void BringToFront(GroupArea area)
    {
        if (area.Context is { } context && context != _activeContext) SwitchContext(context);
        if (area.IsMain) Activate();
        else area.Window?.Activate();
    }

    /// <summary>Lleva la pestaña a esa ventana; null es una ventana nueva.</summary>
    private void MoveToArea(TabEntry entry, GroupArea? target)
    {
        if (target == null)
        {
            FloatTab(entry);
            return;
        }
        if (entry.Group.Area == target || !_areas.Contains(target)) return;
        MoveEntry(entry, PaneFor(target));
        BringToFront(target);
    }

    /// <summary>
    /// Lleva todas las pestañas del grupo a esa ventana (null: una nueva), conservando su orden y su sesión. El grupo
    /// sigue siendo uno solo: sus pestañas comparten la conexión estén en la ventana que estén.
    /// </summary>
    private void MoveGroupToArea(SessionGroup group, GroupArea? target)
    {
        var members = MembersOf(group);
        if (members.Count == 0) return;
        if (target != null && (!_areas.Contains(target) || members.All(m => m.Group.Area == target))) return;

        var pane = target == null ? NewFloatingPane() : PaneFor(target);
        var seen = ActiveEntry is { } active && members.Contains(active) ? active : members[0];
        foreach (var member in members) MoveToGroup(member, pane);
        pane.Selected = seen;
        RemoveEmptyGroups();
        RefreshTabs();
        SaveSessions();
        BringToFront(pane.Area);
        seen.Tab.FocusEditor();
    }

    /// <summary>"Ventana 2  (Consulta1.sql)": la ventana y lo que muestra, para reconocerla en un menú.</summary>
    private string AreaLabel(GroupArea area)
    {
        var tab = VisibleTab(area);
        return (tab == null ? area.Name : $"{area.Name}  ({NameOf(tab)})").Replace("_", "__");
    }

    /// <summary>Rellena un submenú con las ventanas a las que se puede ir: una nueva y las demás que haya.</summary>
    private void FillWindowsMenu(MenuItem menu, GroupArea? current, Action<GroupArea?> move)
    {
        menu.Items.Clear();
        menu.Items.Add(Item("Ventana nueva", () => move(null)));
        foreach (var area in ActiveAreas.Where(a => a != current).ToList())
            menu.Items.Add(Item(AreaLabel(area), () => move(area)));
    }

    // ---------- Nombre de la pestaña ----------

    /// <summary>Pregunta el nombre nuevo de una pestaña (el actual, de partida); null si se cancela. (Las pruebas la sustituyen.)</summary>
    private Func<Window, string, string?> _askTabName = (owner, current) =>
        PromptDialog.Ask(owner, "Cambiar nombre de la pestaña", "Nombre (se propone al guardar el archivo):", current, maxLength: 60);

    private void RenameTab(TabEntry entry)
    {
        if (!entry.Tab.CanRename) return;
        if (_askTabName(GetWindow(entry.Header) ?? this, entry.Tab.Title) is { } name)
            SetTabName(entry, name);
    }

    private bool SetTabName(TabEntry entry, string name)
    {
        if (!entry.Tab.Rename(name)) return false;
        SaveSessions();
        return true;
    }

    /// <summary>El nombre de la pestaña como propuesta de archivo: sin los caracteres que Windows no admite.</summary>
    public static string SuggestedFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string name = string.Concat(title.Select(c => invalid.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (name.Length > 100) name = name[..100].TrimEnd('.', ' ');
        return name.Length == 0 ? "consulta" : name;
    }
}
