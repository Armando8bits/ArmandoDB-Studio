using System.IO.Compression;
using System.Text;

namespace MySmdb.Tests;

/// <summary>Libros de Excel: los que llegan raros, dañados o hechos por otros programas, y lo que se escribe al límite de Excel.</summary>
public sealed class ExcelFilesTests : IDisposable
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    // ---------- Armar libros a mano ----------

    private string Zip(Dictionary<string, string> parts, string name = "libro.xlsx")
    {
        string path = _folder.File(name);
        using var file = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (entry, text) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
        return path;
    }

    /// <summary>Un libro válido con esa hoja (el contenido de sheetData), sus textos compartidos y sus estilos.</summary>
    private string Book(string rows, string? shared = null, string? styles = null, string? workbook = null, string name = "libro.xlsx")
    {
        var parts = new Dictionary<string, string>
        {
            ["xl/workbook.xml"] = workbook ?? $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"Datos\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                $"<Relationship Id=\"rId1\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns=\"{Main}\"><sheetData>{rows}</sheetData></worksheet>",
        };
        if (shared != null) parts["xl/sharedStrings.xml"] = $"<sst xmlns=\"{Main}\">{shared}</sst>";
        if (styles != null) parts["xl/styles.xml"] = $"<styleSheet xmlns=\"{Main}\">{styles}</styleSheet>";
        return Zip(parts, name);
    }

    private static string Text(string reference, string text) => $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
    private static string Number(string reference, string value, int style = 0) => $"<c r=\"{reference}\" s=\"{style}\"><v>{value}</v></c>";
    private static string Row(int number, params string[] cells) => $"<row r=\"{number}\">{string.Concat(cells)}</row>";

    private static ImportSource Read(string path, bool headers = false) => DataImporter.ReadXlsx(path, headers);

    // ---------- Importar: archivos que no son un libro ----------

    [Theory]
    [InlineData("")]                                   // vacío
    [InlineData("esto es texto, no un libro")]
    [InlineData("PK")]                                 // empieza como un zip pero no lo es
    public void Un_archivo_que_no_es_un_libro_da_un_error_claro(string content)
    {
        string path = _folder.File("falso.xlsx");
        File.WriteAllText(path, content);

        var error = Assert.ThrowsAny<Exception>(() => Read(path));

        Assert.IsType<InvalidDataException>(error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Un_libro_protegido_con_contrasena_no_se_lee_como_vacio()
    {
        // Excel guarda los libros con contraseña en un contenedor antiguo (OLE), no en un zip.
        string path = _folder.File("protegido.xlsx");
        File.WriteAllBytes(path, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0, 0, 0, 0, 0 }.Concat(new byte[600]).ToArray());

        Assert.IsType<InvalidDataException>(Assert.ThrowsAny<Exception>(() => Read(path)));
    }

    [Fact]
    public void Un_zip_que_no_es_un_libro_o_sin_hojas_se_rechaza_diciendo_por_que()
    {
        string notBook = Zip(new() { ["otro.txt"] = "hola" });
        Assert.Contains("libro de Excel", Assert.Throws<InvalidDataException>(() => Read(notBook)).Message);

        string noSheets = Zip(new() { ["xl/workbook.xml"] = $"<workbook xmlns=\"{Main}\"><sheets/></workbook>" });
        Assert.Contains("no tiene hojas", Assert.Throws<InvalidDataException>(() => Read(noSheets)).Message);

        string noSheetPart = Zip(new() { ["xl/workbook.xml"] = $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"A\" sheetId=\"1\" r:id=\"rId9\"/></sheets></workbook>" });
        Assert.Contains("primera hoja", Assert.Throws<InvalidDataException>(() => Read(noSheetPart)).Message);
    }

    [Theory]
    [InlineData("<worksheet><sheetData><row")]                       // XML cortado
    [InlineData("esto no es xml")]
    [InlineData("")]
    public void Una_hoja_con_el_XML_roto_da_el_mismo_error_claro_que_un_libro_invalido(string sheet)
    {
        string path = Zip(new()
        {
            ["xl/workbook.xml"] = $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"A\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            ["xl/worksheets/sheet1.xml"] = sheet,
        });

        var error = Assert.ThrowsAny<Exception>(() => Read(path));

        Assert.IsType<InvalidDataException>(error);
        Assert.Contains("libro de Excel", error.Message);
    }

    [Fact]
    public void Un_libro_en_formato_estricto_no_se_lee_como_vacio_en_silencio()
    {
        // "Strict Open XML" usa otro espacio de nombres: no hay forma de leerlo, y debe decirse.
        string path = Zip(new()
        {
            ["xl/workbook.xml"] = "<workbook xmlns=\"http://purl.oclc.org/ooxml/spreadsheetml/main\"><sheets><sheet name=\"A\" sheetId=\"1\"/></sheets></workbook>",
        });

        Assert.ThrowsAny<InvalidDataException>(() => Read(path));
    }

    // ---------- Importar: filas y columnas imposibles ----------

    [Theory]
    [InlineData(2_000_000_000, "A")]                // una fila con un número que Excel no admite (el máximo es 1.048.576)
    [InlineData(1, "ZZZZZZ")]                       // una columna que Excel no admite (la última es XFD)
    [InlineData(int.MaxValue, "A")]
    public void Un_archivo_que_declara_filas_o_columnas_imposibles_se_rechaza_sin_colgar_la_aplicacion(int row, string column)
    {
        string path = Book(Row(row, Text(column + row, "x")));

        // Sin límite, esto reservaría miles de millones de filas vacías.
        var read = Task.Run(() => Assert.ThrowsAny<Exception>(() => Read(path)));
        Assert.True(read.Wait(TimeSpan.FromSeconds(10)), "La lectura no terminó: se quedó reservando filas o columnas vacías.");
        Assert.IsType<InvalidDataException>(read.Result);
    }

    [Fact]
    public void Las_filas_y_columnas_del_maximo_de_Excel_si_se_leen()
    {
        string path = Book(Row(1, Text("A1", "arriba"), Text("XFD1", "derecha")));   // XFD es la columna 16384

        var source = Read(path);

        Assert.Equal(16384, source.Headers.Length);
        Assert.Equal("derecha", source.Rows[0][16383]);
    }

    [Fact]
    public void Los_huecos_entre_filas_y_celdas_se_respetan_y_las_filas_repetidas_o_desordenadas_no_se_pierden()
    {
        string path = Book(Row(2, Text("B2", "b2"), Text("D2", "d2")) + Row(5, Text("A5", "a5")) + Row(4, Text("A4", "a4")) + Row(4, Text("A4", "otra")));

        var rows = Read(path).Rows;

        Assert.Equal(new object?[] { null, "b2", null, "d2" }, rows[1]);
        Assert.Empty(rows[0]);
        Assert.Contains(rows, r => r.Length > 0 && Equals(r[0], "a5"));
        Assert.Contains(rows, r => r.Length > 0 && Equals(r[0], "a4"));
        Assert.Contains(rows, r => r.Length > 0 && Equals(r[0], "otra"));   // nada se descarta
    }

    // ---------- Importar: textos y números ----------

    [Fact]
    public void El_texto_con_formato_se_une_y_el_fonetico_no_se_cuela()
    {
        string shared = "<si><r><t>Tok</t></r><r><t xml:space=\"preserve\">yo </t></r><rPh sb=\"0\" eb=\"2\"><t>トウキョウ</t></rPh></si>" +
                        "<si><t>simple</t></si>" +
                        "<si><t xml:space=\"preserve\">  con espacios  </t></si>";
        string path = Book(Row(1, "<c r=\"A1\" t=\"s\"><v>0</v></c>", "<c r=\"B1\" t=\"s\"><v>1</v></c>", "<c r=\"C1\" t=\"s\"><v>2</v></c>"), shared);

        var row = Read(path).Rows[0];

        Assert.Equal(new object?[] { "Tokyo ", "simple", "  con espacios  " }, row);
    }

    [Fact]
    public void Un_indice_de_texto_compartido_que_no_existe_no_rompe_la_lectura()
    {
        string path = Book(Row(1, "<c r=\"A1\" t=\"s\"><v>99</v></c>", "<c r=\"B1\" t=\"s\"><v>-1</v></c>", "<c r=\"C1\" t=\"s\"><v>abc</v></c>"));

        var row = Read(path).Rows[0];

        Assert.Equal(3, row.Length);   // sin la tabla de textos, quedan los valores tal cual
    }

    [Fact]
    public void Tipos_de_celda_booleano_error_formula_texto_en_linea_y_vacia()
    {
        string path = Book(Row(1,
            "<c r=\"A1\" t=\"b\"><v>1</v></c>", "<c r=\"B1\" t=\"b\"><v>0</v></c>", "<c r=\"C1\" t=\"e\"><v>#DIV/0!</v></c>",
            "<c r=\"D1\" t=\"str\"><f>A1&amp;B1</f><v>resultado</v></c>", Text("E1", "en línea"), "<c r=\"F1\"/>", "<c r=\"G1\" t=\"n\"/>"));

        var row = Read(path).Rows[0];

        Assert.Equal(new object?[] { 1L, 0L, "#DIV/0!", "resultado", "en línea", null, null }, row);
    }

    [Theory]
    [InlineData("42", 42L)]
    [InlineData("-7", -7L)]
    [InlineData("0.1", 0.1)]
    [InlineData("1E+20", 1e20)]
    [InlineData("1.5E-3", 0.0015)]
    [InlineData("1000000000000000", 1000000000000000L)]
    [InlineData("9007199254740993", 9.007199254740992E15)]       // pasa de 9e15: ya es coma flotante
    [InlineData("-0", 0L)]
    public void Los_numeros_llegan_como_entero_si_lo_son_y_como_decimal_si_no(string text, object expected)
    {
        var value = Read(Book(Row(1, Number("A1", text)))).Rows[0][0];

        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1,5")]
    public void Un_valor_numerico_que_no_es_un_numero_llega_como_texto_y_no_rompe_nada(string text)
    {
        var row = Read(Book(Row(1, Number("A1", text), Text("B1", "después")))).Rows[0];

        Assert.Equal("después", row[1]);
    }

    // ---------- Importar: fechas ----------

    private static string Styles(string numFmts, params int[] formatIds) =>
        (numFmts.Length > 0 ? $"<numFmts count=\"1\">{numFmts}</numFmts>" : "") +
        $"<cellXfs count=\"{formatIds.Length}\">{string.Concat(formatIds.Select(id => $"<xf numFmtId=\"{id}\"/>"))}</cellXfs>";

    [Theory]
    [InlineData("dd/mm/yyyy", true)]
    [InlineData("yyyy-mm-dd hh:mm:ss", true)]
    [InlineData("mmm-yy", true)]
    [InlineData("h:mm", true)]
    [InlineData("[h]:mm:ss", true)]
    [InlineData("[$-409]d-mmm-yy", true)]
    [InlineData("yyyy&quot;年&quot;m&quot;月&quot;", true)]
    [InlineData("0.00", false)]
    [InlineData("#,##0", false)]
    [InlineData("[Red]0.00", false)]
    [InlineData("0.0%", false)]
    [InlineData("0 &quot;días&quot;", false)]           // la "d" entre comillas es texto
    [InlineData("General", false)]
    [InlineData("0.00E+00", false)]
    [InlineData("&quot;$&quot;#,##0.00", false)]
    public void Un_formato_personalizado_hace_de_la_celda_una_fecha_solo_si_lo_es(string format, bool isDate)
    {
        string path = Book(Row(1, Number("A1", "45000", style: 1)), styles: Styles($"<numFmt numFmtId=\"164\" formatCode=\"{format}\"/>", 0, 164));

        var value = Read(path).Rows[0][0];

        if (isDate) Assert.Equal(new DateTime(2023, 3, 15), value);
        else Assert.Equal(45000L, value);
    }

    [Theory]
    [InlineData(14, true)]
    [InlineData(22, true)]
    [InlineData(45, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(9, false)]
    [InlineData(10, false)]
    [InlineData(37, false)]
    [InlineData(49, false)]
    public void Los_formatos_incorporados_de_Excel_se_distinguen_por_su_numero(int id, bool isDate)
    {
        string path = Book(Row(1, Number("A1", "45000", style: 1)), styles: Styles("", 0, id));

        Assert.Equal(isDate ? new DateTime(2023, 3, 15) : 45000L, Read(path).Rows[0][0]);
    }

    [Theory]
    [InlineData("99999999999")]
    [InlineData("NaN")]
    public void Una_fecha_imposible_queda_como_numero_sin_romper_la_lectura(string serial)
    {
        string path = Book(Row(1, Number("A1", serial, style: 1), Text("B1", "sigue")), styles: Styles("", 0, 14));

        var row = Read(path).Rows[0];

        Assert.IsNotType<DateTime>(row[0]);
        Assert.Equal("sigue", row[1]);
    }

    [Fact]
    public void Un_estilo_que_no_existe_se_toma_como_numero()
    {
        string path = Book(Row(1, Number("A1", "5", style: 77)), styles: Styles("", 0, 14));

        Assert.Equal(5L, Read(path).Rows[0][0]);
    }

    // ---------- Importar: encabezados y hojas vacías ----------

    [Fact]
    public void Una_hoja_sin_filas_no_tiene_columnas_ni_datos_con_o_sin_encabezados()
    {
        foreach (bool headers in new[] { true, false })
        {
            var source = Read(Book(""), headers);
            Assert.Empty(source.Headers);
            Assert.Empty(source.Rows);
        }
    }

    [Fact]
    public void Solo_con_encabezados_hay_columnas_y_ninguna_fila_y_las_filas_vacias_del_final_se_quitan()
    {
        var source = Read(Book(Row(1, Text("A1", "id"), Text("B1", ""), Text("C1", "  nombre  ")) + Row(2) + Row(3, "<c r=\"A3\"/>")), headers: true);

        Assert.Equal(new[] { "id", "Columna 2", "nombre" }, source.Headers);
        Assert.Empty(source.Rows);
    }

    [Fact]
    public void Con_prefijo_de_espacio_de_nombres_el_libro_se_lee_igual()
    {
        string path = Zip(new()
        {
            ["xl/workbook.xml"] = $"<x:workbook xmlns:x=\"{Main}\" xmlns:r=\"{Rel}\"><x:sheets><x:sheet name=\"A\" sheetId=\"1\" r:id=\"rId1\"/></x:sheets></x:workbook>",
            ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            ["xl/worksheets/sheet1.xml"] = $"<x:worksheet xmlns:x=\"{Main}\"><x:sheetData><x:row r=\"1\"><x:c r=\"A1\" t=\"inlineStr\"><x:is><x:t>hola</x:t></x:is></x:c></x:row></x:sheetData></x:worksheet>",
        });

        Assert.Equal("hola", Read(path).Rows[0][0]);
    }

    [Fact]
    public void La_ruta_de_la_hoja_puede_ser_absoluta_o_relativa()
    {
        foreach (string target in new[] { "/xl/worksheets/hoja.xml", "worksheets/hoja.xml" })
        {
            string path = Zip(new()
            {
                ["xl/workbook.xml"] = $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets><sheet name=\"A\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
                ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"{target}\"/></Relationships>",
                ["xl/worksheets/hoja.xml"] = $"<worksheet xmlns=\"{Main}\"><sheetData>{Row(1, Text("A1", "ok"))}</sheetData></worksheet>",
            }, name: $"ruta{target.Length}.xlsx");

            Assert.Equal("ok", Read(path).Rows[0][0]);
        }
    }

    // ---------- Exportar: los límites de Excel ----------

    private string Export(string name, string[] columns, IReadOnlyList<object?[]> rows)
    {
        string path = _folder.File(name);
        ResultExporter.Export(path, columns, rows, null, DbKind.Sqlite, new Progress<int>(), CancellationToken.None);
        return path;
    }

    private string ExportOne(object? value, string name = "uno.xlsx") => Export(name, new[] { "v" }, new List<object?[]> { new[] { value } });

    [Fact]
    public void Una_celda_de_texto_se_corta_a_32767_caracteres_aunque_el_corte_caiga_en_medio_de_un_emoji()
    {
        // El emoji ocupa dos caracteres: justo el 32767 y el 32768. Cortarlo por la mitad dejaría un XML imposible de escribir.
        string text = new string('a', 32766) + "😀" + "fin";

        var value = Read(ExportOne(text), headers: true).Rows[0][0];

        Assert.Equal(32766, ((string)value!).Length);          // el emoji entero se quita, no su mitad
        Assert.All(((string)value).Take(10), c => Assert.Equal('a', c));
    }

    [Theory]
    [InlineData(32766)]
    [InlineData(32767)]
    [InlineData(32768)]
    [InlineData(100000)]
    public void Una_celda_de_texto_largo_se_escribe_y_se_lee_con_el_tope_de_Excel(int length)
    {
        var value = (string)Read(ExportOne(new string('x', length)), headers: true).Rows[0][0]!;

        Assert.Equal(Math.Min(length, 32767), value.Length);
    }

    [Fact]
    public void Los_espacios_los_saltos_de_linea_y_los_tabuladores_del_texto_se_conservan()
    {
        string[] samples = { "  con espacios  ", "una\nlínea\ny otra", "con\ttabulador", "\n", " ", "fin   ", "   inicio", "mixto \r\n windows" };

        foreach (string sample in samples)
        {
            var read = (string)Read(ExportOne(sample), headers: true).Rows[0][0]!;
            Assert.Equal(sample.Replace("\r\n", "\n"), read.Replace("\r\n", "\n"));
        }
    }

    [Theory]
    [InlineData(1899, 12, 31)]
    [InlineData(1900, 1, 1)]
    [InlineData(1900, 2, 28)]      // Excel cuenta un 29 de febrero de 1900 que no existió: hasta aquí sus números de fecha no coinciden con los de .NET
    [InlineData(1, 1, 1)]
    public void Las_fechas_que_Excel_no_representa_bien_van_como_texto(int year, int month, int day)
    {
        var date = new DateTime(year, month, day, 6, 30, 0);

        var read = Read(ExportOne(date), headers: true).Rows[0][0];

        Assert.IsType<string>(read);
        Assert.StartsWith($"{year:0000}-{month:00}-{day:00}", (string)read!);
    }

    [Theory]
    [InlineData(1900, 3, 1)]
    [InlineData(2026, 12, 1)]
    [InlineData(9999, 12, 31)]
    public void Las_fechas_desde_marzo_de_1900_van_como_fecha(int year, int month, int day)
    {
        var date = new DateTime(year, month, day, 6, 30, 15);

        Assert.Equal(date, Read(ExportOne(date), headers: true).Rows[0][0]);
    }

    [Fact]
    public void Otros_valores_van_como_texto_legible()
    {
        var offset = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.FromHours(-5));
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var row = new object?[] { offset, TimeSpan.FromMinutes(90), guid, new byte[] { 1, 255 }, double.NaN, float.PositiveInfinity, 'c', true };
        string path = Export("variados.xlsx", new[] { "a", "b", "c", "d", "e", "f", "g", "h" }, new List<object?[]> { row });

        var read = Read(path, headers: true).Rows[0];

        Assert.Equal(guid.ToString(), read[2]);
        Assert.Equal("0x01FF", read[3]);
        Assert.All(read.Take(7), value => Assert.IsType<string>(value));
        Assert.Equal(1L, read[7]);   // el booleano
    }

    [Fact]
    public void Con_mas_filas_de_las_que_admite_Excel_se_avisa_en_vez_de_escribir_un_archivo_que_no_abre()
    {
        var rows = new RepeatedRows(1_048_576);   // con el encabezado serían 1.048.577

        var error = Assert.Throws<InvalidOperationException>(() => Export("grande.xlsx", new[] { "v" }, rows));

        Assert.Contains("1.048.576", error.Message);
        Assert.False(File.Exists(_folder.File("grande.xlsx")));   // y sin dejar nada a medias
    }

    [Fact]
    public void Con_exactamente_las_filas_que_admite_Excel_se_escribe()
    {
        var rows = new RepeatedRows(1_048_575);   // con el encabezado, el máximo

        string path = Export("justo.xlsx", new[] { "v" }, rows);

        Assert.True(new FileInfo(path).Length > 1000);
    }

    [Fact]
    public void Con_mas_columnas_de_las_que_admite_Excel_se_avisa()
    {
        var columns = Enumerable.Range(0, 16385).Select(i => "c" + i).ToArray();

        var error = Assert.Throws<InvalidOperationException>(() => Export("ancho.xlsx", columns, new List<object?[]> { new object?[16385] }));

        Assert.Contains("16.384", error.Message);
        Assert.False(File.Exists(_folder.File("ancho.xlsx")));
    }

    [Fact]
    public void Con_el_maximo_de_columnas_la_ultima_es_XFD()
    {
        var columns = Enumerate(16384);
        var row = new object?[16384];
        row[16383] = "última";

        var source = Read(Export("ancho.xlsx", columns, new List<object?[]> { row }), headers: true);

        Assert.Equal(16384, source.Headers.Length);
        Assert.Equal("última", source.Rows[0][16383]);

        static string[] Enumerate(int count) => Enumerable.Range(0, count).Select(i => "c" + i).ToArray();
    }

    /// <summary>Una lista de filas iguales sin ocuparlas en memoria: solo cuenta cuántas son.</summary>
    private sealed class RepeatedRows : IReadOnlyList<object?[]>
    {
        private static readonly object?[] Same = { 1 };
        public RepeatedRows(int count) => Count = count;
        public int Count { get; }
        public object?[] this[int index] => Same;
        public IEnumerator<object?[]> GetEnumerator() { for (int i = 0; i < Count; i++) yield return Same; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // ---------- Exportar: dónde se escribe ----------

    [Fact]
    public void Escribir_en_una_carpeta_que_no_existe_o_en_un_archivo_en_uso_falla_con_su_error_y_no_deja_basura()
    {
        string missing = Path.Combine(_folder.Path, "no-existe", "x.xlsx");
        Assert.Throws<DirectoryNotFoundException>(() =>
            ResultExporter.Export(missing, new[] { "v" }, new List<object?[]>(), null, DbKind.Sqlite, new Progress<int>(), CancellationToken.None));

        foreach (string name in new[] { "bloqueado.xlsx", "bloqueado.csv", "bloqueado.json" })
        {
            string locked = _folder.File(name);
            File.WriteAllText(locked, "original");
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Throws<IOException>(() =>
                    ResultExporter.Export(locked, new[] { "v" }, new List<object?[]>(), null, DbKind.Sqlite, new Progress<int>(), CancellationToken.None));
            Assert.Equal("original", File.ReadAllText(locked));
        }
    }

    [Fact]
    public void Escribir_donde_hay_una_carpeta_con_ese_nombre_falla_sin_romper_nada()
    {
        string folder = _folder.File("carpeta.xlsx");
        Directory.CreateDirectory(folder);

        Assert.ThrowsAny<Exception>(() =>
            ResultExporter.Export(folder, new[] { "v" }, new List<object?[]>(), null, DbKind.Sqlite, new Progress<int>(), CancellationToken.None));

        Assert.True(Directory.Exists(folder));
    }
}
