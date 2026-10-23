using System.Windows;

namespace MySmdb;

/// <summary>Posición y tamaño guardados de una ventana, solo si siguen siendo utilizables.</summary>
public static class WindowPlacement
{
    /// <summary>Tamaño mínimo razonable: una ventana guardada más pequeña se trata como si no hubiera nada guardado.</summary>
    private const double MinWidth = 400, MinHeight = 300;

    /// <summary>Lo que tiene que quedar a la vista para poder agarrar la barra de título y moverla.</summary>
    private const double MinVisible = 100;

    /// <summary>
    /// Los límites guardados (izquierda, arriba, ancho, alto) si la ventana cabe en la pantalla actual y se ve lo
    /// bastante para poder moverla; si no (se desconectó un monitor, valores corruptos), null.
    /// </summary>
    /// <param name="screen">Área de todas las pantallas juntas (SystemParameters.VirtualScreen*).</param>
    public static Rect? Fit(double[]? bounds, Rect screen)
    {
        if (bounds is not { Length: 4 } || bounds.Any(v => double.IsNaN(v) || double.IsInfinity(v))) return null;
        var window = new Rect(bounds[0], bounds[1], bounds[2], bounds[3]);
        if (window.Width < MinWidth || window.Height < MinHeight) return null;

        // Más grande que la pantalla: se ajusta a ella.
        window.Width = Math.Min(window.Width, screen.Width);
        window.Height = Math.Min(window.Height, screen.Height);

        var visible = Rect.Intersect(window, screen);
        if (visible.IsEmpty || visible.Width < MinVisible || visible.Height < MinVisible) return null;
        // La barra de título no puede quedar por encima de la pantalla.
        if (window.Top < screen.Top) window.Y = screen.Top;
        return window;
    }
}
