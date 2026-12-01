using System.Data.Common;
using System.Text;

namespace MySmdb;

/// <summary>
/// Una sesión de base de datos: la conexión y lo que vive en ella (tablas temporales, variables, transacciones y
/// base actual). Cada pestaña tiene la suya, salvo las de un grupo de sesión, que comparten una. Una conexión
/// atiende una sola consulta a la vez, así que antes de usarla una pestaña la reserva (<see cref="TryAcquire"/>).
/// Todo se llama desde el hilo de la interfaz, menos <see cref="EnsureOpenAsync"/> y lo que usa la conexión.
/// </summary>
public sealed class QuerySession
{
    /// <summary>Tras este tiempo sin usarse, antes de ejecutar se comprueba que la conexión sigue viva. (Las pruebas lo bajan.)</summary>
    public static int IdleCheckSeconds { get; set; } = 30;
    /// <summary>Lo que se espera la respuesta a esa comprobación; pasado este tiempo, la conexión se da por caída.</summary>
    private const int PingTimeoutSeconds = 5;

    private readonly HashSet<QueryTab> _members = new();
    private DbConnection? _conn;
    /// <summary>La conexión actual llegó a abrirse.</summary>
    private bool _opened;
    /// <summary>Se soltó una conexión que estaba en uso: la siguiente que se abra empieza de cero y hay que avisarlo.</summary>
    private bool _lost;
    /// <summary>Momento del último uso de la conexión (Environment.TickCount64).</summary>
    private long _lastUsed;
    /// <summary>Comprobación periódica en curso: quien vaya a usar la conexión la espera.</summary>
    private Task? _keepAlive;

    public QuerySession(ConnectionProfile profile, string? database)
    {
        Profile = profile;
        Database = database;
    }

    public ConnectionProfile Profile { get; }
    /// <summary>Base de datos actual de la sesión.</summary>
    public string? Database { get; set; }
    /// <summary>La conexión, si hay alguna (puede no estar abierta).</summary>
    public DbConnection? Connection => _conn;
    /// <summary>¿Hay una conexión abierta, con lo que en ella se haya creado?</summary>
    public bool IsOpen => _conn?.State == System.Data.ConnectionState.Open;
    /// <summary>Pestaña que está usando la conexión; null si está libre.</summary>
    public QueryTab? Owner { get; private set; }
    /// <summary>Pestañas que trabajan en esta sesión.</summary>
    public IReadOnlyCollection<QueryTab> Members => _members;
    /// <summary>Registro donde anotar los mensajes del servidor (PRINT de SQL Server) de la ejecución en curso.</summary>
    public StringBuilder? ServerMessages { get; set; }
    /// <summary>La conexión quedó libre.</summary>
    public event Action? Released;

    public void Attach(QueryTab tab) => _members.Add(tab);

    /// <summary>Espera a la comprobación periódica, si hay una en curso, antes de usar la conexión.</summary>
    public Task WaitIdleAsync() => _keepAlive ?? Task.CompletedTask;

    /// <summary>
    /// La pestaña deja la sesión. Al irse la última se cierra la conexión; si quedan otras, no se toca aunque la
    /// pestaña esté ejecutando algo (su reserva se libera cuando termine).
    /// </summary>
    public Task DetachAsync(QueryTab tab) => _members.Remove(tab) && _members.Count == 0 ? CloseAsync() : Task.CompletedTask;

    /// <summary>Reserva la conexión para la pestaña; false si ya está reservada.</summary>
    public bool TryAcquire(QueryTab tab)
    {
        if (Owner != null) return false;
        Owner = tab;
        return true;
    }

    public void Release(QueryTab tab)
    {
        if (Owner != tab) return;
        Owner = null;
        _lastUsed = Environment.TickCount64;
        // Todas se cerraron mientras se ejecutaba: lo que se haya abierto entre tanto ya no lo usa nadie.
        if (_members.Count == 0) _ = CloseAsync();
        Released?.Invoke();
    }

