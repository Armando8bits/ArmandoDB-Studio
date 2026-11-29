using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MySmdb;

/// <summary>
/// Mostrar u ocultar la barra de menú y la de herramientas. Con el menú oculto, Alt (o F10, o Alt + la letra de
/// un menú) lo enseña mientras se usa y vuelve a ocultarse al salir de él: así siempre se puede recuperar.
/// </summary>
public partial class MainWindow
{
    /// <summary>Alt o F10 se pulsó solo, con el menú oculto: si se suelta sin nada más en medio, se enseña.</summary>
    private bool _menuKeyAlone;

    private void InitializeBars()
    {
        ShowMenuItem.IsChecked = AppSettings.Current.ShowMenuBar;
        ShowToolBarItem.IsChecked = AppSettings.Current.ShowToolBar;
        ApplyBars();

        PreviewKeyUp += Window_PreviewKeyUp;
        MainMenu.IsKeyboardFocusWithinChanged += (_, _) => HideMenuWhenUnused();
        // Alt + arrastrar (selección en columna) o Alt+Tab no son una petición del menú.
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _menuKeyAlone = false), handledEventsToo: true);
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) => HideMenuWhenUnused()), handledEventsToo: true);
        Deactivated += (_, _) => _menuKeyAlone = false;
    }

    private void ApplyBars()
    {
        MainMenu.Visibility = AppSettings.Current.ShowMenuBar ? Visibility.Visible : Visibility.Collapsed;
        MainToolBar.Visibility = AppSettings.Current.ShowToolBar ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowBars_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ShowMenuBar = ShowMenuItem.IsChecked;
        AppSettings.Current.ShowToolBar = ShowToolBarItem.IsChecked;
        try { AppSettings.Current.Save(); } catch { }
        ApplyBars();
    }

    /// <summary>Teclas que enseñan el menú oculto. Devuelve true si la pulsación ya queda atendida.</summary>
    private bool HandleHiddenMenuKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // Solo en la ventana principal (las flotantes no tienen menú) y con el menú sin enseñar.
        bool hidden = ReferenceEquals(sender, this) && MainMenu.Visibility != Visibility.Visible;
        var modifiers = Keyboard.Modifiers;
        // AltGr llega como Ctrl+Alt: no cuenta.
        _menuKeyAlone = hidden && (key is Key.LeftAlt or Key.RightAlt && modifiers == ModifierKeys.Alt
                                   || key == Key.F10 && modifiers == ModifierKeys.None);
        if (!hidden || modifiers != ModifierKeys.Alt) return false;

        if (MenuFor(key) is not { } menu) return false;
        e.Handled = true;
        PeekMenu();
        menu.Focus();
        menu.IsSubmenuOpen = true;
        return true;
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!_menuKeyAlone || key is not (Key.LeftAlt or Key.RightAlt or Key.F10)) return;
        _menuKeyAlone = false;
        PeekMenu();
        // WPF entra en el menú al soltar la tecla; si no lo hiciera, se le da el foco para que no quede a la vista sin más.
        Dispatcher.BeginInvoke(() =>
        {
            if (!MainMenu.IsKeyboardFocusWithin) ((MenuItem)MainMenu.Items[0]).Focus();
        }, DispatcherPriority.Background);
    }

    /// <summary>El menú de primer nivel cuya letra subrayada es esa tecla ("_Archivo" es la A), o null.</summary>
    private MenuItem? MenuFor(Key key)
    {
        if (key is < Key.A or > Key.Z) return null;
        string access = "_" + key;
        return MainMenu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => m.Header is string header && header.Contains(access, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Enseña el menú oculto sin cambiar la preferencia.</summary>
    private void PeekMenu()
    {
        MainMenu.Visibility = Visibility.Visible;
        MainMenu.UpdateLayout();   // sin esto sus opciones aún no admiten el foco
    }

    /// <summary>Vuelve a ocultar el menú enseñado con Alt cuando ya no se está usando.</summary>
    private void HideMenuWhenUnused() => Dispatcher.BeginInvoke(() =>
    {
        // Con el botón del ratón aún pulsado no: al subir el contenido se seleccionaría texto sin querer.
        if (AppSettings.Current.ShowMenuBar || MainMenu.IsKeyboardFocusWithin || Mouse.LeftButton == MouseButtonState.Pressed
            || MainMenu.Items.OfType<MenuItem>().Any(m => m.IsSubmenuOpen))
            return;
        MainMenu.Visibility = Visibility.Collapsed;
    }, DispatcherPriority.Background);
}
