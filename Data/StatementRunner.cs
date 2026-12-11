using System.Data.Common;

namespace MySmdb;

/// <summary>
/// Ejecuta una sentencia (o un lote) en una conexión abierta y recoge sus conjuntos de resultados.
/// Lo usan por igual la pestaña de consulta y el modo de línea de comandos.
/// </summary>
public static class StatementRunner
{
    /// <summary>Errores que la base de datos devuelve en medio de la lectura antes de dar por perdido lo que sigue.</summary>
    private const int MaxRecoveredErrors = 10;

    /// <param name="RecordsAffected">Filas afectadas, o -1 si la sentencia no modifica filas.</param>
    /// <param name="AnyResultSet">Devolvió al menos un conjunto de resultados.</param>
    /// <param name="Truncated">Se alcanzó el tope de filas: el resto no se leyó, ni los resultados siguientes.</param>
    public sealed record Outcome(int RecordsAffected, bool AnyResultSet, bool Truncated);

    /// <param name="results">Lista a la que se añaden los conjuntos de resultados, en orden.</param>
    /// <param name="maxRows">Tope de filas por conjunto; al alcanzarlo se cancela la consulta.</param>
    /// <param name="onResult">Aviso al terminar de leer cada conjunto (para anotarlo en el registro).</param>
    /// <remarks>
    /// Un error de la base de datos a mitad del lote (p. ej. un procedimiento que hace RAISERROR y luego devuelve una
    /// tabla con su código y mensaje) no corta la lectura: los conjuntos que siguen se añaden a <paramref name="results"/>
    /// y, al terminar, se lanza el primer error, con su código. Así el resultado se ve completo y el error no se pierde.
    /// </remarks>
    public static async Task<Outcome> RunAsync(DbConnection connection, string sql, int maxRows, List<ResultSet> results,
        CancellationToken token, Action<ResultSet>? onResult = null)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 0;
        var reader = await cmd.ExecuteReaderAsync(token);

        bool anyResultSet = false, truncated = false;
        var errors = new List<Exception>();
        try
        {
            bool more = true;
            while (more)
            {
                if (reader.FieldCount > 0)
                {
                    anyResultSet = true;

                    var columns = new string[reader.FieldCount];
                    for (int i = 0; i < columns.Length; i++)
                        columns[i] = reader.GetName(i);

                    var result = new ResultSet { Columns = columns, SourceTable = SingleSourceTable(reader) };
                    while (await Survive(() => reader.ReadAsync(token), errors, token))
                    {
                        if (result.Rows.Count >= maxRows)
                        {
                            result.Truncated = truncated = true;
                            break;
                        }
                        var row = new object?[columns.Length];
                        for (int i = 0; i < row.Length; i++)
                            row[i] = ReadValue(reader, i);
                        result.Rows.Add(row);
                    }
                    results.Add(result);
                    onResult?.Invoke(result);
                }
                more = !truncated && await Survive(() => reader.NextResultAsync(token), errors, token);
            }

            if (errors.Count > 0) throw errors[0];
            return new Outcome(truncated ? -1 : reader.RecordsAffected, anyResultSet, truncated);
        }
        finally
        {
            if (truncated)
            {
                // Sin cancelar, cerrar el lector seguiría trayendo del servidor todas las filas que faltan.
                // Tras cancelar, el propio cierre puede quejarse de que la consulta se interrumpió: es lo esperado.
                try { cmd.Cancel(); } catch { }
                try { await reader.DisposeAsync(); } catch { }
            }
            else
            {
                await reader.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Ejecuta un paso de lectura. Si la base de datos devuelve un error en ese paso, se guarda y se repite el paso:
    /// el lector sigue con lo que venga después (la siguiente fila o el siguiente conjunto). Tras varios errores, se da por perdido.
    /// </summary>
    private static async Task<bool> Survive(Func<Task<bool>> step, List<Exception> errors, CancellationToken token)
    {
        while (true)
        {
            try
            {
                return await step();
            }
            catch (Exception ex) when (Db.IsDatabaseError(ex) && !token.IsCancellationRequested && errors.Count < MaxRecoveredErrors)
            {
                errors.Add(ex);
            }
        }
    }

    /// <summary>Si todas las columnas del resultado vienen de la misma tabla, su nombre; si no (JOIN, cálculos), null.</summary>
    public static string? SingleSourceTable(DbDataReader reader)
    {
        try
        {
            var tables = reader.GetColumnSchema().Select(c => c.BaseTableName).Distinct().ToList();
            return tables.Count == 1 && !string.IsNullOrEmpty(tables[0]) ? tables[0] : null;
        }
        catch
        {
            return null;
        }
    }

    public static object? ReadValue(DbDataReader reader, int index)
    {
        try
        {
            return reader.IsDBNull(index) ? null : reader.GetValue(index);
        }
        catch
        {
            // Valores que .NET no puede representar (p. ej. fechas fuera de rango).
            try { return reader.GetString(index); }
            catch
            {
                // Un DECIMAL de más de 28 dígitos (MySQL admite 65, SQL Server 38): no cabe en un decimal de .NET, pero
                // el propio controlador lo da exacto, como texto.
                try
                {
                    return reader switch
                    {
                        MySqlConnector.MySqlDataReader mysql => mysql.GetMySqlDecimal(index).ToString(),
                        Microsoft.Data.SqlClient.SqlDataReader sqlServer => sqlServer.GetSqlDecimal(index).ToString(),
                        _ => "<valor ilegible>",
                    };
                }
                catch
                {
                    return "<valor ilegible>";
                }
            }
        }
    }
}
