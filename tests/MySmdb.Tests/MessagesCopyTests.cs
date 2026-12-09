using System.Reflection;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace MySmdb.Tests;

/// <summary>Copiar texto del panel de mensajes.</summary>
[Collection("Ejecución de consultas")]
public class MessagesCopyTests
{
    private static TextEditor MessagesOf(QueryTab tab) =>
        (TextEditor)typeof(QueryTab).GetField("Messages", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(tab)!;

    [Fact]
    public void Con_texto_seleccionado_Copiar_esta_disponible_y_copia_solo_la_seleccion() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var tab = groups.NewTab();
        var messages = MessagesOf(tab);
        messages.Text = "Consulta OK (0.01 s)\nsegunda línea";
        messages.Select(9, 2);   // "OK"

        Assert.True(ApplicationCommands.Copy.CanExecute(null, messages.TextArea));
        ApplicationCommands.Copy.Execute(null, messages.TextArea);
        Assert.Equal("OK", ClipboardText());
        groups.CloseAll();
    });

    private static string ClipboardText()
    {
        for (int i = 0; ; i++)
        {
            try { return Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.COMException) when (i < 10) { Thread.Sleep(100); }
        }
    }
}

public class CopyKeyTests
{
    [Theory]
    [InlineData(Key.C, ModifierKeys.Control, true)]
    [InlineData(Key.Insert, ModifierKeys.Control, true)]
    [InlineData(Key.C, ModifierKeys.None, false)]
    [InlineData(Key.C, ModifierKeys.Control | ModifierKeys.Shift, false)]
    [InlineData(Key.Insert, ModifierKeys.Shift, false)]   // Mayús+Insert es pegar
    [InlineData(Key.X, ModifierKeys.Control, false)]
    public void Teclas_de_copiar(Key key, ModifierKeys modifiers, bool expected) =>
        Assert.Equal(expected, QueryTab.CopyKey(key, modifiers));
}
