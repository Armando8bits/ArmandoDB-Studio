using System.Collections;
using System.Data;
using System.Data.Common;

namespace MySmdb.Tests;

/// <summary>
/// Un error de la base de datos en medio de un lote (RAISERROR de un procedimiento) no debe perder los conjuntos que
/// llegan después, y el error se informa con su código. Se prueba con una conexión falsa que sigue un guion.
/// </summary>
public class StatementRunnerTests
{
    /// <summary>Error como el de Sybase: lleva código.</summary>
    private sealed class ScriptedError : DbException
    {
        public ScriptedError(string message, int code) : base(message, code) { }
    }

    /// <summary>
    /// Un conjunto del guion: sus columnas y lo que llega en orden. Un objeto[] es una fila; una excepción es un error
    /// que el lector lanza al llegar a ese punto (y que ya no vuelve a lanzar cuando se repite el paso).
    /// </summary>
    private sealed record Set(string[] Columns, params object[] Items);

    private static object Row(params object?[] values) => values;

    private sealed class ScriptedReader(IReadOnlyList<Set> sets) : DbDataReader
    {
        private int _set = -1, _item = -1;
        private object?[]? _row;

        private Set? Current => _set >= 0 && _set < sets.Count ? sets[_set] : null;

        public override bool Read()
        {
            if (Current is not { } set) return false;
            while (++_item < set.Items.Length)
            {
                if (set.Items[_item] is Exception error) throw error;
                _row = (object?[])set.Items[_item];
                return true;
            }
            return false;
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Read());

        public override bool NextResult()
        {
            _set++;
            _item = -1;
            _row = null;
            return _set < sets.Count;
        }

        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => Task.FromResult(NextResult());

        public override int FieldCount => Current?.Columns.Length ?? 0;
        public override string GetName(int ordinal) => Current!.Columns[ordinal];
        public override object GetValue(int ordinal) => _row![ordinal]!;
        public override bool IsDBNull(int ordinal) => _row![ordinal] is null;
        public override int RecordsAffected => -1;
        public override int Depth => 0;
        public override bool HasRows => sets.Count > 0;
        public override bool IsClosed => false;
        public override object this[int ordinal] => GetValue(ordinal);
        public override int GetValues(object[] values) => throw new NotSupportedException();
        public override object this[string name] => throw new NotSupportedException();
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override Type GetFieldType(int ordinal) => typeof(object);
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override string GetString(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
    }

    private sealed class ScriptedCommand(ScriptedConnection connection) : DbCommand
    {
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new ScriptedReader(connection.Script);
    }

    private sealed class ScriptedConnection(IReadOnlyList<Set> script) : DbConnection
    {
        public IReadOnlyList<Set> Script { get; } = script;
        public override string ConnectionString { get; set; } = "";
        public override string Database => "prueba";
        public override string DataSource => "prueba";
        public override string ServerVersion => "1";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new ScriptedCommand(this);
    }

    private static async Task<(List<ResultSet> Results, Exception? Error)> Run(params Set[] script)
    {
        using var connection = new ScriptedConnection(script);
        var results = new List<ResultSet>();
        try
        {
            await StatementRunner.RunAsync(connection, "EXEC proc", 100, results, CancellationToken.None);
            return (results, null);
        }
        catch (Exception ex)
        {
            return (results, ex);
        }
    }

    [Fact]
    public async Task Sin_errores_devuelve_todos_los_conjuntos_y_no_lanza()
    {
        var (results, error) = await Run(new Set(new[] { "a" }, Row(1)), new Set(new[] { "b" }, Row(2)));

        Assert.Null(error);
        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task El_error_entre_dos_conjuntos_no_pierde_la_tabla_que_viene_despues()
    {
        // Como en el procedimiento del usuario: primero el error (RAISERROR), después la tabla return_code / o_msg.
        var (results, error) = await Run(
            new Set(new[] { "x" }, Row(0)),
            new Set(new[] { "return_code", "o_msg" },
                new ScriptedError("El nombre del beneficiario cambio antes de enviar el pago", 101077),
                Row(1, "El nombre del beneficiario cambio antes de enviar el pago")));

        var failure = Assert.IsAssignableFrom<DbException>(error);
        Assert.Equal(101077, Db.ErrorCode(failure));
        Assert.Contains("El nombre del beneficiario", failure.Message);

        Assert.Equal(2, results.Count);
        Assert.Equal(new[] { "return_code", "o_msg" }, results[1].Columns);
        Assert.Equal(Row(1, "El nombre del beneficiario cambio antes de enviar el pago"), results[1].Rows.Single());
    }

    [Fact]
    public async Task El_error_en_medio_de_las_filas_conserva_las_que_hay_antes_y_despues()
    {
        var (results, error) = await Run(new Set(new[] { "n" },
            Row(1), new ScriptedError("fallo a mitad", 50001), Row(2)));

        Assert.Equal(50001, Db.ErrorCode((DbException)error!));
        Assert.Equal(new[] { 1, 2 }, results.Single().Rows.Select(r => (int)r[0]!));
    }

    [Fact]
    public async Task Con_varios_errores_se_lanza_el_primero()
    {
        var (results, error) = await Run(new Set(new[] { "n" },
            new ScriptedError("primero", 101077), Row(1), new ScriptedError("segundo", 99999)));

        Assert.Equal(101077, Db.ErrorCode((DbException)error!));
        Assert.Single(results.Single().Rows);
    }

    [Fact]
    public async Task Un_error_que_se_repite_sin_fin_termina_y_se_lanza()
    {
        var endless = Enumerable.Range(0, 50).Select(_ => (object)new ScriptedError("siempre", 7)).ToArray();

        var (_, error) = await Run(new Set(new[] { "n" }, endless));

        Assert.IsAssignableFrom<DbException>(error);
    }

    [Fact]
    public async Task Un_error_sin_nada_despues_se_lanza_y_conserva_lo_leido()
    {
        var (results, error) = await Run(new Set(new[] { "n" }, Row(1), new ScriptedError("final", 42)));

        Assert.Equal(42, Db.ErrorCode((DbException)error!));
        Assert.Single(results.Single().Rows);
    }
}
