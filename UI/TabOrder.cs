namespace MySmdb;

/// <summary>
/// Orden de las pestañas con grupos de sesión. La lista es única para todos los paneles; en cada panel, las
/// pestañas de un grupo van siempre seguidas. <c>group</c> da el grupo de sesión de una pestaña (null si está
/// suelta) y <c>pane</c> el panel donde se ve.
/// </summary>
public static class TabOrder
{
    /// <summary>La lista con las pestañas de cada grupo de un panel reunidas donde está la primera de ellas.</summary>
    public static List<T> Contiguous<T>(IReadOnlyList<T> tabs, Func<T, object?> group, Func<T, object> pane) where T : class
    {
        var result = new List<T>(tabs.Count);
        var done = new HashSet<(object, object)>();
        foreach (var tab in tabs)
        {
            if (group(tab) is not { } shared)
            {
                result.Add(tab);
                continue;
            }
            var where = pane(tab);
            if (done.Add((where, shared)))
                result.AddRange(tabs.Where(t => ReferenceEquals(group(t), shared) && ReferenceEquals(pane(t), where)));
        }
        return result;
    }

    /// <summary>¿Puede soltarse ahí? Una pestaña agrupada no sale de su grupo arrastrándola dentro de su panel.</summary>
    public static bool CanDrop<T>(T source, T target, Func<T, object?> group, Func<T, object> pane) where T : class =>
        group(source) is not { } shared || ReferenceEquals(shared, group(target)) || !ReferenceEquals(pane(source), pane(target));

    /// <summary>
    /// Arrastrar una pestaña sobre otra: recoloca la lista y devuelve true si cambió algo (o si la pestaña tiene
    /// que pasar al panel de la otra, cosa que hace quien llama). Dentro de un panel se intercambian al pasar de la
    /// mitad; una pestaña de fuera salta el grupo entero, sin quedar nunca en medio.
    /// </summary>
    public static bool DragTab<T>(List<T> tabs, T source, T target, bool pastMiddle, Func<T, object?> group, Func<T, object> pane) where T : class
    {
        if (ReferenceEquals(source, target) || !CanDrop(source, target, group, pane)) return false;
        object? own = group(source), other = group(target);
        if (own != null && ReferenceEquals(own, other)) return Place(tabs, new[] { source }, new[] { target }, pastMiddle, group, pane);

        // En otro panel que ya tiene pestañas de su grupo, va a continuación de ellas.
        if (own != null)
        {
            var mates = tabs.Where(t => ReferenceEquals(group(t), own) && ReferenceEquals(pane(t), pane(target))).ToList();
            if (mates.Count > 0)
            {
                tabs.Remove(source);
                tabs.Insert(tabs.IndexOf(mates[^1]) + 1, source);
                return true;
            }
        }
        return Place(tabs, new[] { source }, BlockOf(tabs, target, group, pane), pastMiddle, group, pane);
    }

    /// <summary>Arrastrar la etiqueta de un grupo: sus pestañas de ese panel se mueven juntas.</summary>
    public static bool DragBlock<T>(List<T> tabs, IReadOnlyList<T> block, T target, bool pastMiddle, Func<T, object?> group, Func<T, object> pane) where T : class
    {
        if (block.Count == 0 || block.Contains(target)) return false;
        return Place(tabs, block, BlockOf(tabs, target, group, pane), pastMiddle, group, pane);
    }

    /// <summary>La pestaña, o todas las de su grupo en su panel.</summary>
    private static IReadOnlyList<T> BlockOf<T>(List<T> tabs, T tab, Func<T, object?> group, Func<T, object> pane) where T : class =>
        group(tab) is { } shared
            ? tabs.Where(t => ReferenceEquals(group(t), shared) && ReferenceEquals(pane(t), pane(tab))).ToList()
            : new[] { tab };

    private static bool Place<T>(List<T> tabs, IReadOnlyList<T> moved, IReadOnlyList<T> over, bool pastMiddle,
        Func<T, object?> group, Func<T, object> pane) where T : class
    {
        bool after = pastMiddle;
        if (ReferenceEquals(pane(moved[0]), pane(over[0])))
        {
            // Hacia la derecha hay que pasar de la mitad; hacia la izquierda, quedarse antes de ella.
            after = tabs.IndexOf(moved[0]) < tabs.IndexOf(over[0]);
            if (after != pastMiddle) return false;
        }
        var items = moved.ToList();
        tabs.RemoveAll(items.Contains);
        tabs.InsertRange(after ? tabs.IndexOf(over[^1]) + 1 : tabs.IndexOf(over[0]), items);
        return true;
    }
}
