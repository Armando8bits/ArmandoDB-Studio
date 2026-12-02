using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using static MySmdb.Tests.SessionRuns;

namespace MySmdb.Tests;

/// <summary>La ventana de conexión: qué datos acepta, cómo avisa de lo que falta y qué hace al probar una conexión que falla.</summary>
public class ConnectionDialogValidationTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int MySql = 0, Sqlite = 1, SqlServer = 2, Sybase = 3;

    /// <summary>El diálogo con sus controles a mano, sin mostrarlo en pantalla.</summary>
    private sealed class Form
    {
        public ConnectionDialog Dialog { get; } = new();
        public T Get<T>(string name) where T : class => (T)Dialog.FindName(name);
        public TextBox Host => Get<TextBox>("HostBox");
        public TextBox Port => Get<TextBox>("PortBox");
        public TextBox User => Get<TextBox>("UserBox");
        public TextBox Name => Get<TextBox>("NameBox");
        public TextBox Database => Get<TextBox>("DatabaseBox");
        public TextBox File => Get<TextBox>("FileBox");
        public PasswordBox Password => Get<PasswordBox>("PasswordBox");
        public CheckBox Ssh => Get<CheckBox>("SshCheck");
        public TextBox SshHost => Get<TextBox>("SshHostBox");
        public TextBox SshPort => Get<TextBox>("SshPortBox");
        public TextBox SshUser => Get<TextBox>("SshUserBox");
        public TextBox SshKey => Get<TextBox>("SshKeyBox");
        public PasswordBox SshPassword => Get<PasswordBox>("SshPasswordBox");
        public PasswordBox SshPassphrase => Get<PasswordBox>("SshPassphraseBox");
        public TabControl Tabs => Get<TabControl>("ConnectionTabs");
        public ComboBox Type => Get<ComboBox>("TypeCombo");
        public string Status => Get<TextBlock>("StatusLine").Text;

        public Form(int type = MySql)
        {
            Type.SelectedIndex = type;
            Host.Text = "localhost";
            Port.Text = type switch { SqlServer => "1433", Sybase => "5000", _ => "3306" };
            User.Text = "root";
        }

        public ConnectionProfile? Build() => (ConnectionProfile?)typeof(ConnectionDialog).GetMethod("BuildProfile", Private)!.Invoke(Dialog, null);

        /// <summary>Activa el túnel con datos válidos (contraseña SSH).</summary>
        public void UseTunnel()
        {
            Ssh.IsChecked = true;
            SshHost.Text = "bastion";
            SshPort.Text = "22";
            SshUser.Text = "deploy";
            SshPassword.Password = "clave";
        }
    }

    // ---------- Servidor ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Sin_servidor_se_pide_y_no_hay_conexion(string host) => Ui.Run(() =>
    {
        var form = new Form { Host = { Text = host } };

        Assert.Null(form.Build());

        Assert.Contains("servidor", form.Status);
        Assert.Equal(0, form.Tabs.SelectedIndex);
    });

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("3306.5")]
    [InlineData("99999999999")]
    [InlineData("3 306")]
    [InlineData("٣٣٠٦")]          // dígitos arábigos: no son un puerto
    [InlineData("0x1F")]
    public void Un_puerto_que_no_es_un_numero_de_1_a_65535_se_rechaza(string port) => Ui.Run(() =>
    {
        var form = new Form { Port = { Text = port } };

        Assert.Null(form.Build());

        Assert.Contains("puerto", form.Status);
        Assert.Contains("1 y 65535", form.Status);
    });

    [Theory]
    [InlineData("1", 1u)]
    [InlineData("65535", 65535u)]
    [InlineData("  3307  ", 3307u)]
    [InlineData("+3306", 3306u)]
    [InlineData("0042", 42u)]
    public void Un_puerto_valido_se_acepta_aunque_lleve_espacios(string text, uint expected) => Ui.Run(() =>
    {
        var form = new Form { Port = { Text = text } };

        Assert.Equal(expected, form.Build()!.Port);
    });

    [Theory]
    [InlineData(MySql)]
    [InlineData(SqlServer)]
    [InlineData(Sybase)]
    public void Sin_usuario_se_pide_salvo_con_autenticacion_de_Windows(int type) => Ui.Run(() =>
    {
        var form = new Form(type) { User = { Text = "  " } };

        Assert.Null(form.Build());
        Assert.Contains("usuario", form.Status);

        if (type != SqlServer) return;
        form.Get<CheckBox>("WindowsAuthCheck").IsChecked = true;   // entra con el usuario de Windows: no hay usuario que escribir
        var profile = form.Build()!;
        Assert.True(profile.IntegratedSecurity);
        Assert.False(form.User.IsEnabled || form.Password.IsEnabled);
    });

    [Fact]
    public void Lo_escrito_se_recorta_y_lo_opcional_vacio_queda_sin_valor() => Ui.Run(() =>
    {
        var form = new Form(SqlServer)
        {
            Name = { Text = "   " }, Host = { Text = "  srv\\inst  " }, User = { Text = " sa " }, Database = { Text = "  " },
            Password = { Password = "  con espacios  " },
        };
        form.Get<CheckBox>("ProductionCheck").IsChecked = true;

        var profile = form.Build()!;

        Assert.Equal((null, "srv\\inst", "sa", null), (profile.Alias, profile.Host, profile.User, profile.Database));
        Assert.Equal("  con espacios  ", profile.Password);   // la contraseña no se toca
        Assert.True(profile.IsProduction);
        Assert.Equal(DbKind.SqlServer, profile.Kind);
        Assert.False(profile.UseSsh);

        form.Name.Text = "  Ventas  ";
        form.Database.Text = " erp ";
        var named = form.Build()!;
        Assert.Equal(("Ventas", "erp"), (named.Alias, named.Database));
    });

    [Theory]
    [InlineData(MySql, DbKind.MySql)]
    [InlineData(SqlServer, DbKind.SqlServer)]
    [InlineData(Sybase, DbKind.Sybase)]
    public void Cada_tipo_de_base_da_su_motor(int type, DbKind kind) => Ui.Run(() =>
        Assert.Equal(kind, new Form(type).Build()!.Kind));

    // ---------- SQLite ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    [InlineData(" \"  \" ")]
    public void Sin_archivo_SQLite_se_pide(string file) => Ui.Run(() =>
    {
        var form = new Form(Sqlite) { File = { Text = file } };

        Assert.Null(form.Build());
        Assert.Contains("SQLite", form.Status);
    });

    [Fact]
    public void Una_ruta_con_caracteres_imposibles_se_rechaza_y_una_normal_se_completa() => Ui.Run(() =>
    {
        var form = new Form(Sqlite) { File = { Text = "base\0.db" } };
        Assert.Null(form.Build());
        Assert.Contains("ruta", form.Status);

        form.File.Text = "  \"datos\\mi base.db\"  ";   // entre comillas (copiada con "Copiar como ruta") y relativa
        var profile = form.Build()!;
        Assert.Equal(Path.GetFullPath("datos\\mi base.db"), profile.FilePath);
        Assert.Equal(("main", DbKind.Sqlite), (profile.Database, profile.Kind));
        Assert.True(Path.IsPathRooted(profile.FilePath));
    });

    [Fact]
    public void Con_SQLite_no_se_valida_el_servidor_ni_el_puerto() => Ui.Run(() =>
    {
        var form = new Form(Sqlite) { Host = { Text = "" }, Port = { Text = "basura" }, File = { Text = @"C:\datos\a.db" } };

        Assert.NotNull(form.Build());
    });

    // ---------- Túnel SSH ----------

    [Theory]
    [InlineData("", "22", "deploy", "clave", "servidor SSH", 1)]
    [InlineData("bastion", "", "deploy", "clave", "puerto SSH", 1)]
    [InlineData("bastion", "0", "deploy", "clave", "puerto SSH", 1)]
    [InlineData("bastion", "70000", "deploy", "clave", "puerto SSH", 1)]
    [InlineData("bastion", "22", "  ", "clave", "usuario SSH", 1)]
    [InlineData("bastion", "22", "deploy", "", "contraseña SSH o una clave", 1)]
    public void Cada_dato_del_tunel_que_falta_se_pide_y_muestra_la_pestana_del_tunel(string host, string port, string user, string password, string message, int tab) => Ui.Run(() =>
    {
        var form = new Form();
        form.UseTunnel();
        form.SshHost.Text = host;
        form.SshPort.Text = port;
        form.SshUser.Text = user;
        form.SshPassword.Password = password;
        form.Tabs.SelectedIndex = 0;

        Assert.Null(form.Build());

        Assert.Contains(message, form.Status);
        Assert.Equal(tab, form.Tabs.SelectedIndex);
    });

    [Fact]
    public void Un_dato_del_servidor_que_falta_vuelve_a_la_pestana_del_servidor_aunque_se_estuviera_en_la_del_tunel() => Ui.Run(() =>
    {
        var form = new Form { Host = { Text = "" } };
        form.UseTunnel();
        form.Tabs.SelectedIndex = 1;

        Assert.Null(form.Build());

        Assert.Equal(0, form.Tabs.SelectedIndex);
    });

    [Fact]
    public void La_clave_privada_debe_existir_y_basta_con_ella_sin_contrasena() => Ui.Run(() =>
    {
        using var folder = new TempFolder();
        var form = new Form();
        form.UseTunnel();
        form.SshPassword.Password = "";
        form.SshKey.Text = folder.File("no-existe");
        Assert.Null(form.Build());
        Assert.Contains("clave privada", form.Status);

        string key = folder.File("id_ed25519");
        File.WriteAllText(key, "clave");
        form.SshKey.Text = $"  \"{key}\"  ";   // con comillas y espacios
        var profile = form.Build()!;
        Assert.True(profile.UseSsh);
        Assert.Equal(key, profile.SshKeyFile);
        Assert.Equal(("bastion", 22u, "deploy"), (profile.SshHost, profile.SshPort, profile.SshUser));
        Assert.Equal("", profile.SshPassword);
    });

    [Fact]
    public void Con_el_tunel_apagado_sus_datos_incompletos_no_estorban() => Ui.Run(() =>
    {
        var form = new Form { SshHost = { Text = "" }, SshPort = { Text = "xx" } };
        form.Ssh.IsChecked = false;

        var profile = form.Build()!;

        Assert.False(profile.UseSsh);
        Assert.Null(profile.SshHost);
    });

    // ---------- La huella del servidor SSH ----------

    private static ConnectionProfile Saved(string host, uint port, string? hostKey) => new()
    {
        Alias = "guardada", Host = "db", UseSsh = true, SshHost = host, SshPort = port, SshUser = "deploy", SshHostKey = hostKey,
    };

    /// <summary>Carga una conexión guardada en el formulario, como al elegirla en la lista.</summary>
    private static void Select(Form form, ConnectionProfile saved)
    {
        var list = form.Get<ListBox>("SavedList");
        list.ItemsSource = new List<ConnectionProfile> { saved };
        list.SelectedItem = saved;
    }

    [Fact]
    public void La_huella_ya_aceptada_se_conserva_si_el_servidor_ssh_es_el_mismo() => Ui.Run(() =>
    {
        var form = new Form();
        Select(form, Saved("bastion", 22, "SHA256:abc"));
        form.SshPassword.Password = "clave";

        Assert.Equal("SHA256:abc", form.Build()!.SshHostKey);

        form.SshHost.Text = "otro";    // otro servidor: no se confía en la huella del anterior
        Assert.Null(form.Build()!.SshHostKey);
        form.SshHost.Text = "bastion";
        form.SshPort.Text = "2222";    // otro puerto, tampoco
        Assert.Null(form.Build()!.SshHostKey);
    });

    [Fact]
    public void Desmarcar_y_volver_a_marcar_el_tunel_olvida_la_huella_para_aceptar_una_nueva() => Ui.Run(() =>
    {
        var form = new Form();
        Select(form, Saved("bastion", 22, "SHA256:abc"));
        form.SshPassword.Password = "clave";
        Assert.Equal("SHA256:abc", form.Build()!.SshHostKey);

        form.Ssh.IsChecked = false;
        form.Ssh.IsChecked = true;
        form.SshPassword.Password = "clave";

        Assert.Null(form.Build()!.SshHostKey);
    });

    [Fact]
    public void Si_la_guardada_no_usaba_tunel_no_hay_huella_que_conservar() => Ui.Run(() =>
    {
        var form = new Form();
        Select(form, new ConnectionProfile { Alias = "sin tunel", Host = "db" });
        form.UseTunnel();

        Assert.Null(form.Build()!.SshHostKey);
    });

    // ---------- Cambiar de tipo y rellenar ----------

    [Fact]
    public void Al_cambiar_de_motor_a_mano_el_puerto_y_el_usuario_por_defecto_pasan_a_los_del_nuevo_pero_no_lo_escrito() => Ui.Run(() =>
    {
        var form = new Form();
        form.Type.SelectedIndex = SqlServer;
        Assert.Equal(("1433", "sa"), (form.Port.Text, form.User.Text));
        form.Type.SelectedIndex = Sybase;
        Assert.Equal(("5000", "sa"), (form.Port.Text, form.User.Text));
        form.Type.SelectedIndex = MySql;
        Assert.Equal(("3306", "root"), (form.Port.Text, form.User.Text));   // "sa" también es un usuario por defecto: pasa al de MySQL
    });

    [Fact]
    public void Un_puerto_o_usuario_escrito_a_mano_no_se_pisa_al_cambiar_de_motor() => Ui.Run(() =>
    {
        var form = new Form { Port = { Text = "3307" }, User = { Text = "ana" } };

        form.Type.SelectedIndex = SqlServer;

        Assert.Equal(("3307", "ana"), (form.Port.Text, form.User.Text));
    });

    [Fact]
    public void Cada_tipo_muestra_solo_su_panel_y_con_Windows_se_apagan_usuario_y_contrasena() => Ui.Run(() =>
    {
        var form = new Form();
        var server = form.Get<StackPanel>("MySqlPanel");
        var file = form.Get<Grid>("SqlitePanel");
        var windows = form.Get<CheckBox>("WindowsAuthCheck");

        form.Type.SelectedIndex = Sqlite;
        Assert.Equal((Visibility.Collapsed, Visibility.Visible), (server.Visibility, file.Visibility));
        form.Type.SelectedIndex = SqlServer;
        Assert.Equal((Visibility.Visible, Visibility.Collapsed, Visibility.Visible), (server.Visibility, file.Visibility, windows.Visibility));
        form.Type.SelectedIndex = MySql;
        Assert.Equal(Visibility.Collapsed, windows.Visibility);
        Assert.True(form.User.IsEnabled);

        form.Type.SelectedIndex = SqlServer;
        windows.IsChecked = true;
        Assert.False(form.User.IsEnabled);
        form.Type.SelectedIndex = Sybase;   // la autenticación de Windows solo existe en SQL Server
        Assert.True(form.User.IsEnabled && form.Password.IsEnabled);
    });

    [Fact]
    public void La_pestana_del_tunel_indica_si_esta_activo_y_sus_campos_se_apagan_sin_el() => Ui.Run(() =>
    {
        var form = new Form();
        var tab = form.Get<TabItem>("SshTab");
        var panel = form.Get<Grid>("SshPanel");

        Assert.Equal(("Túnel SSH", false), ((string)tab.Header, panel.IsEnabled));
        form.Ssh.IsChecked = true;
        Assert.Equal(("Túnel SSH  ✔", true), ((string)tab.Header, panel.IsEnabled));
        form.Ssh.IsChecked = false;
        Assert.False(panel.IsEnabled);
    });

    [Fact]
    public void Elegir_una_conexion_guardada_rellena_el_formulario_y_recordar_depende_de_si_guardo_la_contrasena() => Ui.Run(() =>
    {
        var form = new Form();
        var remember = form.Get<CheckBox>("RememberCheck");
        var saved = new ConnectionProfile
        {
            Kind = DbKind.SqlServer, Host = "srv", Port = 1500, User = "ana", Database = "erp", Alias = "Mi SQL", IsProduction = true,
            Password = "x", ProtectedPassword = "bloque",
        };
        Select(form, saved);

        Assert.Equal((SqlServer, "srv", "1500", "ana", "erp", "x"), (form.Type.SelectedIndex, form.Host.Text, form.Port.Text, form.User.Text, form.Database.Text, form.Password.Password));
        Assert.True(remember.IsChecked);

        Select(form, new ConnectionProfile { Alias = "sin clave guardada" });
        Assert.False(remember.IsChecked);   // no se guardó contraseña: no se marca "recordar"
        Assert.Equal("Mi SQL", ((TextBlock)form.Get<TextBlock>("FormTitle")).Text == "sin clave guardada" ? "Mi SQL" : "falló");
    });

    // ---------- Probar la conexión ----------

    private static void Click(Form form, string handler) =>
        typeof(ConnectionDialog).GetMethod(handler, Private)!.Invoke(form.Dialog, new object?[] { null, new RoutedEventArgs() });

    private static async Task WaitForResult(Form form)
    {
        await Ui.Settle();
        await Until(() => form.Status.StartsWith("✔") || form.Status.StartsWith("✖") || form.Status.StartsWith("El archivo"), $"que termine la prueba (ahora: «{form.Status}»)");
    }

    private static void AssertIdle(Form form)
    {
        Assert.True(form.Get<Button>("TestButton").IsEnabled);
        Assert.True(form.Get<Button>("ConnectButton").IsEnabled);
        Assert.True(form.Get<Button>("SaveButton").IsEnabled);
        Assert.Equal(Visibility.Collapsed, form.Get<System.Windows.Shapes.Path>("BusySpinner").Visibility);
    }

    [Fact]
    public void Probar_con_una_base_SQLite_buena_dice_que_funciona() => Ui.Run(async () =>
    {
        using var db = new SqliteDb();
        await db.RunAsync("CREATE TABLE t (n INTEGER);");
        var form = new Form(Sqlite) { File = { Text = db.Profile.FilePath! } };

        Click(form, "Test_Click");
        await WaitForResult(form);

        Assert.StartsWith("✔ Conexión correcta", form.Status);
        AssertIdle(form);
    });

    [Fact]
    public void Probar_con_un_archivo_que_no_existe_no_lo_crea() => Ui.Run(async () =>
    {
        using var folder = new TempFolder();
        string file = folder.File("nueva.db");
        var form = new Form(Sqlite) { File = { Text = file } };

        Click(form, "Test_Click");
        await Ui.Settle();

        Assert.Contains("todavía no existe", form.Status);
        Assert.False(File.Exists(file));   // probar no debe tener efectos
        AssertIdle(form);
    });

    [Fact]
    public void Probar_con_un_archivo_que_no_es_una_base_da_el_error_y_deja_la_ventana_libre() => Ui.Run(async () =>
    {
        using var folder = new TempFolder();
        string file = folder.File("texto.db");
        File.WriteAllText(file, "esto no es una base de datos SQLite, solo texto suficientemente largo como para no parecer vacío " + new string('x', 200));
        var form = new Form(Sqlite) { File = { Text = file } };

        Click(form, "Test_Click");
        await WaitForResult(form);

        Assert.StartsWith("✖ No se pudo conectar", form.Status);
        AssertIdle(form);
    });

    [Fact]
    public void Probar_un_servidor_que_no_responde_o_un_tunel_que_falla_da_el_error_y_deja_la_ventana_libre() => Ui.Run(async () =>
    {
        // Puerto 1 de este equipo: nadie escucha, la conexión se rechaza al instante.
        foreach (bool tunnel in new[] { false, true })
        {
            var form = new Form { Host = { Text = "127.0.0.1" }, Port = { Text = "1" } };
            if (tunnel)
            {
                form.UseTunnel();
                form.SshHost.Text = "127.0.0.1";
                form.SshPort.Text = "1";
            }

            Click(form, "Test_Click");
            await WaitForResult(form);

            Assert.StartsWith("✖ No se pudo conectar", form.Status);
            AssertIdle(form);
        }
    });

    [Fact]
    public void Con_datos_invalidos_probar_no_intenta_conectar() => Ui.Run(async () =>
    {
        var form = new Form { Port = { Text = "abc" } };

        Click(form, "Test_Click");
        await Ui.Settle();

        Assert.Contains("puerto", form.Status);
        AssertIdle(form);
    });
}
