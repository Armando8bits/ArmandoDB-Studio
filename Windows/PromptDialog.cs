using System.Windows;
using System.Windows.Controls;

namespace MySmdb;

/// <summary>Pide un texto corto (un nombre).</summary>
public class PromptDialog : Window
{
    private readonly TextBox _text;

    private PromptDialog(Window owner, string title, string label, string value, int maxLength)
    {
        Owner = owner;
        Title = title;
        Width = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _text = new TextBox { Text = value, MaxLength = maxLength };

        var accept = new Button { Content = "Aceptar", Width = 90, Padding = new Thickness(0, 4, 0, 4), IsDefault = true };
        accept.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "Cancelar", Width = 90, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(_text);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) =>
        {
            _text.Focus();
            _text.SelectAll();
        };
    }

    /// <summary>El texto escrito, sin espacios en los extremos; null si se canceló o se dejó vacío.</summary>
    public static string? Ask(Window owner, string title, string label, string value, int maxLength = 40)
    {
        var dialog = new PromptDialog(owner, title, label, value, maxLength);
        if (dialog.ShowDialog() != true) return null;
        string text = dialog._text.Text.Trim();
        return text.Length > 0 ? text : null;
    }
}
