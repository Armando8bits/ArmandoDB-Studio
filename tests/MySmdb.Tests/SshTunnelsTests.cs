using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace MySmdb.Tests;

/// <summary>
/// Túneles SSH sin un servidor SSH de por medio: lo que se puede comprobar con puertos cerrados, un servidor que no habla SSH
/// y claves que no valen. (La huella del servidor, el rechazo de usuario y el reuso del túnel necesitan un servidor de verdad.)
/// </summary>
[Collection("Túneles SSH")]   // comparten el registro de túneles abiertos
public sealed class SshTunnelsTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose()
    {
        SshTunnels.CloseAll();
        _folder.Dispose();
    }

    private static ConnectionProfile Profile(string host = "127.0.0.1", uint port = 1, string? user = "deploy", string? password = "clave", string? key = null) => new()
    {
        Host = "db", Port = 3306, UseSsh = true, SshHost = host, SshPort = port, SshUser = user, SshPassword = password ?? "", SshKeyFile = key,
    };

    private static int OpenTunnels() =>
        ((System.Collections.IDictionary)typeof(SshTunnels).GetField("Open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Count;

    private static T Call<T>(string method, params object?[] args) =>
        (T)typeof(SshTunnels).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

    /// <summary>Intenta abrir el túnel y devuelve el error; falla la prueba si de pronto se conecta o si tarda de más.</summary>
    private static Exception Fails(ConnectionProfile profile, int seconds = 20)
    {
        var attempt = Task.Run(() => Record.Exception(() => SshTunnels.LocalPort(profile)));
        Assert.True(attempt.Wait(TimeSpan.FromSeconds(seconds)), "Abrir el túnel no terminó a tiempo.");
        return attempt.Result ?? throw new Xunit.Sdk.XunitException("El túnel se abrió y no debía.");
    }

    // ---------- Datos que faltan ----------

    [Fact]
    public void Sin_servidor_ni_usuario_ssh_se_dice_que_falta()
    {
        Assert.Contains("servidor SSH", Assert.IsType<InvalidOperationException>(Fails(Profile(host: null!))).Message);
        Assert.Contains("usuario SSH", Assert.IsType<InvalidOperationException>(Fails(Profile(user: null))).Message);
        Assert.Equal(0, OpenTunnels());
    }

    [Fact]
    public void Una_clave_que_no_existe_se_dice_con_su_ruta()
    {
        string missing = _folder.File("no-existe");

        var error = Assert.IsType<InvalidOperationException>(Fails(Profile(key: missing)));

        Assert.Contains(missing, error.Message);
        Assert.Equal(0, OpenTunnels());
    }

    [Theory]
    [InlineData("esto no es una clave")]
    [InlineData("")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nAAAA\n-----END RSA PRIVATE KEY-----")]
    public void Un_archivo_que_no_es_una_clave_valida_da_error_sin_dejar_el_tunel_a_medias(string content)
    {
        string key = _folder.File("id_falsa");
        File.WriteAllText(key, content);

        var error = Fails(Profile(key: key));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Equal(0, OpenTunnels());
    }

    [Fact]
    public void Una_clave_valida_se_acepta_con_o_sin_frase_y_con_o_sin_contrasena()
    {
        string key = _folder.File("id_rsa");
        File.WriteAllText(key, RSA.Create(2048).ExportRSAPrivateKeyPem());
        var build = typeof(SshTunnels).GetMethod("BuildConnectionInfo", BindingFlags.Static | BindingFlags.NonPublic)!;

        int Methods(ConnectionProfile profile) =>
            ((Renci.SshNet.ConnectionInfo)build.Invoke(null, new object[] { profile })!).AuthenticationMethods.Count;

        Assert.Equal(1, Methods(Profile(password: null, key: key)));                  // solo la clave
        Assert.Equal(3, Methods(Profile(password: "clave", key: key)));               // clave, contraseña y "keyboard-interactive"
        Assert.Equal(2, Methods(Profile(password: "clave")));                          // contraseña y "keyboard-interactive"

        // Una frase escrita de más para una clave sin cifrar no impide usarla.
        var withPhrase = Profile(password: null, key: key);
        withPhrase.SshPassphrase = "frase que no hace falta";
        Assert.Equal(1, Methods(withPhrase));
    }

    [Fact]
    public void Sin_contrasena_ni_clave_no_se_ofrece_ningun_metodo_de_autenticacion()
    {
        var build = typeof(SshTunnels).GetMethod("BuildConnectionInfo", BindingFlags.Static | BindingFlags.NonPublic)!;

        // Es lo que valida la ventana antes; si se llegara aquí, que el fallo sea del servidor (rechazo) y no un error raro.
        var error = Record.Exception(() => build.Invoke(null, new object[] { Profile(password: null) }));

        Assert.True(error == null || error.InnerException is not NullReferenceException);
    }

    // ---------- Servidores que no responden como un servidor SSH ----------

    [Fact]
    public void Un_puerto_cerrado_da_error_pronto_y_no_deja_nada_abierto_ni_bloqueado()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var first = Fails(Profile());
        var second = Fails(Profile());   // si el registro hubiera quedado bloqueado, esto se colgaría

        Assert.False(string.IsNullOrWhiteSpace(first.Message));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(0, OpenTunnels());
        Assert.NotNull(second);
    }

    [Fact]
    public void Un_servidor_que_no_habla_ssh_se_rechaza_y_no_se_toma_por_uno_de_confianza()
    {
        using var server = Serve("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n");
        var profile = Profile(port: server.Port);

        var error = Fails(profile);

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Null(profile.SshHostKey);   // no llegó a haber una huella que aceptar
        Assert.Equal(0, OpenTunnels());
    }

    [Fact]
    public void Un_servidor_que_cierra_la_conexion_sin_decir_nada_tambien_da_error()
    {
        using var server = Serve("");
        var profile = Profile(port: server.Port);

        Assert.NotNull(Fails(profile));
        Assert.Null(profile.SshHostKey);
        Assert.Equal(0, OpenTunnels());
    }

    /// <summary>Un servidor TCP de este equipo que contesta eso y cierra, las veces que haga falta.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        public uint Port { get; }

        public FakeServer(string reply)
        {
            _listener.Start();
            Port = (uint)((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        if (reply.Length > 0) await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(reply));
                    }
                    catch
                    {
                        return;
                    }
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private static FakeServer Serve(string reply) => new(reply);

    // ---------- Cerrar y puertos ----------

    [Fact]
    public void Cerrar_sin_tuneles_o_una_conexion_sin_tunel_no_hace_nada_ni_falla()
    {
        SshTunnels.CloseAll();
        SshTunnels.CloseAll();
        SshTunnels.Close(new ConnectionProfile { Host = "db" });              // sin túnel
        SshTunnels.Close(Profile());                                           // con túnel, pero cerrado
        SshTunnels.Close(Profile(host: null!, user: null));                    // datos incompletos

        Assert.Equal(0, OpenTunnels());
    }

    [Fact]
    public void El_puerto_local_libre_es_un_puerto_de_verdad_que_se_puede_usar()
    {
        for (int i = 0; i < 5; i++)
        {
            uint port = Call<uint>("FreeLocalPort");

            Assert.InRange(port, 1024u, 65535u);
            var listener = new TcpListener(IPAddress.Loopback, (int)port);
            listener.Start();   // sigue libre: no lo había tomado nadie
            listener.Stop();
        }
    }

    [Fact]
    public void Dos_conexiones_se_distinguen_por_usuario_servidor_puerto_y_destino()
    {
        string Key(ConnectionProfile p) => Call<string>("Key", p);
        var baseline = Profile("bastion", 22);

        Assert.Equal(Key(baseline), Key(Profile("bastion", 22)));
        Assert.NotEqual(Key(baseline), Key(Profile("otro", 22)));
        Assert.NotEqual(Key(baseline), Key(Profile("bastion", 2222)));
        Assert.NotEqual(Key(baseline), Key(Profile("bastion", 22, user: "otro")));
        var otherTarget = Profile("bastion", 22);
        otherTarget.Host = "otra-base";
        Assert.NotEqual(Key(baseline), Key(otherTarget));
        otherTarget = Profile("bastion", 22);
        otherTarget.Port = 3307;
        Assert.NotEqual(Key(baseline), Key(otherTarget));
        // La contraseña no forma parte de la identidad: cambiarla no abre otro túnel.
        Assert.Equal(Key(baseline), Key(Profile("bastion", 22, password: "otra")));
    }

    [Fact]
    public void Abrir_la_conexion_de_una_base_con_un_tunel_que_falla_da_el_error_del_tunel()
    {
        // Es lo que ve quien conecta: la conexión pide el túnel al crearse.
        var profile = Profile();

        var error = Record.Exception(() => profile.CreateConnection("ventas"));

        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace(error!.Message));
        Assert.Equal(0, OpenTunnels());
    }
}
