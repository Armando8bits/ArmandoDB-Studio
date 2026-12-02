namespace MySmdb.Tests;

/// <summary>El orden de los valores de una columna: cualquier pareja de valores, de los tipos que sea, se puede comparar.</summary>
public class CellOrderTests
{
    /// <summary>De todos los tipos que devuelven los motores, con repeticiones y valores que casi se tocan.</summary>
    private static readonly object?[] Values =
    {
        null, true, false, 0, 1, -1, 7, 10, 10L, 10.5, 10.5f, 10.5m, -0.0, 0.25, 1e300, double.PositiveInfinity, double.NegativeInfinity, double.NaN,
        (byte)200, (sbyte)-5, (short)300, (ushort)65535, 4000000000u, long.MaxValue, long.MinValue, ulong.MaxValue, decimal.MaxValue, decimal.MinValue,
        "", "a", "A", "ab", "b", "Ñu", "10", "texto largo",
        new DateTime(2026, 1, 1), new DateTime(2025, 1, 1), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-5)), DateTime.MinValue,
        TimeSpan.FromHours(1), TimeSpan.FromMinutes(5),
        new byte[0], new byte[] { 1 }, new byte[] { 1, 0 }, new byte[] { 2 },
        Guid.Parse("00000000-0000-0000-0000-000000000001"), Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"), new object(),
    };

    private static int Sign(int value) => Math.Sign(value);

    [Fact]
    public void Cada_valor_es_igual_a_si_mismo_y_ninguna_pareja_falla()
    {
        foreach (var a in Values)
        {
            Assert.Equal(0, CellOrder.Compare(a, a));
            foreach (var b in Values) CellOrder.Compare(a, b);   // sin excepciones, sean del tipo que sean
        }
    }

    [Fact]
    public void Comparar_en_un_sentido_y_en_el_otro_da_resultados_opuestos()
    {
        foreach (var a in Values)
            foreach (var b in Values)
                Assert.True(Sign(CellOrder.Compare(a, b)) == -Sign(CellOrder.Compare(b, a)), $"{Describe(a)} frente a {Describe(b)}");
    }

    [Fact]
    public void El_orden_es_coherente_a_tres_bandas_para_los_valores_normales()
    {
        // Sin los extremos que superan la precisión de la coma flotante (un entero de 19 cifras junto a un decimal),
        // donde ningún orden por valor puede ser a la vez exacto y transitivo.
        var normal = Values.Where(v => v is not (ulong or long or decimal or double { } and (> 1e15 or < -1e15))).ToArray();
        foreach (var a in normal)
            foreach (var b in normal)
                foreach (var c in normal)
                    if (CellOrder.Compare(a, b) <= 0 && CellOrder.Compare(b, c) <= 0)
                        Assert.True(CellOrder.Compare(a, c) <= 0, $"{Describe(a)} <= {Describe(b)} <= {Describe(c)} pero no {Describe(a)} <= {Describe(c)}");
    }

    private static string Describe(object? value) => value == null ? "NULL" : $"{value.GetType().Name} {CellText.Format(value)}";

    [Fact]
    public void Ordenar_una_lista_de_todos_los_tipos_no_falla_y_agrupa_por_tipo()
    {
        var shuffled = Values.OrderBy(_ => Random.Shared.Next()).ToArray();

        Array.Sort(shuffled, Comparer<object?>.Create(CellOrder.Compare));

        Assert.Null(shuffled[0]);   // los nulos primero
        // Los números juntos y en orden, sin que el texto ni las fechas se cuelen entre ellos.
        var numbers = shuffled.Where(v => v is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal).ToList();
        int first = Array.IndexOf(shuffled, numbers[0]);
        Assert.True(shuffled.Skip(first).Take(numbers.Count).All(v => numbers.Contains(v)));
    }

    [Fact]
    public void Los_numeros_se_comparan_por_valor_sea_cual_sea_su_tipo()
    {
        Assert.Equal(0, CellOrder.Compare(10, 10L));
        Assert.Equal(0, CellOrder.Compare(10, 10.0));
        Assert.Equal(0, CellOrder.Compare(10.5m, 10.5));
        Assert.True(CellOrder.Compare(7, 10.5) < 0);                 // 7 antes que 10.5 aunque uno sea entero y el otro decimal
        Assert.True(CellOrder.Compare(10.5, 7L) > 0);
        Assert.True(CellOrder.Compare(-1, 0.25) < 0);
        Assert.True(CellOrder.Compare(long.MaxValue - 1, long.MaxValue) < 0);    // entre enteros, exacto
        Assert.True(CellOrder.Compare(ulong.MaxValue, long.MaxValue) > 0);
        Assert.True(CellOrder.Compare(double.NaN, -1e300) < 0);      // NaN es el menor de los números
        Assert.True(CellOrder.Compare(double.PositiveInfinity, double.MaxValue) > 0);
    }

    [Fact]
    public void El_texto_no_distingue_mayusculas_y_los_binarios_se_comparan_byte_a_byte()
    {
        Assert.Equal(0, CellOrder.Compare("abc", "ABC"));
        Assert.True(CellOrder.Compare("beto", "Carla") < 0);
        Assert.True(CellOrder.Compare("10", "9") < 0);               // es texto: por letras, no por valor
        Assert.True(CellOrder.Compare(new byte[] { 1 }, new byte[] { 1, 0 }) < 0);
        Assert.True(CellOrder.Compare(new byte[] { 1, 255 }, new byte[] { 2 }) < 0);
        Assert.Equal(0, CellOrder.Compare(new byte[] { 3, 4 }, new byte[] { 3, 4 }));
    }

    [Fact]
    public void Las_fechas_con_zona_se_comparan_por_el_instante()
    {
        var local = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-5));   // 05:00 UTC
        Assert.True(CellOrder.Compare(local, new DateTime(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc)) < 0);
        Assert.True(CellOrder.Compare(local, new DateTime(2026, 1, 1, 4, 0, 0, DateTimeKind.Utc)) > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Con_muchas_filas_iguales_el_orden_de_llegada_se_conserva(bool descending)
    {
        // Con pocas filas el algoritmo de .NET es estable por casualidad (inserción); con cientos, no.
        var rows = Enumerable.Range(0, 600).Select(i => new object?[] { i % 3, i }).ToList();
        var comparer = new CellOrder.ByColumn(0, descending, rows);

        var sorted = rows.ToList();
        sorted.Sort((a, b) => comparer.Compare(a, b));

        var groups = descending ? new[] { 2, 1, 0 } : new[] { 0, 1, 2 };
        Assert.Equal(groups.SelectMany(g => Enumerable.Range(0, 600).Where(i => i % 3 == g)).Cast<object?>(), sorted.Select(r => r[1]));
    }

    [Fact]
    public void Por_columna_conserva_el_orden_de_llegada_en_los_empates_y_trata_lo_corto_como_nulo()
    {
        var rows = new List<object?[]> { new object?[] { "b", 1 }, new object?[] { "a" }, new object?[] { "b", 2 }, new object?[] { "a", 3 } };

        // List.Sort no es estable: si salen en el orden de llegada es por el propio comparador.
        object?[] Sorted(int column, bool descending)
        {
            var comparer = new CellOrder.ByColumn(column, descending, rows);
            var copy = rows.ToList();
            copy.Sort((a, b) => comparer.Compare(a, b));
            return copy.Select(r => r.Length > 1 ? r[1] : null).ToArray();
        }

        Assert.Equal(new object?[] { null, 1, 2, 3 }, Sorted(1, descending: false));
        Assert.Equal(new object?[] { 3, 2, 1, null }, Sorted(1, descending: true));
        // Por la primera columna, los empates quedan como llegaron en los dos sentidos.
        Assert.Equal(new object?[] { 1, 2, null, 3 }, Sorted(0, descending: true));
        Assert.Equal(new object?[] { null, 3, 1, 2 }, Sorted(0, descending: false));
    }
}
