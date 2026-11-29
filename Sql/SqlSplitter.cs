using System.Text;
using System.Text.RegularExpressions;

namespace MySmdb;

public record SqlStatement(string Text, int Line);

/// <summary>
/// Divide un script en sentencias, respetando cadenas, comentarios y la directiva
/// DELIMITER (que es del cliente, el servidor no la entiende).
/// </summary>
public static class SqlSplitter
{
    private static readonly Regex TriggerStart = new(@"^\s*CREATE\s+(TEMP\s+|TEMPORARY\s+)?TRIGGER\b", RegexOptions.IgnoreCase);
    private static readonly Regex TriggerEnd = new(@";\s*END\s*$", RegexOptions.IgnoreCase);

    /// <summary>Divide el script según el motor: sentencias (MySQL, SQLite) o lotes separados por GO (SQL Server).</summary>
    public static List<SqlStatement> Split(string sql, DbKind kind) =>
        Db.IsTSql(kind) ? SplitBatches(sql) : Split(sql, mysql: kind == DbKind.MySql);

    private static readonly Regex GoLine = new(@"^\s*GO(?:\s+(\d+))?\s*(?:--.*)?$", RegexOptions.IgnoreCase);
    private static readonly Regex Comments = new(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline);

    /// <summary>
    /// SQL Server: el script se envía por lotes, separados por líneas "GO" (que son del cliente, como DELIMITER).
    /// Dentro de un lote no se separa por ';': las variables y los cuerpos de procedimientos viven en el lote entero.
    /// "GO 5" repite el lote 5 veces. Un GO dentro de una cadena o de un comentario de bloque no cuenta.
    /// </summary>
    public static List<SqlStatement> SplitBatches(string sql)
    {
        var result = new List<SqlStatement>();
        var batch = new StringBuilder();
        int batchLine = 1, lineNumber = 0;
        bool inComment = false;
        char quote = '\0';   // comilla abierta que sigue en la línea siguiente: ' " o ] (de [identificador])

        void Flush(int repeat)
        {
            string text = batch.ToString();
            batch.Clear();
            // Las líneas en blanco iniciales no cuentan para el número de línea del lote.
            int skipped = 0, start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start]))
            {
                if (text[start] == '\n') skipped++;
                start++;
            }
            text = text.Trim();
            // Un lote vacío o solo con comentarios no se envía.
            if (Comments.Replace(text, "").Trim().Length == 0) return;
            for (int i = 0; i < repeat; i++) result.Add(new SqlStatement(text, batchLine + skipped));
        }

        foreach (string rawLine in sql.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.TrimEnd('\r');
            if (!inComment && quote == '\0' && GoLine.Match(line) is { Success: true } go)
            {
                Flush(go.Groups[1].Success && int.TryParse(go.Groups[1].Value, out int times) ? Math.Clamp(times, 1, 10000) : 1);
                batchLine = lineNumber + 1;
                continue;
            }

            batch.Append(line).Append('\n');
            // Estado al final de la línea: ¿queda abierto un comentario de bloque o una cadena?
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (inComment)
                {
                    if (c == '*' && next == '/') { inComment = false; i++; }
                }
                else if (quote != '\0')
                {
                    if (c == quote) quote = '\0';   // una comilla duplicada la vuelve a abrir en el siguiente carácter
                }
                else if (c == '-' && next == '-') break;
                else if (c == '/' && next == '*') { inComment = true; i++; }
                else if (c is '\'' or '"') quote = c;
                else if (c == '[') quote = ']';
            }
        }
        Flush(1);
        return result;
    }

    // Palabras con las que empieza una sentencia de Transact-SQL cuando abre una línea.
    private static readonly Regex TSqlStatementStart = new(
        @"^\s*(SELECT|INSERT|UPDATE|DELETE|MERGE|EXEC|EXECUTE|DECLARE|DROP|TRUNCATE|ALTER|CREATE|GRANT|REVOKE|IF|WHILE|PRINT|RETURN|USE|COMMIT|ROLLBACK|BEGIN\s+TRAN\w*)\b",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// Sentencias de un lote de Transact-SQL, solo para revisarlas antes de ejecutar (el lote se envía entero).
    /// En T-SQL el ';' es opcional y casi nadie lo pone, así que además se corta en cada línea que empieza por
    /// una palabra de inicio de sentencia. Es aproximado: ante la duda, corta de más (avisa de más, no de menos).
    /// </summary>
    public static List<SqlStatement> SplitTSqlForReview(SqlStatement batch)
    {
        var result = new List<SqlStatement>();
        foreach (var piece in Split(batch.Text, mysql: false))
        {
            var current = new StringBuilder();
            int line = batch.Line + piece.Line - 1, start = line;
            void Flush()
            {
                if (current.ToString().Trim().Length > 0) result.Add(new SqlStatement(current.ToString().Trim(), start));
                current.Clear();
            }
            foreach (string text in piece.Text.Split('\n'))
            {
                if (TSqlStatementStart.IsMatch(text))
                {
                    Flush();
                    start = line;
                }
                current.Append(text).Append('\n');
                line++;
            }
            Flush();
        }
        return result;
    }

    /// <param name="mysql">
    /// true: reglas de MySQL (comentarios con '#', DELIMITER, escapes con '\').
    /// false: reglas de SQLite, donde un CREATE TRIGGER lleva ';' dentro y termina en "; END".
    /// </param>
    /// <param name="spaceComments">
    /// En MySQL, a un comentario "--x" que queda dentro de una sentencia se le añade el espacio que exige el
    /// servidor. Con false el texto de cada sentencia es literalmente un tramo del original.
    /// </param>
    public static List<SqlStatement> Split(string sql, bool mysql = true, bool spaceComments = true)
    {
        var result = new List<SqlStatement>();
        var sb = new StringBuilder();
        string delimiter = ";";
        int i = 0, line = 1, startLine = 1;
        bool hasContent = false;

        void MarkContent()
        {
            if (hasContent) return;
            hasContent = true;
            startLine = line;
        }

        void Flush()
        {
            string text = sb.ToString().Trim();
            if (hasContent && text.Length > 0)
                result.Add(new SqlStatement(text, startLine));
            sb.Clear();
            hasContent = false;
        }

        // Los comentarios anteriores a la sentencia se descartan: no se envían al servidor.
        void Copy(int end)
        {
            for (; i < end; i++)
            {
                if (sql[i] == '\n') line++;
                if (hasContent) sb.Append(sql[i]);
            }
        }

        while (i < sql.Length)
        {
            char c = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (!hasContent)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (c == '\n') line++;
                    i++;
                    continue;
                }
                if (mysql && IsDelimiterDirective(sql, i))
                {
                    int eol = sql.IndexOf('\n', i);
                    if (eol < 0) eol = sql.Length;
                    string value = sql.Substring(i + 9, eol - i - 9).Trim();
                    if (value.Length > 0) delimiter = value;
                    i = eol;
                    sb.Clear();
                    continue;
                }
            }

            // Comentario de línea: "-- ..." y, solo en MySQL, "# ...". MySQL exige un espacio tras "--", pero al
            // empezar una línea o entre sentencias "--x" solo puede querer ser un comentario (así lo pinta el editor).
            // A mitad de línea se respeta la regla del servidor: "5--3" es 5 - (-3).
            bool dashes = c == '-' && next == '-';
            bool spaced = dashes && (i + 2 >= sql.Length || char.IsWhiteSpace(sql[i + 2]));
            if ((mysql && c == '#')
                || (dashes && (!mysql || spaced || !hasContent || StartsLine(sql, i))))
            {
                // Dentro de una sentencia el comentario viaja al servidor, que sí necesita el espacio.
                if (dashes && mysql && !spaced && hasContent && spaceComments)
                {
                    Copy(i + 2);
                    sb.Append(' ');
                }
                int eol = sql.IndexOf('\n', i);
                Copy(eol < 0 ? sql.Length : eol);
                continue;
            }

            // Comentario de bloque. /*! ... */ es código ejecutable para MySQL.
            if (c == '/' && next == '*')
            {
                if (i + 2 < sql.Length && sql[i + 2] == '!') MarkContent();
                int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                Copy(end < 0 ? sql.Length : end + 2);
                continue;
            }

            if (c == '\'' || c == '"' || c == '`')
            {
                MarkContent();
                int end = i + 1;
                while (end < sql.Length && sql[end] != c)
                {
                    if (mysql && sql[end] == '\\' && c != '`') end++;
                    end++;
                }
                Copy(Math.Min(end + 1, sql.Length));
                continue;
            }

            if (string.CompareOrdinal(sql, i, delimiter, 0, delimiter.Length) == 0)
            {
                if (!mysql && hasContent && IsOpenTrigger(sb.ToString()))
                {
                    Copy(i + 1);
                    continue;
                }
                Flush();
                i += delimiter.Length;
                continue;
            }

            MarkContent();
            Copy(i + 1);
        }

        Flush();
        return result;
    }

    // ---------- Sentencia actual (Ctrl+Intro) ----------

    // Definiciones de rutinas y triggers: su cuerpo suele tener líneas en blanco, que no la cortan.
    private static readonly Regex RoutineDefinition = new(
        @"^\s*(CREATE|ALTER)\s+(OR\s+(REPLACE|ALTER)\s+)?(DEFINER\s*=\s*\S+\s+)?(PROCEDURE|PROC|FUNCTION|TRIGGER|EVENT)\b",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// La sentencia donde está el cursor, para ejecutarla sola: la que delimitan ';' (o GO) y además las líneas
    /// en blanco, como en DBeaver o DataGrip. Si el cursor está entre dos sentencias, la de encima; si no hay, la
    /// de debajo. Las definiciones de rutinas y triggers no se cortan por líneas en blanco. Devuelve el tramo
    /// del texto original (posición y longitud), o null si no hay ninguna sentencia.
    /// Limitación: una línea en blanco dentro de una cadena o de un comentario de bloque también corta.
    /// </summary>
    public static (int Start, int Length)? StatementAt(string text, int caret, DbKind kind)
    {
        // Se trabaja sin '\r' (los lotes de GO los quitan) y al final se traduce la posición al texto original.
        var original = new List<int>(text.Length + 1);
        var plain = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
            original.Add(i);
            plain.Append(text[i]);
        }
        original.Add(text.Length);
        string sql = plain.ToString();
        int position = original.FindIndex(p => p >= Math.Clamp(caret, 0, text.Length));

        // Posición de cada sentencia en el texto: su texto empieza en (o después de) el comienzo de su línea.
        var lineStarts = new List<int> { 0 };
        for (int i = 0; i < sql.Length; i++) if (sql[i] == '\n') lineStarts.Add(i + 1);
        var ranges = new List<(int Start, int End, string Text)>();
        // Aquí se busca cada sentencia en el texto, así que se necesita tal como está escrita.
        var statements = Db.IsTSql(kind) ? SplitBatches(sql) : Split(sql, mysql: kind == DbKind.MySql, spaceComments: false);
        foreach (var statement in statements)
        {
            int from = lineStarts[Math.Clamp(statement.Line - 1, 0, lineStarts.Count - 1)];
            int start = sql.IndexOf(statement.Text, from, StringComparison.Ordinal);
            if (start < 0 || ranges.Any(r => r.Start == start)) continue;   // "GO 5" repite el mismo lote
            ranges.Add((start, start + statement.Text.Length, statement.Text));
        }
        if (ranges.Count == 0) return null;

        var chosen = ranges.FirstOrDefault(r => position >= r.Start && position <= r.End);
        if (chosen.Text == null)
        {
            var above = ranges.Where(r => r.End <= position).ToList();
            chosen = above.Count > 0 ? above[^1] : ranges.First(r => r.Start >= position);
        }

        int blockStart = chosen.Start, blockEnd = chosen.End;
        if (!RoutineDefinition.IsMatch(chosen.Text))
        {
            // Bloques de líneas sin líneas en blanco dentro de la sentencia; se queda el del cursor (o el de encima).
            var blocks = new List<(int Start, int End)>();
            int lineStart = chosen.Start;
            int? current = null;
            while (lineStart < chosen.End)
            {
                int lineEnd = sql.IndexOf('\n', lineStart);
                if (lineEnd < 0 || lineEnd > chosen.End) lineEnd = chosen.End;
                bool blank = sql.AsSpan(lineStart, lineEnd - lineStart).Trim().Length == 0;
                if (blank && current != null)
                {
                    blocks.Add((current.Value, lineStart));
                    current = null;
                }
                else if (!blank && current == null)
                {
                    current = lineStart;
                }
                lineStart = lineEnd + 1;
            }
            if (current != null) blocks.Add((current.Value, chosen.End));

            var block = blocks.FirstOrDefault(b => position >= b.Start && position <= b.End);
            if (block == default)
            {
                var above = blocks.Where(b => b.End <= position).ToList();
                block = above.Count > 0 ? above[^1] : blocks.FirstOrDefault(b => b.Start >= position);
            }
            if (block != default) (blockStart, blockEnd) = (block.Start, block.End);
        }

        while (blockStart < blockEnd && char.IsWhiteSpace(sql[blockStart])) blockStart++;
        while (blockEnd > blockStart && char.IsWhiteSpace(sql[blockEnd - 1])) blockEnd--;
        if (blockEnd <= blockStart) return null;
        int start0 = original[blockStart], end0 = original[blockEnd - 1] + 1;
        return (start0, end0 - start0);
    }

    /// <summary>¿Antes de esa posición solo hay espacios en su línea?</summary>
    private static bool StartsLine(string sql, int index)
    {
        while (--index >= 0 && sql[index] != '\n')
            if (!char.IsWhiteSpace(sql[index])) return false;
        return true;
    }

    private static bool IsOpenTrigger(string statement) =>
        TriggerStart.IsMatch(statement) && !TriggerEnd.IsMatch(statement);

    private static bool IsDelimiterDirective(string sql, int index)
    {
        const string word = "DELIMITER";
        if (string.Compare(sql, index, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0)
            return false;
        int after = index + word.Length;
        return after < sql.Length && (sql[after] == ' ' || sql[after] == '\t');
    }
}
