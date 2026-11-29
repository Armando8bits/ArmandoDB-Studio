namespace MySmdb.Tests;

/// <summary>La sentencia donde está el cursor (Ctrl+Intro). En los textos, "|" marca la posición del cursor.</summary>
public class StatementAtTests
{
    private static string? At(string withCaret, DbKind kind = DbKind.MySql)
    {
        int caret = withCaret.IndexOf('|');
        string text = withCaret.Remove(caret, 1);
        return SqlSplitter.StatementAt(text, caret, kind) is { } range ? text.Substring(range.Start, range.Length) : null;
    }

    [Theory]
    [InlineData("SELECT 1;\nSEL|ECT 2;\nSELECT 3;", "SELECT 2")]
    [InlineData("|SELECT 1;\nSELECT 2;", "SELECT 1")]
    [InlineData("SELECT 1;\nSELECT 2|;", "SELECT 2")]                      // justo antes del ;
    [InlineData("SELECT 1;\nSELECT 2;|", "SELECT 2")]                      // justo después del ;
    [InlineData("SELECT 1; SELECT| 2; SELECT 3;", "SELECT 2")]             // varias en una línea
    [InlineData("SELECT a,\n  b\nFROM t\nWHE|RE x = 1;\nSELECT 2;", "SELECT a,\n  b\nFROM t\nWHERE x = 1")]
    public void Por_punto_y_coma(string text, string expected) => Assert.Equal(expected, At(text));

    [Theory]
    [InlineData("SELECT * FROM a\n\nSELECT * FR|OM b\n\nSELECT * FROM c", "SELECT * FROM b")]
    [InlineData("SELECT * FROM a|\n\nSELECT * FROM b", "SELECT * FROM a")]
    [InlineData("SELECT * FROM a\n\n|\n\nSELECT * FROM b", "SELECT * FROM a")]   // entre dos: la de encima
    [InlineData("\n\n|\nSELECT * FROM b", "SELECT * FROM b")]                      // antes de la primera: la de debajo
    [InlineData("SELECT 1;\nSELECT 2;\n\n\n|", "SELECT 2")]                         // al final: la última
    [InlineData("SELECT *\nFROM a\nWHERE x = 1\n\n-- otra\nSELECT 2|", "-- otra\nSELECT 2")]
    public void Tambien_por_lineas_en_blanco(string text, string expected) => Assert.Equal(expected, At(text));

    [Fact]
    public void Un_punto_y_coma_dentro_de_una_cadena_no_corta()
    {
        Assert.Equal("SELECT 'a;b' AS x", At("SELECT 'a;b' AS |x;\nSELECT 2;"));
    }

    [Fact]
    public void MySql_encuentra_la_sentencia_aunque_tenga_un_comentario_sin_espacio()
    {
        Assert.Equal("SELECT a,\n  --b,\n  c FROM t", At("SELECT 1;\nSELECT a,\n  --b,\n  c FR|OM t;"));
    }

    [Fact]
    public void Un_procedimiento_no_se_corta_por_sus_lineas_en_blanco()
    {
        const string script = "DELIMITER $$\nCREATE PROCEDURE p()\nBEGIN\n  SELECT 1;\n\n  SEL|ECT 2;\nEND$$\nDELIMITER ;\n\nSELECT 3;";
        Assert.Equal("CREATE PROCEDURE p()\nBEGIN\n  SELECT 1;\n\n  SELECT 2;\nEND", At(script));
    }

    [Fact]
    public void TSql_corta_por_GO_y_por_lineas_en_blanco()
    {
        const string script = "SELECT 1\nGO\nSELECT * FROM a\n\nSELECT * FR|OM b\nGO\nSELECT 3";
        Assert.Equal("SELECT * FROM b", At(script, DbKind.SqlServer));
        Assert.Equal("SELECT 3", At("SELECT 1\nGO\nSELECT |3", DbKind.Sybase));
    }

    [Fact]
    public void TSql_un_procedimiento_va_entero_hasta_su_GO()
    {
        const string script = "CREATE PROCEDURE dbo.p AS\nBEGIN\n  SELECT 1\n\n  SELECT| 2\nEND\nGO\nSELECT 3";
        Assert.Equal("CREATE PROCEDURE dbo.p AS\nBEGIN\n  SELECT 1\n\n  SELECT 2\nEND", At(script, DbKind.SqlServer));
    }

    [Fact]
    public void Con_saltos_de_linea_de_Windows_devuelve_el_tramo_del_texto_original()
    {
        const string text = "SELECT 1;\r\n\r\nSELECT *\r\nFROM t\r\nWHERE x = 1;\r\nSELECT 3;";
        int caret = text.IndexOf("FROM", StringComparison.Ordinal);
        var range = SqlSplitter.StatementAt(text, caret, DbKind.SqlServer)!.Value;
        Assert.Equal("SELECT *\r\nFROM t\r\nWHERE x = 1;\r\nSELECT 3;", text.Substring(range.Start, range.Length));   // T-SQL: el lote, sin ";" como separador

        range = SqlSplitter.StatementAt(text, caret, DbKind.MySql)!.Value;
        Assert.Equal("SELECT *\r\nFROM t\r\nWHERE x = 1", text.Substring(range.Start, range.Length));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n  |  ")]
    [InlineData("-- solo un comentario|")]
    public void Sin_sentencias_no_devuelve_nada(string text) => Assert.Null(At(text.Contains('|') ? text : text + "|"));
}
