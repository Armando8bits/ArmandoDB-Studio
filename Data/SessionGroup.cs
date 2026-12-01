namespace MySmdb;

/// <summary>
/// Grupo de sesión: pestañas que comparten una conexión y, con ella, sus tablas temporales, variables,
/// transacciones y base actual. No confundir con los paneles de la vista dividida, que solo ordenan pestañas.
/// El grupo existe mientras alguna pestaña pertenezca a él.
/// </summary>
public sealed class SessionGroup
{
    /// <summary>Colores disponibles (recursos "Brush.Group0"...), con su nombre para el menú.</summary>
    public static readonly string[] ColorNames = { "Azul", "Rojo", "Verde", "Naranja", "Rosa", "Morado", "Turquesa", "Gris" };

    public required string Id { get; init; }
    public required string Name { get; set; }
    /// <summary>Índice en <see cref="ColorNames"/>.</summary>
    public int Color { get; set; }
    /// <summary>Plegado: se ve solo su etiqueta.</summary>
    public bool Collapsed { get; set; }
    public required QuerySession Session { get; init; }

    public string ColorKey => "Brush.Group" + Math.Clamp(Color, 0, ColorNames.Length - 1);
}
