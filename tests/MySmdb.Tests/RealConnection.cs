using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MySmdb.Tests;

/// <summary>
/// Una conexión MySQL por SSH ya registrada en la aplicación, para probar contra un servidor de verdad. Solo se usa si se
/// pide con la variable de entorno ARMANDODB_TEST_CONNECTION (el nombre de la conexión); si no, esas pruebas se omiten.
/// Sus datos se leen del archivo de conexiones del usuario (y sus contraseñas se descifran con su cuenta de Windows) sin
/// escribir nada en él ni en el código: ninguna credencial, servidor ni usuario queda en el repositorio.
/// </summary>
public static class RealConnection
{
    public const string Variable = "ARMANDODB_TEST_CONNECTION";

    private static string StorePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ArmandoDB Studio", "connections.json");

    private static readonly Lazy<string?> Unavailable = new(() =>
    {
        string? alias = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(alias)) return $"Define {Variable} con el nombre de una conexión MySQL por SSH registrada.";
        try
        {
            var profile = Load();
            if (profile.Kind != DbKind.MySql || !profile.UseSsh) return "La conexión elegida no es MySQL por SSH.";
            return null;
        }
        catch (Exception ex)
        {
            return "No se pudo leer la conexión registrada: " + ex.Message.Split('\n')[0];
        }
    });

    /// <summary>null si se puede usar; si no, el motivo.</summary>
    public static string? WhyUnavailable => Unavailable.Value;

    /// <summary>La conexión, recién leída (una copia nueva en cada llamada: probar no modifica la guardada).</summary>
    public static ConnectionProfile Load()
    {
        string alias = Environment.GetEnvironmentVariable(Variable) ?? throw new InvalidOperationException($"Falta {Variable}.");
        var all = JsonSerializer.Deserialize<List<ConnectionProfile>>(File.ReadAllText(StorePath)) ?? new List<ConnectionProfile>();
        var profile = all.FirstOrDefault(p => string.Equals(p.Name, alias, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No hay ninguna conexión llamada \"{alias}\".");

        // Con el mismo descifrado que usa la aplicación.
        var unprotect = typeof(ProfileStore).GetMethod("Unprotect", BindingFlags.NonPublic | BindingFlags.Static)!;
        string Decrypt(string? blob) => (string)unprotect.Invoke(null, new object?[] { blob })!;
        profile.Password = Decrypt(profile.ProtectedPassword);
        profile.SshPassword = Decrypt(profile.ProtectedSshPassword);
        profile.SshPassphrase = Decrypt(profile.ProtectedSshPassphrase);
        return profile;
    }

    // ---------- Lo único que estas pruebas pueden mandar al servidor ----------

    // Variables de sesión (duran lo que la conexión), el límite de recursión de una consulta, matar una conexión concreta y
    // "SELEC 1" (un error de sintaxis: el servidor lo rechaza sin ejecutar nada, para probar cómo se muestra el error).
    private static readonly Regex SessionOnly = new(
        @"^\s*(SET\s+(SESSION\s+)?(@\w+\s*:?=|cte_max_recursion_depth\s*=|max_execution_time\s*=)|KILL\s+CONNECTION\s+\d+\s*$|SELEC\s+1\s*$)",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// Falla la prueba si la sentencia puede cambiar algo en el servidor. Solo valen las lecturas (con la misma revisión de
    /// solo lectura de la línea de comandos), las variables de sesión y matar una conexión por su número.
    /// </summary>
    public static void AssertSafe(string sql)
    {
        foreach (var statement in SqlSplitter.Split(sql, DbKind.MySql))
        {
            if (SessionOnly.IsMatch(statement.Text)) continue;
            var violations = SqlSafety.ReadOnlyViolations(new[] { statement }, DbKind.MySql);
            if (violations.Count > 0)
                throw new InvalidOperationException("Sentencia no permitida contra un servidor de verdad: " + statement.Text.Split('\n')[0]);
        }
    }
}

/// <summary>Una prueba que necesita la conexión registrada: se omite si no se ha pedido o no se puede leer.</summary>
public sealed class RealMySqlFactAttribute : FactAttribute
{
    public RealMySqlFactAttribute()
    {
        if (RealConnection.WhyUnavailable is { } reason) Skip = reason;
    }
}
