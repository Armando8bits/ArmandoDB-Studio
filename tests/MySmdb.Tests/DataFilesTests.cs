using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MySmdb.Tests;

/// <summary>
/// Los archivos de datos del usuario (conexiones, sesiones, opciones): que las contraseñas no se guarden en claro y
/// que un archivo dañado, a medias o en uso no haga perder lo que ya había.
/// </summary>
[Collection("Ejecución de consultas")]   // comparten los archivos de la carpeta de datos con otras pruebas
public sealed class DataFilesTests : IDisposable
{
    private static readonly string Folder = App.DataFolder;
    private static string Connections => Path.Combine(Folder, "connections.json");
    private static string Sessions => Path.Combine(Folder, "sessions.json");
    private static string Settings => Path.Combine(Folder, "settings.json");

    private readonly Dictionary<string, byte[]?> _original = new();

    public DataFilesTests()
    {
        // Lo que hubiera en esos archivos vuelve a su sitio al terminar: otras pruebas guardan ahí sus conexiones.
        foreach (string path in new[] { Connections, Sessions, Settings })
        {
            _original[path] = File.Exists(path) ? File.ReadAllBytes(path) : null;
            File.Delete(path);
            DeleteCopies(path);
        }
    }

    public void Dispose()
    {
        foreach (var (path, bytes) in _original)
        {
            DeleteCopies(path);
            File.Delete(path + ".tmp");
            if (bytes == null) File.Delete(path);
            else File.WriteAllBytes(path, bytes);
        }
    }

    private static string[] Copies(string path) => Directory.GetFiles(Folder, Path.GetFileName(path) + ".corrupto-*");

    private static void DeleteCopies(string path)
    {
        foreach (string copy in Copies(path)) File.Delete(copy);
    }

    private static ConnectionProfile Profile(string alias, string password = "", string sshPassword = "", string passphrase = "") => new()
    {
        Kind = DbKind.SqlServer, Host = "srv-" + alias, Port = 1433, User = "sa", Database = "ventas", Alias = alias,
        Password = password, SshPassword = sshPassword, SshPassphrase = passphrase, UseSsh = sshPassword.Length > 0, SshHost = "bastion",
    };

    // ---------- Conexiones: contraseñas ----------

    private const string Secret = "Secreta-ñ¡123!", SshSecret = "ssh-clave-9876", Phrase = "frase de paso 5555";

    [Fact]
    public void Lo_guardado_se_lee_igual_con_sus_tres_contrasenas()
    {
        ProfileStore.Save(Profile("a", Secret, SshSecret, Phrase), rememberPassword: true);

        var read = Assert.Single(ProfileStore.Load());

        Assert.Equal(("a", "srv-a", 1433u, "sa", "ventas"), (read.Alias, read.Host, read.Port, read.User, read.Database));
        Assert.Equal((Secret, SshSecret, Phrase), (read.Password, read.SshPassword, read.SshPassphrase));
        Assert.True(read.UseSsh);
    }

