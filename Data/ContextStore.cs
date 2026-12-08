using System.IO;
using System.Text.Json;

namespace MySmdb;

/// <summary>Un contexto guardado: su nombre y color. El primero marcado como General es el que siempre existe.</summary>
public class SavedContext
{
    public string Name { get; set; } = "";
    public int Color { get; set; }
    public bool IsDefault { get; set; }
}

/// <summary>Los contextos y cuál estaba activo. Las pestañas de cada uno se guardan con la sesión de su conexión.</summary>
public class SavedContexts
{
    public string? Active { get; set; }
    public List<SavedContext> Contexts { get; set; } = new();
}

/// <summary>
/// Guarda los contextos entre ejecuciones. Un archivo ilegible se aparta (como el resto de datos) y se empieza solo con
/// General; si está en uso por otro programa, no se escribe encima.
/// </summary>
public static class ContextStore
{
    private static readonly Dictionary<string, string> LastWritten = new();

    private static string DefaultPath => Path.Combine(App.DataFolder, "contexts.json");

    /// <summary>Lee los contextos; nunca falla: sin archivo o con uno dañado devuelve una lista vacía.</summary>
    public static SavedContexts Load(string? path = null)
    {
        path ??= DefaultPath;
        if (DataFiles.Read(path, out string json) != ReadResult.Ok) return new SavedContexts();
        try
        {
            var data = JsonSerializer.Deserialize<SavedContexts>(json);
            if (data == null) return new SavedContexts();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            data.Contexts = (data.Contexts ?? new())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => { c.Name = c.Name.Trim(); c.Color = Math.Clamp(c.Color, 0, SessionGroup.ColorNames.Length - 1); return c; })
                .Where(c => seen.Add(c.Name))
                .ToList();
            return data;
        }
        catch (JsonException)
        {
            DataFiles.KeepCopy(path, json);
            return new SavedContexts();
        }
    }

    public static void Save(SavedContexts data, string? path = null)
    {
        path ??= DefaultPath;
        string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        // Se guarda a cada cambio de pestañas: si los contextos son los mismos de la última vez, no se toca el disco.
        lock (LastWritten)
            if (LastWritten.TryGetValue(path, out var last) && last == json && File.Exists(path)) return;
        // Con el archivo en uso no se sabe qué tiene: no se pisa.
        if (DataFiles.Read(path, out _, attempts: 3) == ReadResult.Locked) return;
        try
        {
            DataFiles.WriteAtomic(path, json);
            lock (LastWritten) LastWritten[path] = json;
        }
        catch
        {
            // No poder guardar los contextos no debe interrumpir el trabajo.
        }
    }
}
