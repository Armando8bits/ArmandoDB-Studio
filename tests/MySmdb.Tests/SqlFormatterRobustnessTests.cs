using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MySmdb.Tests;

/// <summary>El formateador con entradas mal formadas, enormes o raras: nunca falla y nunca cambia más que espacios y la caja de las palabras clave.</summary>
public class SqlFormatterRobustnessTests
{
    private static string Essence(string sql) => Regex.Replace(sql, @"\s+", "").ToLowerInvariant();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n\t")]
    [InlineData(";")]
    [InlineData(";;;")]
    [InlineData(",")]
    [InlineData("()")]
    [InlineData("-- solo un comentario")]
    [InlineData("/* solo un bloque */")]
    [InlineData("'")]
    [InlineData("\"")]
    [InlineData("`")]
    [InlineData("[")]
    [InlineData("\\")]
    public void Entradas_vacias_o_con_un_solo_simbolo_no_fallan(string sql)
    {
        foreach (bool mysql in new[] { true, false })
        {
            string formatted = SqlFormatter.Format(sql, mysql);
            Assert.Equal(Essence(sql), Essence(formatted));
        }
    }

    [Theory]
    [InlineData("select 'abc   def\n  ghi")]
    [InlineData("select `una   columna\n  rara")]
    [InlineData("select \"otra   rara\n  mas")]
    [InlineData("select a from t where x = 'sin cerrar   con   espacios")]
    [InlineData("select 'termina en barra\\")]
    [InlineData("select 'barra y comilla\\'  sin   cerrar")]
    public void Una_cadena_sin_cerrar_se_conserva_tal_cual_incluidos_sus_espacios(string sql)
    {
        string text = sql[sql.IndexOfAny(new[] { '\'', '`', '"' })..];

        string formatted = SqlFormatter.Format(sql, mysql: true);

        Assert.EndsWith(text, formatted);
    }

    [Theory]
    [InlineData("select 1 /* bloque   sin\n  cerrar")]
    [InlineData("/* solo abre")]
    [InlineData("select a /* uno */ , b /* dos")]
    public void Un_comentario_de_bloque_sin_cerrar_se_conserva_hasta_el_final(string sql)
    {
        string text = sql[sql.LastIndexOf("/*", StringComparison.Ordinal)..];

        Assert.EndsWith(text, SqlFormatter.Format(sql, mysql: true));
    }

    [Theory]
    [InlineData("select [columna   sin cerrar")]
    [InlineData("select [a]], [b] from [t")]
    [InlineData("select a from t where [x")]
    public void Un_corchete_suelto_no_se_traga_el_resto_del_script_en_SQL_Server(string sql)
    {
        string formatted = SqlFormatter.Format(sql + "\nfrom otra where y = 1", mysql: false);

        Assert.Contains("WHERE y = 1", formatted);   // lo que viene en la línea siguiente se sigue formateando
    }

    [Theory]
    [InlineData("select ((1")]
    [InlineData("select 1))) from t")]
    [InlineData(")(")]
    [InlineData("((((((")]
    [InlineData("))))))")]
    [InlineData("select (select (select a from t) from u) from v where (a = 1")]
    [InlineData("create table x (id int, nombre varchar(50")]
    [InlineData("select a from t where x in (1, 2, ")]
    public void Los_parentesis_sin_pareja_no_hacen_fallar_ni_alteran_el_texto(string sql)
    {
        foreach (bool mysql in new[] { true, false })
            Assert.Equal(Essence(sql), Essence(SqlFormatter.Format(sql, mysql)));
    }

    [Theory]
    [InlineData("select a from t -- comentario sin salto de línea al final")]
    [InlineData("select a -- c1\nfrom t -- c2\nwhere x = 1 -- c3")]
    [InlineData("select a # almohadilla\nfrom t")]
    public void Los_comentarios_de_linea_se_conservan_y_no_se_comen_lo_siguiente(string sql)
    {
        string formatted = SqlFormatter.Format(sql, mysql: true);

        foreach (Match comment in Regex.Matches(sql, @"(--|#)[^\n]*"))
            Assert.Contains(comment.Value.TrimEnd(), formatted);
        Assert.Equal(Essence(sql), Essence(formatted));
    }

