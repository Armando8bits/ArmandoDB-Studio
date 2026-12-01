using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MySmdb.Tests;

/// <summary>Cómo se reparte el espacio de la ventana de conexión cuando el resultado de la prueba es largo.</summary>
public class ConnectionDialogTests
{
    private const string Version = "✔ Conexión correcta (35 ms).\nMicrosoft SQL Server 2019 (RTM-CU18) (KB5017593) - 15.0.4261.1 (X64) Sep 12 2022 15:14:50 Copyright (C) 2019 Microsoft Corporation Developer Edition";
    private static readonly string LongError = "✖ No se pudo conectar: " + string.Concat(Enumerable.Repeat("A network-related or instance-specific error occurred while establishing a connection. ", 8));

    private static T Ancestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T found) return found;
        throw new InvalidOperationException($"No hay {typeof(T).Name} sobre {element}.");
    }

    /// <summary>Muestra el diálogo con ese resultado, en el espacio útil de la ventana (su alto menos el marco), y mide.</summary>
    private static async Task<(double CheckBottom, double StatusTop, double StatusHeight, bool Scrolls)> Measure(string status, int typeIndex)
    {
        var dialog = new ConnectionDialog();
        ((ComboBox)dialog.FindName("TypeCombo")).SelectedIndex = typeIndex;
        typeof(ConnectionDialog).GetMethod("SetStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, new object?[] { status, false });
        var content = (FrameworkElement)dialog.Content;
        dialog.Content = null;
        var owner = Ui.HiddenOwner();
        try
        {
            owner.Width = dialog.Width;
            owner.Height = dialog.Height - 40;   // el marco y la barra de título
            owner.Content = content;
            await Ui.Settle();

            var remember = (CheckBox)dialog.FindName("RememberCheck");
            var line = (TextBlock)dialog.FindName("StatusLine");
            var statusArea = Ancestor<ScrollViewer>(line);
            double Top(FrameworkElement e) => e.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
            // Lo que tapa a la casilla: la parte del formulario que se ve y, debajo, el resultado.
            return (Top(remember) + remember.ActualHeight, Top(statusArea), statusArea.ActualHeight,
                Ancestor<ScrollViewer>(remember).ComputedVerticalScrollBarVisibility == Visibility.Visible);
        }
        finally
        {
            owner.Close();
        }
    }

    [Theory]
    [InlineData(0)]   // MySQL
    [InlineData(2)]   // SQL Server
    [InlineData(3)]   // Sybase
    public void Un_resultado_largo_no_tapa_la_casilla_de_recordar_contrasenas(int typeIndex) => Ui.Run(async () =>
    {
        var (_, _, shortHeight, _) = await Measure("✔ Conexión correcta (35 ms).", typeIndex);
        foreach (string text in new[] { Version, LongError })
        {
            var (checkBottom, statusTop, statusHeight, scrolls) = await Measure(text, typeIndex);

            Assert.Equal(shortHeight, statusHeight);          // el área de resultado no crece con el texto
            Assert.True(checkBottom <= statusTop, $"La casilla (hasta {checkBottom:0}) queda bajo el resultado (desde {statusTop:0}).");
            Assert.False(scrolls, "El formulario necesita desplazarse con el alto normal de la ventana.");
        }
    });

    [Fact]
    public void Un_resultado_muy_largo_se_desplaza_en_su_area_sin_perderse() => Ui.Run(async () =>
    {
        var dialog = new ConnectionDialog();
        typeof(ConnectionDialog).GetMethod("SetStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, new object?[] { LongError, false });
        var content = (FrameworkElement)dialog.Content;
        dialog.Content = null;
        var owner = Ui.HiddenOwner();
        try
        {
            owner.Width = dialog.Width;
            owner.Height = dialog.Height - 40;
            owner.Content = content;
            await Ui.Settle();

            var line = (TextBlock)dialog.FindName("StatusLine");
            var area = Ancestor<ScrollViewer>(line);
            Assert.True(line.ActualHeight > area.ActualHeight);                       // el texto no cabe...
            Assert.Equal(Visibility.Visible, area.ComputedVerticalScrollBarVisibility);   // ...y se puede leer entero desplazando
            Assert.StartsWith("✖ No se pudo conectar", line.Text);
        }
        finally
        {
            owner.Close();
        }
    });
}
