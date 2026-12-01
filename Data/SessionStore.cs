using System.IO;
using System.Text.Json;

namespace MySmdb;

public class SessionTab
{
    /// <summary>Archivo de la pestaña; vacío si es una consulta que nunca se guardó.</summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// Texto con cambios sin guardar, solo al cerrar la aplicación: así salir no obliga a guardar ni pierde nada.
    /// null si la pestaña no tenía cambios (se vuelve a leer su archivo).
    /// </summary>
    public string? Text { get; set; }

    public bool Pinned { get; set; }

    /// <summary>Panel de resultados: "Normal", "Minimized" o "Maximized".</summary>
    public string? ResultsPane { get; set; }

    /// <summary>Parte del alto para el editor (el resto, para los resultados).</summary>
    public double? EditorShare { get; set; }

    public string? Database { get; set; }

    /// <summary>Grupo de la vista dividida: 0 el primero, 1 el segundo.</summary>
    public int Group { get; set; }

    /// <summary>Grupo de sesión de la pestaña; null si está suelta.</summary>
    public SavedSessionGroup? SessionGroup { get; set; }
}

/// <summary>
/// Un grupo de sesión guardado; las pestañas con el mismo identificador vuelven juntas. La sesión (y sus tablas
/// temporales) no se puede guardar: al volver empieza vacía.
/// </summary>
public class SavedSessionGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Color { get; set; }
    public bool Collapsed { get; set; }
}

/// <summary>
/// Archivos abiertos de cada sesión. Una sesión es una conexión, identificada por su nombre;
/// al volver a conectarse se reabren los archivos que tenía.
/// </summary>
public static class SessionStore
{
    private static readonly string FilePath = System.IO.Path.Combine(App.DataFolder, "sessions.json");

    /// <summary>Sesión de las pestañas sin conexión: se restauran al arrancar, antes de conectar a nada.</summary>
    public const string OfflineKey = "(sin conexión)";

    private static Dictionary<string, List<SessionTab>> LoadAll()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, List<SessionTab>>>(File.ReadAllText(FilePath))
                    ?? new Dictionary<string, List<SessionTab>>();
        }
        catch
        {
        }
        return new Dictionary<string, List<SessionTab>>();
    }

    public static List<SessionTab> Load(string session) =>
        LoadAll().TryGetValue(session, out var tabs) ? tabs : new List<SessionTab>();

    public static void Save(Dictionary<string, List<SessionTab>> sessions)
    {
        var all = LoadAll();
        foreach (var (name, tabs) in sessions)
            all[name] = tabs;
        WriteAll(all);
    }

    /// <summary>Al renombrar una conexión, su sesión la acompaña.</summary>
    public static void Rename(string oldName, string newName)
    {
        if (oldName == newName) return;
        var all = LoadAll();
        if (!all.Remove(oldName, out var tabs)) return;
        all[newName] = tabs;
        WriteAll(all);
    }

    private static void WriteAll(Dictionary<string, List<SessionTab>> all)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // No poder guardar la sesión no debe interrumpir el trabajo.
        }
    }
}
