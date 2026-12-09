using System.Text;

namespace MySmdb;

/// <summary>Los resultados como texto separado por tabuladores, para verlos y copiarlos todos de una vez (se pega bien en una hoja de cálculo).</summary>
public static class ResultText
{
    /// <summary>Un bloque por resultado (encabezado, filas y total), separados por una línea en blanco.</summary>
    public static string Format(IReadOnlyList<ResultSet> results)
    {
        var text = new StringBuilder();
        for (int i = 0; i < results.Count; i++)
        {
            if (i > 0) text.AppendLine();
            Append(text, results[i]);
        }
        return text.ToString().TrimEnd('\r', '\n');
    }

    private static void Append(StringBuilder text, ResultSet result)
    {
        text.AppendLine(string.Join("\t", result.Columns.Select(Cell)));
        foreach (var row in result.Rows)
            text.AppendLine(string.Join("\t", result.Columns.Select((_, c) => Cell(c < row.Length ? row[c] : null))));
        text.AppendLine().AppendLine(result.Rows.Count == 1 ? "(1 fila)" : $"({result.Rows.Count} filas)");
        if (result.Truncated) text.AppendLine("Aviso: el resultado se truncó; hay más filas que no se leyeron.");
    }

    /// <summary>Una fila ocupa una sola línea y el tabulador separa las columnas: los saltos y tabuladores del valor pasan a espacios.</summary>
    private static string Cell(object? value) =>
        CellText.Format(value).Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
}
