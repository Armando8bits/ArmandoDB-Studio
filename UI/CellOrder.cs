using System.Collections;
using System.Globalization;

namespace MySmdb;

/// <summary>
/// Orden de los valores de una columna de resultados. El de .NET por defecto falla con tipos distintos (un entero y un
/// decimal en la misma columna, algo normal en SQLite) y con los binarios, que no se pueden comparar: aquí cualquier
/// pareja de valores tiene orden. Primero los nulos, luego los booleanos, los números, las fechas, el texto y los binarios.
/// </summary>
public static class CellOrder
{
    private static int Rank(object? value) => value switch
    {
        null => 0,
        bool => 1,
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => 2,
        DateTime or DateTimeOffset => 3,
        TimeSpan => 4,
        string => 5,
        byte[] => 6,
        _ => 7,
    };

    public static int Compare(object? a, object? b)
    {
        int rankA = Rank(a), rankB = Rank(b);
        if (rankA != rankB) return rankA.CompareTo(rankB);
        return rankA switch
        {
            0 => 0,
            1 => ((bool)a!).CompareTo((bool)b!),
            2 => CompareNumbers(a!, b!),
            3 => Instant(a!).CompareTo(Instant(b!)),
            4 => ((TimeSpan)a!).CompareTo((TimeSpan)b!),
            5 => string.Compare((string)a!, (string)b!, StringComparison.CurrentCultureIgnoreCase),
            6 => CompareBytes((byte[])a!, (byte[])b!),
            _ => CompareOther(a!, b!),
        };
    }

    private static DateTime Instant(object value) => value is DateTimeOffset offset ? offset.UtcDateTime : (DateTime)value;

    /// <summary>Entre enteros y decimales, exacto; si alguno es de coma flotante, como decimales de coma flotante (NaN el menor).</summary>
    private static int CompareNumbers(object a, object b)
    {
        if (a is float or double || b is float or double)
            return Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture));
        return Convert.ToDecimal(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(b, CultureInfo.InvariantCulture));
    }

    private static int CompareBytes(byte[] a, byte[] b)
    {
        int common = Math.Min(a.Length, b.Length);
        for (int i = 0; i < common; i++)
            if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>Guid, tipos geográficos... Si son del mismo tipo y se pueden comparar, así; si no, por su texto.</summary>
    private static int CompareOther(object a, object b)
    {
        if (a.GetType() == b.GetType() && a is IComparable comparable)
        {
            try { return comparable.CompareTo(b); }
            catch (ArgumentException) { }
        }
        return string.Compare(CellText.Format(a), CellText.Format(b), StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>
    /// Ordena filas (<c>object?[]</c>) por una columna. Las filas iguales conservan el orden de llegada, también al
    /// ordenar de mayor a menor, y una fila más corta que el índice cuenta como NULL en esa columna.
    /// </summary>
    public sealed class ByColumn : IComparer
    {
        private readonly int _column;
        private readonly bool _descending;
        private readonly Dictionary<object, int> _arrival;

        /// <param name="rows">Las filas en su orden de llegada.</param>
        public ByColumn(int column, bool descending, IList<object?[]> rows)
        {
            _column = column;
            _descending = descending;
            _arrival = new Dictionary<object, int>(rows.Count, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < rows.Count; i++) _arrival[rows[i]] = i;
        }

        public int Compare(object? x, object? y)
        {
            int result = CellOrder.Compare(Cell(x), Cell(y));
            if (_descending) result = -result;
            if (result != 0) return result;
            return _arrival.GetValueOrDefault(x!).CompareTo(_arrival.GetValueOrDefault(y!));
        }

        private object? Cell(object? row) => row is object?[] cells && _column < cells.Length ? cells[_column] : null;
    }
}
