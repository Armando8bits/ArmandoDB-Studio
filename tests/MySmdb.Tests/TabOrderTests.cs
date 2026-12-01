namespace MySmdb.Tests;

/// <summary>Orden de las pestañas con grupos de sesión: siempre seguidas dentro de su panel, y adónde va lo arrastrado.</summary>
public class TabOrderTests
{
    /// <summary>"a1" es la pestaña a1; la letra mayúscula inicial de <paramref name="Group"/> es su grupo.</summary>
    private sealed record Tab(string Name, string? Group = null, string Pane = "izq");

    private static readonly Func<Tab, object?> GroupOf = t => t.Group;
    private static readonly Func<Tab, object> PaneOf = t => t.Pane;

    /// <summary>"a b:G c" son tres pestañas; ":G" es su grupo y "@der" el panel.</summary>
    private static List<Tab> Tabs(string spec) => spec.Split(' ').Select(item =>
    {
        var at = item.Split('@');
        var parts = at[0].Split(':');
        return new Tab(parts[0], parts.Length > 1 ? string.Intern(parts[1]) : null, string.Intern(at.Length > 1 ? at[1] : "izq"));
    }).ToList();

    private static string Names(IEnumerable<Tab> tabs) => string.Join(" ", tabs.Select(t => t.Name));
    private static Tab Named(List<Tab> tabs, string name) => tabs.Single(t => t.Name == name);

    [Theory]
    [InlineData("a:G b c:G d", "a c b d")]
    [InlineData("a b:G c:H d:G e:H", "a b d c e")]
    [InlineData("a b c", "a b c")]
    [InlineData("a:G b c:G@der d:G", "a d b c")]                    // en otro panel es otro bloque
    public void Las_de_un_grupo_se_reunen_donde_esta_la_primera(string before, string after) =>
        Assert.Equal(after, Names(TabOrder.Contiguous(Tabs(before), GroupOf, PaneOf)));

    [Theory]
    // Sueltas: se intercambian al pasar de la mitad.
    [InlineData("a b c", "a", "b", true, "b a c")]
    [InlineData("a b c", "a", "b", false, "a b c")]
    [InlineData("a b c", "c", "b", false, "a c b")]
    // Una suelta salta el grupo entero, en los dos sentidos.
    [InlineData("a b:G c:G d", "a", "b", true, "b c a d")]
    [InlineData("a b:G c:G d", "d", "c", false, "a d b c")]
    [InlineData("a b:G c:G d", "a", "c", false, "a b c d")]
    // Dentro de su grupo se reordena.
    [InlineData("a:G b:G c:G", "a", "c", true, "b c a")]
    // Una agrupada no sale de su grupo dentro del panel.
    [InlineData("a:G b:G c", "a", "c", true, "a b c")]
    [InlineData("a:G b:H", "a", "b", true, "a b")]
    public void Arrastrar_una_pestana(string before, string source, string target, bool pastMiddle, string after)
    {
        var tabs = Tabs(before);
        bool moved = TabOrder.DragTab(tabs, Named(tabs, source), Named(tabs, target), pastMiddle, GroupOf, PaneOf);
        Assert.Equal(after, Names(tabs));
        Assert.Equal(before.Replace(":G", "").Replace(":H", "") != after, moved);
    }

    [Theory]
    [InlineData("a:G b@der c@der", "a", "b", false, "a b c")]
    [InlineData("a@der b c", "a", "c", true, "b c a")]
    // En el otro panel ya hay de su grupo: va con ellas, se suelte donde se suelte.
    [InlineData("a:G b:G@der c@der", "a", "c", true, "b a c")]
    public void Arrastrar_a_otro_panel(string before, string source, string target, bool pastMiddle, string after)
    {
        var tabs = Tabs(before);
        Assert.True(TabOrder.DragTab(tabs, Named(tabs, source), Named(tabs, target), pastMiddle, GroupOf, PaneOf));
        Assert.Equal(after, Names(tabs));
    }