    [Fact]
    public void Texto_en_otros_alfabetos_emojis_y_nombres_enormes_pasan_intactos()
    {
        string sql = "select 'ñandú 日本語 😀 עברית مرحبا' as \"título raro\", " + new string('x', 5000) + " from `tabla ñ` where c = 'a''b'";

        string formatted = SqlFormatter.Format(sql, mysql: true);

        Assert.Contains("'ñandú 日本語 😀 עברית مرحبا'", formatted);
        Assert.Contains("\"título raro\"", formatted);
        Assert.Contains(new string('x', 5000), formatted);
        Assert.Contains("`tabla ñ`", formatted);
        Assert.Contains("'a''b'", formatted);
    }

    [Fact]
    public void Caracteres_de_control_y_nulos_en_el_texto_no_hacen_fallar()
    {
        string sql = "select 1\0, 2\u0001 from t\u200B where a = '\0\u0007'";

        foreach (bool mysql in new[] { true, false })
            Assert.Equal(Essence(sql), Essence(SqlFormatter.Format(sql, mysql)));
    }

    // ---------- Tamaños ----------

    [Fact]
    public void Un_script_de_un_megabyte_en_una_sola_linea_se_formatea_en_pocos_segundos()
    {
        string sql = string.Concat(Enumerable.Repeat("select a, b, c from t where x = 1 and y in (1, 2, 3) order by a; ", 14000));
        Assert.True(sql.Length > 900_000);

        var watch = Stopwatch.StartNew();
        string formatted = SqlFormatter.Format(sql, mysql: true);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed}.");
        Assert.Equal(Essence(sql), Essence(formatted));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(3000)]
    public void Subconsultas_anidadas_muy_profundas_no_agotan_la_memoria_ni_el_tiempo(int depth)
    {
        var sql = new StringBuilder();
        for (int i = 0; i < depth; i++) sql.Append("select * from (");
        sql.Append("select 1");
        for (int i = 0; i < depth; i++) sql.Append(") t").Append(i);

        var watch = Stopwatch.StartNew();
        string formatted = SqlFormatter.Format(sql.ToString(), mysql: true);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed}.");
        // Cada nivel va sangrado, pero la sangría tiene un tope: un texto así no debe crecer sin límite.
        Assert.True(formatted.Length < 20_000_000, $"El resultado ocupa {formatted.Length:N0} caracteres.");
        Assert.Equal(Essence(sql.ToString()), Essence(formatted));
    }

    // ---------- Al azar ----------

    private static readonly string[] Pieces =
    {
        "select", "from", "where", "and", "or", "group", "by", "order", "having", "union", "all", "join", "left", "on", "as", "in", "not", "null",
        "insert", "into", "values", "update", "set", "delete", "create", "table", "case", "when", "then", "else", "end", "limit", "with",
        "a", "b2", "_c", "@v", "$x", "tabla", "ñandú", "日本", "1", "2.5", "1e+5", ".5", "0x1F",
        "(", ")", ",", ";", ".", "*", "=", "<>", "<=", ">=", "||", "->", "->>", ":=", "+", "-", "/", "%", "!", "?", "#tmp",
        "'txt'", "'con  espacios  '", "'it''s'", "\"id\"", "`col`", "[col]", "[a b]",
        "-- nota\n", "# nota\n", "/* b */", "/*", "'", "\"", "`", "[", "]", "\\", " ", "  ", "\n", "\t",
    };

    [Fact]
    public void Miles_de_entradas_al_azar_no_fallan_y_conservan_el_texto()
    {
        var random = new Random(20261201);
        for (int round = 0; round < 4000; round++)
        {
            var sql = new StringBuilder();
            for (int i = random.Next(0, 40); i > 0; i--) sql.Append(Pieces[random.Next(Pieces.Length)]).Append(random.Next(3) == 0 ? "" : " ");
            string input = sql.ToString();

            foreach (bool mysql in new[] { true, false })
            {
                string formatted;
                try
                {
                    formatted = SqlFormatter.Format(input, mysql);
                }
                catch (Exception ex)
                {
                    throw new Xunit.Sdk.XunitException($"Falló con mysql={mysql}: {ex.GetType().Name}: {ex.Message}\nEntrada: {input.Replace("\n", "\\n")}");
                }
                Assert.True(Essence(input) == Essence(formatted),
                    $"Cambió el texto (mysql={mysql}).\nEntrada:  {input.Replace("\n", "\\n")}\nSalida:   {formatted.Replace("\n", "\\n")}");
            }
        }
    }

    [Fact]
    public void Las_cadenas_completas_de_entradas_al_azar_salen_exactamente_iguales()
    {
        var random = new Random(77);
        string[] words = { "select", "from", "t", "where", "a", "=", "(", ")", ",", "and", "1" };
        for (int round = 0; round < 2000; round++)
        {
            var strings = new List<string>();
            var sql = new StringBuilder("select ");
            for (int i = random.Next(1, 8); i > 0; i--)
            {
                string text = "'" + string.Concat(Enumerable.Range(0, random.Next(0, 6)).Select(_ => new[] { "  ", " ", "\n", "x", ",", "(", "--", "''", "  \t" }[random.Next(9)])) + "'";
                strings.Add(text);
                sql.Append(words[random.Next(words.Length)]).Append(' ').Append(text).Append(' ');
            }
            string input = sql.ToString();

            string formatted = SqlFormatter.Format(input, mysql: false);

            foreach (string text in strings) Assert.Contains(text, formatted);
        }
    }

    /// <summary>
    /// Sin el punto y el menos sueltos: "/ . 2.5" no es SQL, y al juntarse el punto con el número en una sola pieza
    /// la segunda pasada ve otra cosa que la primera. Con SQL (o casi SQL) formatear dos veces debe dar lo mismo.
    /// </summary>
    private static readonly string[] StablePieces = Pieces.Where(p => p is not ("." or "-" or ".5" or "/")).ToArray();

    [Fact]
    public void Formatear_lo_ya_formateado_no_lo_cambia_ni_con_entradas_casi_sql_al_azar()
    {
        var random = new Random(31);
        for (int round = 0; round < 1500; round++)
        {
            var sql = new StringBuilder();
            for (int i = random.Next(1, 30); i > 0; i--) sql.Append(StablePieces[random.Next(StablePieces.Length)]).Append(' ');
            string once = SqlFormatter.Format(sql.ToString(), mysql: true);

            string twice = SqlFormatter.Format(once, mysql: true);

            Assert.True(once == twice, $"No es estable.\nEntrada: {sql.ToString().Replace("\n", "\\n")}\n1ª: {once.Replace("\n", "\\n")}\n2ª: {twice.Replace("\n", "\\n")}");
        }
    }

    // ---------- CanFormat ----------

    [Theory]
    [InlineData("select 1", true)]
    [InlineData("", true)]
    [InlineData("select 'delimiter x'", true)]
    [InlineData("select 1 -- delimiter ;", true)]
    [InlineData("DELIMITER $$\nselect 1$$", false)]
    [InlineData("  delimiter //", false)]
    [InlineData("select 1\nGO\nselect 2", false)]
    [InlineData("select 1\n  go  \nselect 2", false)]
    [InlineData("select a from t\ngoto fin", true)]        // GOTO no es GO
    [InlineData("select gobierno from t", true)]
    [InlineData("delimiter", true)]                         // sin nada detrás no es la directiva
    public void Solo_los_scripts_con_DELIMITER_o_GO_no_se_formatean(string sql, bool canFormat)
    {
        Assert.Equal(canFormat, SqlFormatter.CanFormat(sql));
    }
}
