namespace MySmdb.Tests;

/// <summary>Números con más dígitos de los que caben en un decimal de .NET (28): no se pueden perder ni salir como "ilegibles".</summary>
public class BigDecimalTests
{
    private static async Task<List<ResultSet>> Run(System.Data.Common.DbConnection connection, string sql)
    {
        var results = new List<ResultSet>();
        await StatementRunner.RunAsync(connection, sql, 100, results, CancellationToken.None);
        return results;
    }

    [LocalDbFact]
    public async Task SQL_Server_un_decimal_de_38_digitos_sale_exacto()
    {
        await using var connection = LocalDb.Profile.CreateConnection("master");
        await connection.OpenAsync();

        var row = (await Run(connection, "SELECT CAST('12345678901234567890123456789012345678' AS decimal(38,0)) AS entero, " +
            "CAST('1234567890123456789012345.1234567890123' AS decimal(38,13)) AS fraccion, CAST(-99999999999999999999999999999999999999 AS decimal(38,0)) AS negativo, " +
            "CAST('12.50' AS decimal(10,2)) AS normal"))[0].Rows[0];

        Assert.Equal("12345678901234567890123456789012345678", row[0]);
        Assert.Equal("1234567890123456789012345.1234567890123", row[1]);
        Assert.Equal("-99999999999999999999999999999999999999", row[2]);
        Assert.Equal(12.50m, row[3]);   // los que sí caben siguen siendo un número
    }

    [LocalDbFact]
    public async Task SQL_Server_los_decimales_grandes_se_pueden_guardar_en_todos_los_formatos()
    {
        await using var connection = LocalDb.Profile.CreateConnection("master");
        await connection.OpenAsync();
        var set = (await Run(connection, "SELECT CAST('12345678901234567890123456789012345678' AS decimal(38,0)) AS n"))[0];
        using var folder = new TempFolder();

        foreach (string extension in new[] { "xlsx", "csv", "json", "sql" })
        {
            string path = folder.File("grande." + extension);
            ResultExporter.Export(path, set.Columns, set.Rows, "t", DbKind.SqlServer, new Progress<int>(), CancellationToken.None);
            Assert.Contains("12345678901234567890123456789012345678", extension == "xlsx"
                ? string.Join("", DataImporter.ReadXlsx(path, true).Rows.Select(r => r[0]))
                : File.ReadAllText(path));
        }
    }
}