    /// <summary>
    /// Miles de arrastres al azar: pase lo que pase, no se pierde ni se duplica ninguna pestaña y las de cada
    /// grupo siguen juntas en su panel. Semilla fija: un fallo se puede repetir.
    /// </summary>
    [Fact]
    public void Arrastres_al_azar_no_pierden_pestanas_ni_separan_grupos()
    {
        var random = new Random(20261130);
        string?[] shared = { null, null, "G", "H", "I" };
        string[] panes = { "izq", "der" };
        for (int round = 0; round < 500; round++)
        {
            var tabs = Enumerable.Range(0, random.Next(1, 12))
                .Select(i => new Tab("t" + i, shared[random.Next(shared.Length)], panes[random.Next(panes.Length)])).ToList();
            tabs = TabOrder.Contiguous(tabs, GroupOf, PaneOf);
            var names = tabs.Select(t => t.Name).Order().ToList();

            for (int step = 0; step < 40; step++)
            {
                var source = tabs[random.Next(tabs.Count)];
                var target = tabs[random.Next(tabs.Count)];
                bool pastMiddle = random.Next(2) == 0, dragLabel = source.Group != null && random.Next(3) == 0;
                var before = tabs.ToList();
                var block = dragLabel ? tabs.Where(t => t.Group == source.Group && t.Pane == source.Pane).ToList() : new List<Tab> { source };

                bool moved = dragLabel
                    ? TabOrder.DragBlock(tabs, block, target, pastMiddle, GroupOf, PaneOf)
                    : TabOrder.DragTab(tabs, source, target, pastMiddle, GroupOf, PaneOf);
                string what = $"ronda {round}, paso {step}: {source} sobre {target} ({(dragLabel ? "etiqueta" : "pestaña")}, {pastMiddle})\n{string.Join(", ", before)}";

                Assert.True(names.SequenceEqual(tabs.Select(t => t.Name).Order()), "Se perdió o duplicó una pestaña. " + what);
                if (!moved) Assert.True(before.SequenceEqual(tabs), "Dijo que no movió nada y cambió el orden. " + what);

                // Lo que hace la ventana: pasar lo arrastrado al panel de destino y reunir los grupos.
                if (moved && source.Pane != target.Pane)
                    foreach (var item in block) tabs[tabs.IndexOf(item)] = item with { Pane = target.Pane };
                else if (moved)
                    Assert.True(TabOrder.Contiguous(tabs, GroupOf, PaneOf).SequenceEqual(tabs), "Un grupo quedó partido. " + what);
                tabs = TabOrder.Contiguous(tabs, GroupOf, PaneOf);
            }
        }
    }

    [Fact]
    public void Sin_pestanas_o_sin_bloque_no_hace_nada()
    {
        Assert.Empty(TabOrder.Contiguous(new List<Tab>(), GroupOf, PaneOf));
        var tabs = Tabs("a b");
        Assert.False(TabOrder.DragBlock(tabs, new List<Tab>(), tabs[0], true, GroupOf, PaneOf));
        Assert.Equal("a b", Names(tabs));
    }

    [Theory]
    [InlineData("a:G b:G c d", "c", true, "c a b d")]
    [InlineData("a:G b:G c d", "d", true, "c d a b")]
    [InlineData("a b:H c:H d:G e:G", "c", false, "a d e b c")]       // salta el otro grupo entero
    [InlineData("a:G b:G c d", "c", false, "a b c d")]               // sin pasar de la mitad no se mueve
    [InlineData("a:G b:G c d", "b", true, "a b c d")]                // sobre sí mismo
    public void Arrastrar_la_etiqueta_mueve_el_grupo_entero(string before, string target, bool pastMiddle, string after)
    {
        var tabs = Tabs(before);
        var block = tabs.Where(t => t.Group == "G").ToList();
        TabOrder.DragBlock(tabs, block, Named(tabs, target), pastMiddle, GroupOf, PaneOf);
        Assert.Equal(after, Names(tabs));
    }
}
