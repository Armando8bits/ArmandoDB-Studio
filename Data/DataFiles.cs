using System.IO;

namespace MySmdb;

/// <summary>Cómo fue leer un archivo de datos.</summary>
public enum ReadResult
{
    /// <summary>No existe (la primera vez).</summary>
    Missing,
    Ok,
    /// <summary>Existe pero otro programa lo tiene en uso (o no hay permiso): no se sabe qué contiene.</summary>
    Locked,
}

/// <summary>
/// Lectura y escritura de los archivos de datos del usuario (conexiones, sesiones, opciones) sin perder nada:
/// se escribe sin dejar nunca el archivo a medias, un archivo dañado deja una copia antes de que se escriba encima,
/// y uno en uso no se confunde con uno vacío.
/// </summary>
public static class DataFiles
{
    /// <summary>Cuántas copias de archivos dañados se conservan por archivo (las más recientes).</summary>
    public const int KeptCopies = 3;

    /// <summary>Se añade al nombre del archivo: "connections.json.corrupto-20261201-101500-123".</summary>
    public const string CopyMarker = ".corrupto-";

    /// <summary>
    /// Escribe a un archivo temporal y lo cambia por el definitivo: si el equipo se apaga a mitad, queda el archivo
    /// anterior entero y no uno cortado.
    /// </summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, text);
        if (File.Exists(path)) File.Replace(temp, path, null);
        else File.Move(temp, path);
    }

    /// <summary>Lee el archivo; con <paramref name="attempts"/> reintenta unos instantes si está en uso.</summary>
    public static ReadResult Read(string path, out string text, int attempts = 1)
    {
        text = "";
        for (int i = 0; i < attempts; i++)
        {
            if (!File.Exists(path)) return ReadResult.Missing;
            try
            {
                text = File.ReadAllText(path);
                return ReadResult.Ok;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            if (i + 1 < attempts) Thread.Sleep(100);
        }
        return ReadResult.Locked;
    }

    /// <summary>
    /// Guarda aparte lo que había en un archivo que no se pudo entender, antes de que se escriba encima. Si esa misma
    /// copia ya existe no se repite (se lee muchas veces), y solo se conservan las últimas <see cref="KeptCopies"/>.
    /// Un archivo vacío no tiene nada que conservar.
    /// </summary>
    public static void KeepCopy(string path, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            string folder = Path.GetDirectoryName(path)!, name = Path.GetFileName(path);
            var copies = Directory.GetFiles(folder, name + CopyMarker + "*").OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (copies.Any(copy => File.ReadAllText(copy) == text)) return;

            File.WriteAllText(Path.Combine(folder, $"{name}{CopyMarker}{DateTime.Now:yyyyMMdd-HHmmss-fff}"), text);
            foreach (string old in copies.Take(Math.Max(0, copies.Count + 1 - KeptCopies))) File.Delete(old);
        }
        catch
        {
            // No poder guardar la copia no debe impedir seguir trabajando.
        }
    }
}