    /// <summary>
    /// Deja la conexión abierta y utilizable. Una conexión que lleva un rato sin usarse puede haber muerto sin que
    /// el controlador lo sepa (el servidor la cerró por inactividad, se cayó el túnel SSH, se cortó la red): antes
    /// de ejecutar se comprueba y, si no responde, se abre otra, sin que haya que desconectar y volver a conectar.
    /// Devuelve true si la anterior se perdió, y con ella lo que era propio de la sesión.
    /// </summary>
    public async Task<bool> EnsureOpenAsync(CancellationToken token)
    {
        await WaitIdleAsync();

        if (_conn is { State: System.Data.ConnectionState.Open } current)
        {
            bool recent = Environment.TickCount64 - _lastUsed < IdleCheckSeconds * 1000;
            if (recent || await IsAliveAsync(current))
            {
                _lastUsed = Environment.TickCount64;
                return false;
            }
        }

        Drop();
        bool reopened = _lost;
        try
        {
            await OpenNewAsync(token);
        }
        catch (Exception) when (reopened && Profile.UseSsh && !token.IsCancellationRequested)
        {
            // El túnel SSH puede haber quedado a medio caer: se descarta y se prueba una vez con uno nuevo.
            // Solo si antes había conexión (las credenciales ya funcionaron): un primer intento fallido no se
            // repite, para no doblar los intentos con una contraseña incorrecta.
            Drop();
            SshTunnels.Close(Profile);
            await OpenNewAsync(token);
        }
        _lost = false;
        _lastUsed = Environment.TickCount64;
        return reopened;
    }

    private async Task OpenNewAsync(CancellationToken token)
    {
        _conn = Profile.CreateConnection(Database);
        // Los mensajes van a la ejecución en curso, sea cual sea la pestaña que abrió la conexión.
        if (_conn is Microsoft.Data.SqlClient.SqlConnection sqlServer)
            sqlServer.InfoMessage += (_, e) => ServerMessages?.AppendLine(e.Message);
        if (_conn is AdoNetCore.AseClient.AseConnection sybase)
            sybase.InfoMessage += (_, e) => ServerMessages?.AppendLine((e.Message ?? "").TrimEnd('\r', '\n'));
        await Db.OpenAsync(_conn, token);
        _opened = true;
    }

    /// <summary>Suelta la conexión sin esperar a que se cierre: si está caída, cerrarla puede tardar.</summary>
    public void Drop()
    {
        _lost |= _opened;
        _ = CloseCurrentAsync();
    }

    /// <summary>Cierra la sesión a propósito: no queda nada que avisar.</summary>
    private Task CloseAsync()
    {
        _lost = false;
        return CloseCurrentAsync();
    }

    private Task CloseCurrentAsync()
    {
        var conn = _conn;
        _conn = null;
        _opened = false;
        return conn == null ? Task.CompletedTask
            : Task.Run(async () => { try { await conn.DisposeAsync(); } catch { } });
    }

    /// <summary>
    /// Una consulta mínima si la sesión está libre, para que el servidor no la cierre por inactividad y se pierdan
    /// sus tablas temporales. Si no responde, se suelta y la próxima ejecución lo avisa.
    /// </summary>
    public Task KeepAliveAsync()
    {
        if (Owner != null || _keepAlive is { IsCompleted: false } || _conn is not { State: System.Data.ConnectionState.Open } conn)
            return _keepAlive ?? Task.CompletedTask;
        return _keepAlive = PingOrDropAsync(conn);

        async Task PingOrDropAsync(DbConnection connection)
        {
            if (await IsAliveAsync(connection)) _lastUsed = Environment.TickCount64;
            else if (_conn == connection) Drop();
        }
    }

    /// <summary>¿Responde la conexión? Una consulta mínima con un límite de tiempo corto.</summary>
    private async Task<bool> IsAliveAsync(DbConnection conn)
    {
        if (Profile.Kind == DbKind.Sqlite) return true;   // un archivo local no se cae por inactividad
        var ping = Task.Run(async () =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1";
            cmd.CommandTimeout = PingTimeoutSeconds;
            await cmd.ExecuteScalarAsync();
        });
        if (await Task.WhenAny(ping, Task.Delay(TimeSpan.FromSeconds(PingTimeoutSeconds))) != ping)
        {
            _ = ping.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);   // terminará (o fallará) al soltar la conexión
            return false;
        }
        try
        {
            await ping;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>La base de datos en la que está la conexión (un USE la cambia), o null si no se puede saber.</summary>
    public async Task<string?> ReadCurrentDatabaseAsync()
    {
        try
        {
            // SQLite no cambia de base: siempre es "main".
            if (Profile.Kind == DbKind.Sqlite || _conn is not { State: System.Data.ConnectionState.Open } conn) return null;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = Db.IsTSql(Profile.Kind) ? "SELECT DB_NAME()" : "SELECT DATABASE()";
            return (await cmd.ExecuteScalarAsync() as string)?.Trim();
        }
        catch
        {
            return null;
        }
    }
}
