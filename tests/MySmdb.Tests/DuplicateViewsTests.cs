using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>"Duplicar vista" y volver a "Un solo panel": la copia sobra, salvo que tenga resultados que el usuario quiera conservar.</summary>
[Collection("Ejecución de consultas")]
public class DuplicateViewsTests
{
    private const string Setup = "CREATE TEMP TABLE marca (n INTEGER); INSERT INTO marca VALUES (7);";

    private static QueryTab Duplicate(Groups groups, QueryTab source)
    {
        groups.Main.Call("DuplicateView", groups.Entry(source), true);
        return groups.Main.Selected!;
    }

    private static void Unsplit(Groups groups) => groups.Main.Call("Unsplit");

    [Fact]
    public void Una_copia_sin_resultados_se_cierra_sin_preguntar_y_queda_una_sola_vista() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        original.SqlEditor.Document.Insert(0, "SELECT 1;");
        var copy = Duplicate(groups, original);
        Assert.Equal(2, original.Script.Views.Count);

        Unsplit(groups);

        Assert.Equal(new[] { original }, groups.Main.Tabs);
        Assert.Single(original.Script.Views);
        Assert.Equal("SELECT 1;", original.SqlEditor.Text);       // el texto no se pierde: es el mismo script
        Assert.True(original.IsDirty);                             // y sigue pendiente de guardar, sin haber preguntado nada
        Assert.Same(original, groups.Main.Selected);
        Assert.Empty(groups.Questions);
        Assert.Equal("", original.ViewSuffix);                     // ya no hace falta distinguir ":1" de ":2"
        groups.CloseAll();
    });

    [Fact]
    public void Una_copia_con_resultados_pregunta_y_si_se_dice_que_no_se_queda() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        var copy = Duplicate(groups, original);
        Assert.Equal(Ok, await Run(copy, "SELECT 1 AS uno;"));
        Assert.True(copy.HasResults);
        groups.Answer = false;

        Unsplit(groups);

        Assert.Contains("resultados", Assert.Single(groups.Questions));
        Assert.Contains(copy.ViewSuffix, groups.Questions[0]);      // dice de qué copia habla
        Assert.Equal(2, groups.Main.Tabs.Count);                   // se queda como pestaña normal
        Assert.True(groups.Main.Tabs.All(t => groups.Main.WindowOf(t) == "Ventana principal"));
        Assert.Equal(1, copy.RowCount);                            // con sus resultados intactos
        groups.CloseAll();
    });

    [Fact]
    public void Una_copia_con_resultados_se_cierra_si_se_dice_que_si_y_la_original_conserva_los_suyos() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        Assert.Equal(Ok, await Run(original, "SELECT 5 AS cinco;"));
        var copy = Duplicate(groups, original);
        Assert.Equal(Ok, await Run(copy, "SELECT 1 AS uno;"));
        groups.Answer = true;

        Unsplit(groups);

        Assert.Equal(new[] { original }, groups.Main.Tabs);
        Assert.Single(groups.Questions);
        Assert.Equal(1, original.RowCount);
        Assert.Equal(5L, FirstCell(original));   // la original sigue mostrando lo suyo
        groups.CloseAll();
    });

    [Fact]
    public void Una_copia_que_esta_ejecutando_no_se_cierra_ni_se_pregunta() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        var copy = Duplicate(groups, original);
        var running = await Start(copy);

        Unsplit(groups);

        Assert.True(copy.IsRunning);
        Assert.Equal(2, groups.Main.Tabs.Count);
        Assert.Empty(groups.Questions);
        copy.Cancel();
        await running;
        groups.CloseAll();
    });

    [Fact]
    public void Las_pestanas_que_no_son_copias_pasan_al_panel_que_queda_sin_cerrarse() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(), c = groups.NewTab();
        groups.Select(c);
        groups.Main.Call("SplitToward", true, true);       // c a la derecha; a y b a la izquierda
        Assert.Equal(3, groups.Main.Tabs.Count);

        Unsplit(groups);

        Assert.Equal(new[] { a, b, c }, groups.Main.Tabs.OrderBy(t => t.Title));
        Assert.Equal(3, groups.Main.Tabs.Count);
        Assert.Empty(groups.Questions);
        groups.CloseAll();
    });

    [Fact]
    public void Varios_scripts_duplicados_cierran_cada_uno_su_copia_y_las_demas_siguen() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab(), other = groups.NewTab();
        var copyOfA = Duplicate(groups, a);
        var copyOfB = Duplicate(groups, b);

        Unsplit(groups);

        Assert.Equal(3, groups.Main.Tabs.Count);
        Assert.Contains(a, groups.Main.Tabs);
        Assert.Contains(b, groups.Main.Tabs);
        Assert.Contains(other, groups.Main.Tabs);
        Assert.All(new[] { a, b, other }, tab => Assert.Single(tab.Script.Views));
        groups.CloseAll();
    });

    [Fact]
    public void Con_varias_copias_del_mismo_script_queda_una_sola_vista() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        var first = Duplicate(groups, original);
        groups.Main.Call("DuplicateView", groups.Entry(original), true);   // otra copia más, en el mismo panel que la primera
        Assert.Equal(3, original.Script.Views.Count);

        Unsplit(groups);

        var script = original.Script;
        Assert.Single(script.Views);   // siempre sobrevive una
        Assert.Single(groups.Main.Tabs);
        groups.CloseAll();
    });

    [Fact]
    public void Si_la_pestana_que_se_miraba_era_la_copia_se_pasa_a_la_original() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        var copy = Duplicate(groups, original);
        groups.Select(copy);
        Assert.Same(copy, groups.Main.Selected);

        Unsplit(groups);

        Assert.Same(original, groups.Main.Selected);
        Assert.True(groups.Main.IsShown(original));
        groups.CloseAll();
    });

    [Fact]
    public void Una_copia_en_un_grupo_de_sesion_se_cierra_sin_tocar_la_sesion_del_grupo() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var (group, original, other) = await groups.Pair(Setup);
        var copy = Duplicate(groups, original);
        Assert.Same(group, copy.Group);
        Assert.Equal(Ok, await Run(copy, "SELECT * FROM marca;"));   // la copia ve la tabla temporal del grupo
        groups.Answer = true;

        Unsplit(groups);

        Assert.DoesNotContain(copy, groups.Main.Tabs);
        Assert.Equal(2, group.Session.Members.Count);   // original y la otra pestaña
        Assert.True(group.Session.IsOpen);
        Assert.Equal(Ok, await Run(other, "SELECT * FROM marca;"));   // la sesión sigue ahí
        groups.CloseAll();
    });

    [Fact]
    public void Con_un_solo_panel_no_hace_nada_ni_cierra_nada() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab a = groups.NewTab(), b = groups.NewTab();

        Unsplit(groups);
        Unsplit(groups);

        Assert.Equal(new[] { a, b }, groups.Main.Tabs);
        Assert.Empty(groups.Questions);
        groups.CloseAll();
    });

    [Fact]
    public void El_texto_escrito_en_la_copia_no_se_pierde_al_cerrarla() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        var original = groups.NewTab();
        var copy = Duplicate(groups, original);
        copy.SqlEditor.Document.Insert(0, "-- escrito en la copia\nSELECT 2;");

        Unsplit(groups);

        Assert.Equal("-- escrito en la copia\nSELECT 2;", original.SqlEditor.Text);
        Assert.True(original.IsDirty);
        groups.CloseAll();
    });

    [Fact]
    public void Si_las_dos_vistas_estan_en_el_panel_que_se_quita_queda_una_sola() => Ui.Run(() =>
    {
        using var db = new SqliteDb();
        var groups = new Groups(db.Profile);
        QueryTab original = groups.NewTab(), other = groups.NewTab();
        var copy = Duplicate(groups, original);            // panel 1: original y otra; panel 2: la copia
        groups.Select(original);
        groups.Main.Call("MoveActiveToOtherGroup");        // ahora la original también está en el panel 2, donde se quita

        Unsplit(groups);

        Assert.Single(original.Script.Views);              // sobrevive una de las dos: la que está antes en las pestañas
        Assert.Single(new[] { original, copy }, t => groups.Main.Tabs.Contains(t));   // exactamente una de las dos
        Assert.Equal(2, groups.Main.Tabs.Count);
        Assert.Contains(other, groups.Main.Tabs);
        groups.CloseAll();
    });
}
