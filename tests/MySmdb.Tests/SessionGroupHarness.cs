using System.Diagnostics;
using System.Reflection;
using ICSharpCode.AvalonEdit;

namespace MySmdb.Tests;

/// <summary>La ventana principal con una conexión y las preguntas de los grupos contestadas por la prueba.</summary>
internal sealed class Groups
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public MainWindowHarness Main { get; } = new();
    public ConnectionProfile Profile { get; }
    /// <summary>Lo que se preguntó antes de perder una sesión.</summary>
    public List<string> Questions { get; } = new();
    /// <summary>La respuesta a las siguientes preguntas.</summary>
    public bool Answer { get; set; } = true;
    /// <summary>El nombre que se da cuando se pide uno para una pestaña (null: se cancela), y los nombres de partida que se ofrecieron.</summary>
    public string? NameToGive { get; set; }
    /// <summary>Lo que se contesta a "¿Guardar los cambios?", las ventanas sobre las que se preguntó y qué hacer mientras el aviso está abierto.</summary>
    public System.Windows.MessageBoxResult SaveAnswer { get; set; } = System.Windows.MessageBoxResult.No;
    public List<System.Windows.Window> SaveOwners { get; } = new();
    /// <summary>Contextos: el nombre que se da al pedirlo (null: se cancela), las respuestas a confirmar y los avisos que salieron.</summary>
    public string? ContextNameToGive { get; set; }
    public bool ContextConfirmAnswer { get; set; } = true;
    public List<string> ContextQuestions { get; } = new();
    public List<string> ContextNotices { get; } = new();
    public List<string> ContextNameOffers { get; } = new();
    public Action? WhileAsking { get; set; }
    public List<string> NameOffers { get; } = new();

    public Groups(ConnectionProfile profile)
    {
        Profile = profile;
        Main.AddConnection(profile, profile.Database ?? "main");
        Func<string, bool> answer = question => { Questions.Add(question); return Answer; };
        typeof(MainWindow).GetField("_confirmSession", Private)!.SetValue(Main.Window, answer);
        typeof(MainWindow).GetField("_confirmCloseCopy", Private)!.SetValue(Main.Window, answer);
        typeof(MainWindow).GetField("_askContextName", Private)!.SetValue(Main.Window,
            (Func<System.Windows.Window, string, string?>)((_, current) => { ContextNameOffers.Add(current); return ContextNameToGive; }));
        typeof(MainWindow).GetField("_confirmContext", Private)!.SetValue(Main.Window,
            (Func<System.Windows.Window, string, bool>)((_, text) => { ContextQuestions.Add(text); return ContextConfirmAnswer; }));
        typeof(MainWindow).GetField("_tellContext", Private)!.SetValue(Main.Window,
            (Action<System.Windows.Window, string>)((_, text) => ContextNotices.Add(text)));
        typeof(MainWindow).GetField("_askSave", Private)!.SetValue(Main.Window,
            (Func<System.Windows.Window, string, System.Windows.MessageBoxResult>)((owner, _) => { SaveOwners.Add(owner); WhileAsking?.Invoke(); return SaveAnswer; }));
        typeof(MainWindow).GetField("_askTabName", Private)!.SetValue(Main.Window,
            (Func<System.Windows.Window, string, string?>)((_, current) => { NameOffers.Add(current); return NameToGive; }));
    }

    public QueryTab NewTab(string? database = null) => NewTab(Profile, database ?? Profile.Database ?? "main");
    public QueryTab NewTab(ConnectionProfile profile, string? database) => (QueryTab)Main.Call("AddTab", profile, database, null)!;
    public object Entry(QueryTab tab) => Main.Entry(tab);
    public SessionGroup Create(QueryTab tab) => (SessionGroup)Main.Call("CreateSessionGroup", Entry(tab))!;
    public void Add(QueryTab tab, SessionGroup group) => Main.Call("AddToSessionGroup", Entry(tab), group);
    public void Remove(QueryTab tab) => Main.Call("RemoveFromSessionGroup", Entry(tab));
    public void Select(QueryTab tab) => Main.Call("Select", Entry(tab));
    public void Close(QueryTab tab) => Main.Call("CloseTab", Entry(tab), false);

    /// <summary>Un grupo cuya primera pestaña ya tiene creado lo que diga el script, con una segunda dentro.</summary>
    public async Task<(SessionGroup Group, QueryTab First, QueryTab Second)> Pair(string setup, string? database = null)
    {
        var first = NewTab(database);
        Assert.Equal(SessionRuns.Ok, await SessionRuns.Run(first, setup));
        var group = Create(first);
        var second = NewTab(database);
        Add(second, group);
        return (group, first, second);
    }

    public void CloseAll()
    {
        foreach (var tab in Main.Tabs) { tab.Cancel(); tab.Close(); }
    }
}

/// <summary>Ejecutar en una pestaña y mirar cómo quedó.</summary>
internal static class SessionRuns
{
    public const string Ok = "Consulta ejecutada correctamente.", Failed = "Consulta finalizada con errores.",
        Busy = "Sesión ocupada.", Cancelled = "Consulta cancelada.";

    /// <summary>Lo que dice Mensajes cuando hubo que reabrir la conexión.</summary>
    public const string Reopened = "se volvió a abrir sola";

    /// <summary>En SQLite, una consulta que tarda hasta que se cancele.</summary>
    public const string Endless = "WITH RECURSIVE c(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM c WHERE x < 500000000) SELECT COUNT(*) FROM c;";

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static async Task<string> Run(QueryTab tab, string sql)
    {
        tab.SetText(sql);
        await tab.ExecuteAsync();
        return tab.StatusText;
    }

    /// <summary>Lanza la consulta y vuelve cuando ya está en marcha en el servidor, sin esperar a que termine.</summary>
    public static async Task<Task> Start(QueryTab tab, string sql = Endless)
    {
        tab.SetText(sql);
        var running = tab.ExecuteAsync();
        await Task.Delay(600);
        Assert.True(tab.IsRunning, "La consulta terminó antes de tiempo: " + MessagesOf(tab));
        return running;
    }

    /// <summary>Espera a que se cumpla algo que depende de tareas en segundo plano.</summary>
    public static async Task Until(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "No llegó a pasar: " + what);
            await Task.Delay(20);
        }
    }

    public static string MessagesOf(QueryTab tab) => ((TextEditor)typeof(QueryTab).GetField("Messages", Private)!.GetValue(tab)!).Text;

    public static object? FirstCell(QueryTab tab)
    {
        var grids = (List<System.Windows.Controls.DataGrid>)typeof(QueryTab).GetField("_grids", Private)!.GetValue(tab)!;
        return ((List<object?[]>)grids[0].ItemsSource)[0][0];
    }
}