    [Fact]
    public void Ninguna_contrasena_queda_en_claro_en_el_archivo()
    {
        ProfileStore.Save(Profile("a", Secret, SshSecret, Phrase), rememberPassword: true);
        string file = File.ReadAllText(Connections);
        var raw = File.ReadAllBytes(Connections);

        foreach (string secret in new[] { Secret, SshSecret, Phrase })
        {
            Assert.DoesNotContain(secret, file);
            Assert.DoesNotContain(secret, JsonDocument.Parse(file).RootElement.ToString());
            // Ni siquiera codificadas de forma reversible a la vista (base64 del texto o UTF-16).
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), file);
            Assert.False(Contains(raw, Encoding.Unicode.GetBytes(secret)));
        }

        // Lo que hay son bloques cifrados: no se descifran como texto sin más.
        using var doc = JsonDocument.Parse(file);
        var entry = doc.RootElement[0];
        foreach (string property in new[] { "ProtectedPassword", "ProtectedSshPassword", "ProtectedSshPassphrase" })
        {
            byte[] blob = Convert.FromBase64String(entry.GetProperty(property).GetString()!);
            Assert.True(blob.Length > 40);
            Assert.False(Contains(blob, Encoding.UTF8.GetBytes(Secret)) || Contains(blob, Encoding.UTF8.GetBytes(SshSecret)));
        }
        Assert.False(entry.TryGetProperty("Password", out _));
        Assert.False(entry.TryGetProperty("SshPassword", out _));
        Assert.False(entry.TryGetProperty("SshPassphrase", out _));
    }

    private static bool Contains(byte[] haystack, byte[] needle) =>
        needle.Length > 0 && haystack.AsSpan().IndexOf(needle) >= 0;

    [Fact]
    public void Sin_recordar_no_se_guarda_ninguna_contrasena_ni_su_bloque()
    {
        ProfileStore.Save(Profile("a", Secret, SshSecret, Phrase), rememberPassword: false);

        using var doc = JsonDocument.Parse(File.ReadAllText(Connections));
        var entry = doc.RootElement[0];
        Assert.All(new[] { "ProtectedPassword", "ProtectedSshPassword", "ProtectedSshPassphrase" },
            property => Assert.True(!entry.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null));
        var read = Assert.Single(ProfileStore.Load());
        Assert.Equal(("", "", ""), (read.Password, read.SshPassword, read.SshPassphrase));
        Assert.DoesNotContain(Secret, File.ReadAllText(Connections));
    }

    [Fact]
    public void Dejar_de_recordar_borra_la_contrasena_que_ya_estaba_guardada()
    {
        ProfileStore.Save(Profile("a", Secret), rememberPassword: true);
        Assert.Equal(Secret, Assert.Single(ProfileStore.Load()).Password);

        ProfileStore.Save(Profile("a", Secret), rememberPassword: false);

        Assert.Equal("", Assert.Single(ProfileStore.Load()).Password);
        using var doc = JsonDocument.Parse(File.ReadAllText(Connections));
        Assert.False(doc.RootElement[0].TryGetProperty("ProtectedPassword", out var blob) && blob.ValueKind == JsonValueKind.String);
    }

    [Fact]
    public void Solo_con_contrasena_de_base_no_se_inventa_un_bloque_para_el_ssh()
    {
        ProfileStore.Save(Profile("a", Secret), rememberPassword: true);

        using var doc = JsonDocument.Parse(File.ReadAllText(Connections));
        Assert.False(doc.RootElement[0].TryGetProperty("ProtectedSshPassword", out var blob) && blob.ValueKind == JsonValueKind.String);
    }

    [Theory]
    [InlineData("AAAA")]                    // base64 válido, pero no es un bloque de DPAPI (p. ej. de otro usuario o equipo)
    [InlineData("esto no es base64!!")]
    [InlineData("")]
    public void Un_bloque_que_no_se_puede_descifrar_deja_la_contrasena_vacia_sin_romper_nada(string blob)
    {
        File.WriteAllText(Connections, $$"""[{ "Alias": "a", "Host": "h", "ProtectedPassword": "{{blob}}", "ProtectedSshPassphrase": "{{blob}}" }]""");

        var read = Assert.Single(ProfileStore.Load());

        Assert.Equal(("a", "h", "", ""), (read.Alias, read.Host, read.Password, read.SshPassphrase));
        Assert.Empty(Copies(Connections));   // no es un archivo dañado: solo una contraseña ilegible
    }

    // ---------- Conexiones: archivo dañado ----------

    [Theory]
    [InlineData("esto no es json")]
    [InlineData("[{ \"Alias\": \"a\", ")]                  // cortado a mitad (apagón, disco lleno)
    [InlineData("{ \"Alias\": \"a\" }")]                   // un objeto en vez de una lista
    [InlineData("[1, 2, 3]")]
    [InlineData("[{ \"Alias\": \"a\", \"Port\": -5 }]")]   // un valor imposible
    public void Un_archivo_de_conexiones_dañado_se_lee_vacio_y_se_conserva_una_copia(string content)
    {
        File.WriteAllText(Connections, content);

        Assert.Empty(ProfileStore.Load());

        var copy = Assert.Single(Copies(Connections));
        Assert.Equal(content, File.ReadAllText(copy));
    }

    [Fact]
    public void Guardar_tras_un_archivo_dañado_no_pierde_lo_que_habia_porque_queda_su_copia()
    {
        const string old = """[{ "Alias": "importante", "Host": "prod", "Kind": "Marciano" }]""";   // un valor que ya no se entiende
        File.WriteAllText(Connections, old);

        ProfileStore.Save(Profile("nueva"), rememberPassword: false);

        Assert.Equal(new[] { "nueva" }, ProfileStore.Load().Select(p => p.Name).ToArray());
        Assert.Equal(old, File.ReadAllText(Assert.Single(Copies(Connections))));
    }

    [Fact]
    public void Una_conexion_dañada_no_se_lleva_por_delante_a_las_demas()
    {
        File.WriteAllText(Connections, """
            [
              { "Alias": "buena1", "Host": "a" },
              { "Alias": "mala", "Kind": "Marciano" },
              null,
              { "Alias": "buena2", "Host": "b", "Port": 99999999999 },
              { "Alias": "buena3", "Host": "c" }
            ]
            """);

        Assert.Equal(new[] { "buena1", "buena3" }, ProfileStore.Load().Select(p => p.Name).ToArray());
        Assert.Single(Copies(Connections));
    }

    [Fact]
    public void Leer_muchas_veces_un_archivo_dañado_no_llena_la_carpeta_de_copias()
    {
        File.WriteAllText(Connections, "dañado");
        for (int i = 0; i < 25; i++) ProfileStore.Load();
        Assert.Single(Copies(Connections));

        // Y con distintos contenidos dañados, solo se guardan las últimas.
        for (int i = 0; i < 8; i++)
        {
            File.WriteAllText(Connections, "dañado " + i);
            ProfileStore.Load();
            Thread.Sleep(5);
        }
        Assert.InRange(Copies(Connections).Length, 1, DataFiles.KeptCopies);
        Assert.Contains(Copies(Connections), c => File.ReadAllText(c) == "dañado 7");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t ")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Un_archivo_vacio_o_sin_conexiones_no_es_un_error(string content)
    {
        File.WriteAllText(Connections, content);

        Assert.Empty(ProfileStore.Load());
        Assert.Empty(Copies(Connections));
    }

    [Fact]
    public void Sin_archivo_no_hay_conexiones_y_borrar_algo_que_no_existe_no_cambia_nada()
    {
        Assert.Empty(ProfileStore.Load());
        ProfileStore.Delete("no existe");
        Assert.Empty(ProfileStore.Load());

        ProfileStore.Save(Profile("a"), rememberPassword: false);
        ProfileStore.Delete("no existe");
        Assert.Equal(new[] { "a" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    // ---------- Conexiones: archivo en uso ----------

    [Fact]
    public void Con_el_archivo_en_uso_no_se_guarda_encima_y_se_avisa()
    {
        ProfileStore.Save(Profile("a", Secret), rememberPassword: true);
        string before = File.ReadAllText(Connections);

        using (new FileStream(Connections, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => ProfileStore.Save(Profile("b"), rememberPassword: false));
            Assert.Throws<IOException>(() => ProfileStore.Delete("a"));
            Assert.Empty(ProfileStore.Load());   // para mostrar, vacío; pero nada se escribe
        }

        Assert.Equal(before, File.ReadAllText(Connections));
        Assert.Equal(Secret, Assert.Single(ProfileStore.Load()).Password);
        Assert.Empty(Copies(Connections));   // un archivo en uso no es un archivo dañado
    }

    /// <summary>
    /// Otro programa (un antivirus, un editor) lo tiene abierto de forma que no se puede leer pero sí reemplazar:
    /// Windows no lo impediría, así que solo evita perder las conexiones el propio programa, negándose a escribir.
    /// </summary>
    private static FileStream Unreadable(string path) => new(path, FileMode.Open, FileAccess.Write, FileShare.Write | FileShare.Delete);

    [Fact]
    public void Con_el_archivo_ilegible_pero_reemplazable_las_conexiones_no_se_pisan()
    {
        ProfileStore.Save(Profile("a", Secret), rememberPassword: true);
        string before = File.ReadAllText(Connections);

        using (Unreadable(Connections))
        {
            Assert.Throws<IOException>(() => ProfileStore.Save(Profile("b"), rememberPassword: false));
            Assert.Throws<IOException>(() => ProfileStore.Delete("a"));
        }

        Assert.Equal(before, File.ReadAllText(Connections));
        Assert.Equal(new[] { "a" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Con_el_archivo_ilegible_pero_reemplazable_las_sesiones_no_se_pisan()
    {
        SaveSession("a", "uno.sql");
        string before = File.ReadAllText(Sessions);

        using (Unreadable(Sessions))
        {
            SaveSession("b", "dos.sql");
            SessionStore.Rename("a", "z");
        }

        Assert.Equal(before, File.ReadAllText(Sessions));
        Assert.Single(SessionStore.Load("a"));
    }

    [Fact]
    public void Si_el_archivo_se_libera_enseguida_se_guarda_sin_perder_nada()
    {
        ProfileStore.Save(Profile("a"), rememberPassword: false);
        var holder = new FileStream(Connections, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Run(async () => { await Task.Delay(120); holder.Dispose(); });

        try
        {
            ProfileStore.Save(Profile("b"), rememberPassword: false);
        }
        finally
        {
            release.Wait();   // pase lo que pase, que el archivo quede libre para las demás pruebas
        }

        Assert.Equal(new[] { "b", "a" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Escribir_no_deja_archivos_temporales_y_un_resto_de_un_apagon_no_estorba()
    {
        File.WriteAllText(Connections + ".tmp", "resto a medias de un apagón");

        ProfileStore.Save(Profile("a"), rememberPassword: false);
        ProfileStore.Save(Profile("b"), rememberPassword: false);

        Assert.False(File.Exists(Connections + ".tmp"));
        Assert.Equal(new[] { "b", "a" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    // ---------- Conexiones: reglas de guardado ----------

    [Fact]
    public void Guardar_con_el_mismo_nombre_reemplaza_sin_distinguir_mayusculas_y_la_ultima_va_primero()
    {
        ProfileStore.Save(Profile("Ventas"), rememberPassword: false);
        ProfileStore.Save(Profile("compras"), rememberPassword: false);
        var again = Profile("VENTAS");
        again.Host = "otro";

        ProfileStore.Save(again, rememberPassword: false);

        var all = ProfileStore.Load();
        Assert.Equal(new[] { "VENTAS", "compras" }, all.Select(p => p.Name).ToArray());
        Assert.Equal("otro", all[0].Host);
    }

    [Fact]
    public void Al_cambiar_el_nombre_de_una_conexion_la_antigua_desaparece()
    {
        ProfileStore.Save(Profile("viejo"), rememberPassword: false);

        ProfileStore.Save(Profile("nuevo"), rememberPassword: false, replaces: "viejo");

        Assert.Equal(new[] { "nuevo" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Borrar_no_distingue_mayusculas_y_solo_quita_esa()
    {
        ProfileStore.Save(Profile("a"), rememberPassword: false);
        ProfileStore.Save(Profile("b"), rememberPassword: false);

        ProfileStore.Delete("A");

        Assert.Equal(new[] { "b" }, ProfileStore.Load().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Los_valores_poco_comunes_sobreviven_a_guardar_y_leer()
    {
        var odd = new ConnectionProfile
        {
            Kind = DbKind.Sqlite, FilePath = @"C:\datos\mi base ñ (copia).db", Alias = "Ünïcode \"comillas\" y \\ barra",
            Password = "contraseña con \"comillas\", \\ barras y\nsalto", IsProduction = true, SshHostKey = "SHA256:abc/+=",
        };

        ProfileStore.Save(odd, rememberPassword: true);

        var read = Assert.Single(ProfileStore.Load());
        Assert.Equal((odd.FilePath, odd.Alias, odd.Password, true, odd.SshHostKey), (read.FilePath, read.Alias, read.Password, read.IsProduction, read.SshHostKey));
    }

    // ---------- Sesiones ----------

    private static void SaveSession(string connection, params string[] files) =>
        SessionStore.Save(new Dictionary<string, List<SessionTab>> { [connection] = files.Select(f => new SessionTab { Path = f }).ToList() });

    [Fact]
    public void Las_sesiones_se_guardan_por_conexion_y_se_renombran()
    {
        SaveSession("a", "uno.sql", "dos.sql");
        SaveSession("b", "tres.sql");

        Assert.Equal(new[] { "uno.sql", "dos.sql" }, SessionStore.Load("a").Select(t => t.Path).ToArray());
        Assert.Empty(SessionStore.Load("no existe"));

        SessionStore.Rename("a", "z");
        SessionStore.Rename("no existe", "y");
        SessionStore.Rename("z", "z");

        Assert.Empty(SessionStore.Load("a"));
        Assert.Equal(2, SessionStore.Load("z").Count);
        Assert.Single(SessionStore.Load("b"));
    }

    [Theory]
    [InlineData("esto no es json")]
    [InlineData("{ \"a\": [ { \"Path\": ")]
    [InlineData("[1, 2]")]
    public void Un_archivo_de_sesiones_dañado_se_lee_vacio_y_se_conserva_una_copia(string content)
    {
        File.WriteAllText(Sessions, content);

        Assert.Empty(SessionStore.Load("a"));

        Assert.Equal(content, File.ReadAllText(Assert.Single(Copies(Sessions))));
    }

    [Fact]
    public void Guardar_tras_una_sesion_dañada_deja_la_copia_de_lo_que_habia()
    {
        const string old = """{ "a": [ { "Path": "uno.sql" } ], "b": "esto no es una lista" ]""";
        File.WriteAllText(Sessions, old);

        SaveSession("c", "nuevo.sql");

        Assert.Single(SessionStore.Load("c"));
        Assert.Equal(old, File.ReadAllText(Assert.Single(Copies(Sessions))));
    }

    [Fact]
    public void La_sesion_dañada_de_una_conexion_no_se_lleva_por_delante_a_las_demas()
    {
        File.WriteAllText(Sessions, """{ "buena": [ { "Path": "uno.sql", "Pinned": true } ], "mala": "no es una lista", "otra": [ { "Path": "dos.sql" } ] }""");

        Assert.Equal("uno.sql", Assert.Single(SessionStore.Load("buena")).Path);
        Assert.Equal("dos.sql", Assert.Single(SessionStore.Load("otra")).Path);
        Assert.Empty(SessionStore.Load("mala"));
    }

    [Fact]
    public void Las_pestañas_sin_ruta_o_nulas_se_leen_como_pestañas_sin_archivo()
    {
        File.WriteAllText(Sessions, """{ "a": [ { "Path": null, "Text": "SELECT 1" }, null, { "Text": "SELECT 2" } ] }""");

        var tabs = SessionStore.Load("a");

        Assert.Equal(new[] { "SELECT 1", "SELECT 2" }, tabs.Select(t => t.Text).ToArray());
        Assert.All(tabs, tab => Assert.Equal("", tab.Path));   // nunca null: el resto del código asume texto
    }

    [Fact]
    public void Con_el_archivo_de_sesiones_en_uso_no_se_escribe_encima()
    {
        SaveSession("a", "uno.sql");
        string before = File.ReadAllText(Sessions);

        using (new FileStream(Sessions, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            SaveSession("b", "dos.sql");      // las sesiones son secundarias: no se lanza error, simplemente no se escribe
            SessionStore.Rename("a", "z");
        }

        Assert.Equal(before, File.ReadAllText(Sessions));
        Assert.Single(SessionStore.Load("a"));
        Assert.Empty(Copies(Sessions));
    }

    // ---------- Opciones ----------

    private static AppSettings LoadSettings() =>
        (AppSettings)typeof(AppSettings).GetMethod("Load", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!;

    [Fact]
    public void Sin_archivo_las_opciones_son_las_de_fabrica()
    {
        var settings = LoadSettings();

        Assert.Equal(("Consolas", true, true, 90), (settings.EditorFont, settings.ShowMenuBar, settings.ShowToolBar, settings.HistoryRetentionDays));
    }

    [Fact]
    public void Las_opciones_guardadas_se_leen_igual_y_sin_dejar_temporales()
    {
        var settings = new AppSettings { EditorFont = "Cascadia Code", EditorFontSize = 17, Theme = "Dark", ShowMenuBar = false, RecentFiles = { @"C:\sql\a.sql" } };
        settings.Save();

        var read = LoadSettings();

        Assert.Equal(("Cascadia Code", 17.0, "Dark", false), (read.EditorFont, read.EditorFontSize, read.Theme, read.ShowMenuBar));
        Assert.Equal(new[] { @"C:\sql\a.sql" }, read.RecentFiles);
        Assert.False(File.Exists(Settings + ".tmp"));
    }

    [Theory]
    [InlineData("esto no es json")]
    [InlineData("{ \"EditorFontSize\": \"grande\" }")]      // un valor del tipo equivocado
    [InlineData("{ \"ShowMenuBar\": fals")]                  // cortado a mitad
    public void Unas_opciones_dañadas_vuelven_a_las_de_fabrica_y_se_conserva_una_copia(string content)
    {
        File.WriteAllText(Settings, content);

        var settings = LoadSettings();

        Assert.Equal(("Consolas", true), (settings.EditorFont, settings.ShowMenuBar));
        Assert.Equal(content, File.ReadAllText(Assert.Single(Copies(Settings))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    public void Unas_opciones_vacias_no_son_un_error(string content)
    {
        File.WriteAllText(Settings, content);

        Assert.Equal("Consolas", LoadSettings().EditorFont);
        Assert.Empty(Copies(Settings));
    }

    [Fact]
    public void Con_el_archivo_de_opciones_en_uso_se_empieza_con_las_de_fabrica_sin_tocarlo()
    {
        new AppSettings { EditorFont = "Cascadia Code" }.Save();
        string before = File.ReadAllText(Settings);

        using (new FileStream(Settings, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal("Consolas", LoadSettings().EditorFont);

        Assert.Equal(before, File.ReadAllText(Settings));
        Assert.Empty(Copies(Settings));
    }
}
