using System.Windows.Controls;
using System.Windows.Input;

namespace MySmdb.Tests;

/// <summary>Navegar entre pestañas con el teclado.</summary>
[Collection("Ejecución de consultas")]
public class TabKeyboardTests
{
    private const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift;

    [Theory]
    [InlineData(Key.Tab, ModifierKeys.Control, 1)]
    [InlineData(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, -1)]
    [InlineData(Key.PageDown, ModifierKeys.Control, 1)]
    [InlineData(Key.PageUp, ModifierKeys.Control, -1)]
    [InlineData(Key.Right, ModifierKeys.Control, 1)]
    [InlineData(Key.Left, ModifierKeys.Control, -1)]
    [InlineData(Key.Tab, ModifierKeys.None, null)]
    [InlineData(Key.PageDown, ModifierKeys.None, null)]
    [InlineData(Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift, null)]   // seleccionar en una cuadrícula
    [InlineData(Key.Right, ModifierKeys.Control | ModifierKeys.Shift, null)]
    [InlineData(Key.PageDown, ModifierKeys.Alt, null)]
    [InlineData(Key.Right, ModifierKeys.Control | ModifierKeys.Alt, null)]
    public void Combinaciones_de_navegacion(Key key, ModifierKeys modifiers, int? expected) => Ui.Run(() =>
        Assert.Equal(expected, MainWindow.TabNavigationStep(key, modifiers, new Button())));

    [Fact]
    public void Ctrl_flechas_se_dejan_al_texto_donde_se_escribe_pero_Ctrl_AvPag_no() => Ui.Run(() =>
    {
        foreach (object typing in new object[] { new TextBox(), new PasswordBox(), new ComboBox(), new ICSharpCode.AvalonEdit.TextEditor().TextArea })
        {
            Assert.Null(MainWindow.TabNavigationStep(Key.Right, Ctrl, typing));
            Assert.Null(MainWindow.TabNavigationStep(Key.Left, Ctrl, typing));
            Assert.Equal(1, MainWindow.TabNavigationStep(Key.PageDown, Ctrl, typing));
            Assert.Equal(-1, MainWindow.TabNavigationStep(Key.Tab, Ctrl | Shift, typing));
        }
        Assert.Equal(1, MainWindow.TabNavigationStep(Key.Right, Ctrl, null));
    });

    [Fact]
    public void Siguiente_y_anterior_dan_la_vuelta_en_el_panel() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var a = groups.NewTab(); var b = groups.NewTab(); var c = groups.NewTab();
        groups.Select(a);

        groups.Main.Call("SelectRelative", 1);  Assert.Same(b, groups.Main.Selected);
        groups.Main.Call("SelectRelative", 1);  Assert.Same(c, groups.Main.Selected);
        groups.Main.Call("SelectRelative", 1);  Assert.Same(a, groups.Main.Selected);
        groups.Main.Call("SelectRelative", -1); Assert.Same(c, groups.Main.Selected);
        groups.CloseAll();
    });
}
