namespace MySmdb.Tests;

/// <summary>El plan de Sybase ASE llega como texto (SET SHOWPLAN): de él sale el diagrama.</summary>
public class SybasePlanTests
{
    /// <summary>Un recorrido de dos tablas, como lo escribe ASE (con nombres inventados).</summary>
    private static string Statement(int number, int line, string table, int rows) => $"""
        QUERY PLAN FOR STATEMENT {number} (at line {line}).
        Optimized using Serial Mode


            STEP 1
                The type of query is SELECT.

        	4 operator(s) under root

               |ROOT:EMIT Operator (VA = 4)
               |
               |   |SEQUENCER Operator (Sequential Mode)(VA = 3) has 2 children.
               |   |
               |   |   |SCALAR AGGREGATE Operator (VA = 1)
               |   |   |  Evaluate Ungrouped ONCE AGGREGATE.
               |   |   |
               |   |   |   |SCAN Operator (VA = 0)
               |   |   |   |  FROM TABLE
               |   |   |   |  base..fecha_proceso
               |   |   |   |  (Total Rows: 1)
               |   |   |   |  Table Scan.
               |   |   |   |  Forward Scan.
               |   |   |   |  Positioning at start of table.
               |   |   |   |  Using I/O Size 8 Kbytes for data pages.
               |   |   |   |  With LRU Buffer Replacement Strategy for data pages.
               |   |
               |   |   |SCAN Operator (VA = 2)
               |   |   |  FROM TABLE
               |   |   |  {table}
               |   |   |  (Total Rows: {rows})
               |   |   |  Table Scan.
               |   |   |  Forward Scan.
               |   |   |  Positioning at start of table.
               |   |   |  Using I/O Size 64 Kbytes for data pages.
               |   |   |  With LRU Buffer Replacement Strategy for data pages.



        """;

    private static string Names(PlanNode node) =>
        node.Operation + (node.Children.Count == 0 ? "" : "(" + string.Join(", ", node.Children.Select(Names)) + ")");

    private const string Tree = "ROOT:EMIT(SEQUENCER(SCALAR AGGREGATE(SCAN), SCAN))";

    [Fact]
    public void Las_barras_definen_el_arbol()
    {
        var root = PlanParser.FromSybase(Statement(1, 1, "ventas..movimiento", 907802))!;

        Assert.Equal(Tree, Names(root));
        Assert.Equal("SELECT", root.Detail);   // con una sola sentencia no hace falta numerarla
    }

    [Fact]
    public void Un_recorrido_de_tabla_lleva_su_tabla_sus_filas_y_su_color_sin_el_detalle_de_paginas()
    {
        var root = PlanParser.FromSybase(Statement(1, 1, "ventas..movimiento", 907802))!;
        var sequencer = root.Children[0];
        var scan = sequencer.Children[1];

        Assert.Equal(PlanNodeKind.FullScan, scan.Kind);
        Assert.Equal(907802, scan.Rows);
        Assert.Equal("ventas..movimiento · Table Scan", scan.Detail);
        Assert.Equal(PlanNodeKind.SortOrTemp, sequencer.Children[0].Kind);
        Assert.Equal("Evaluate Ungrouped ONCE AGGREGATE", sequencer.Children[0].Detail);
        Assert.Equal(PlanNodeKind.Other, sequencer.Kind);
    }

    [Fact]
    public void Cada_sentencia_del_lote_es_una_rama_con_su_numero()
    {
        string text = Statement(1, 1, "ventas..movimiento", 10) + Statement(2, 3, "ventas..servicio", 20);

        var root = PlanParser.FromSybase(text)!;

        Assert.Equal("Consulta", root.Operation);
        Assert.Equal(new[] { Tree, Tree }, root.Children.Select(Names).ToArray());
        Assert.Equal(new[] { "SELECT · sentencia 1 (línea 1 del lote)", "SELECT · sentencia 2 (línea 3 del lote)" },
            root.Children.Select(c => c.Detail).ToArray());
        Assert.Equal("ventas..servicio · Table Scan", root.Children[1].Children[0].Children[1].Detail);
    }

    [Fact]
    public void Con_saltos_de_linea_de_Windows_da_el_mismo_arbol()
    {
        string text = Statement(1, 1, "t", 5).ReplaceLineEndings("\r\n");
        Assert.Equal(Tree, Names(PlanParser.FromSybase(text)!));
    }

    [Fact]
    public void Combinaciones_indices_alias_y_tablas_de_trabajo()
    {
        const string text = """
            QUERY PLAN FOR STATEMENT 1 (at line 1).
                    The type of query is SELECT.
                   |ROOT:EMIT Operator (VA = 4)
                   |
                   |   |TOP Operator (VA = 3)
                   |   |  Top Limit: 10
                   |   |
                   |   |   |NESTED LOOP JOIN Operator (VA = 2) (Join Type: Left Outer Join)
                   |   |   |
                   |   |   |   |SCAN Operator (VA = 0)
                   |   |   |   |  FROM TABLE
                   |   |   |   |  cliente
                   |   |   |   |  c
                   |   |   |   |  Index : ix_cliente
                   |   |   |   |  Forward Scan.
                   |   |   |   |  Positioning by key.
                   |   |   |   |  (Total Rows: 5000)
                   |   |   |
                   |   |   |   |SCAN Operator (VA = 1)
                   |   |   |   |  FROM TABLE
                   |   |   |   |  Worktable1.
                   |   |   |   |  Table Scan.
                   |   |   |   |  (Total Rows: 30)
            """;

        var top = PlanParser.FromSybase(text)!.Children[0];
        var join = top.Children[0];

        Assert.Equal(("TOP", "Top Limit: 10", PlanNodeKind.SortOrTemp), (top.Operation, top.Detail, top.Kind));
        Assert.Equal((PlanNodeKind.Join, "Left Outer Join"), (join.Kind, join.Detail));
        var (indexed, worktable) = (join.Children[0], join.Children[1]);
        Assert.Equal(PlanNodeKind.Index, indexed.Kind);
        Assert.Null(indexed.Rows);   // con índice no se leen las 5000
        Assert.StartsWith("cliente c · Index : ix_cliente · Positioning by key", indexed.Detail);
        Assert.Contains("filas", indexed.Detail);
        Assert.Equal((PlanNodeKind.SortOrTemp, (double?)null), (worktable.Kind, worktable.Rows));   // no es una tabla suya
    }

    [Fact]
    public void El_plan_de_una_subconsulta_cuelga_de_su_operador()
    {
        const string text = """
            QUERY PLAN FOR STATEMENT 1 (at line 1).
                   |ROOT:EMIT Operator (VA = 3)
                   |
                   |   |SQFILTER Operator (VA = 2) has 2 children.
                   |   |
                   |   |   |SCAN Operator (VA = 0)
                   |   |   |  FROM TABLE
                   |   |   |  pedido
                   |   |   |  Table Scan.
                   |   |
                   |   |  Run subquery 1 (at nesting level 1).
                   |   |
                   |   |  QUERY PLAN FOR SUBQUERY 1 (at nesting level 1 and at line 2).
                   |   |
                   |   |      Correlated Subquery.
                   |   |
                   |   |   |SCALAR AGGREGATE Operator (VA = 1)
                   |   |
                   |   |  END OF QUERY PLAN FOR SUBQUERY 1.
            """;

        var root = PlanParser.FromSybase(text)!;

        Assert.Equal("ROOT:EMIT(SQFILTER(SCAN, SCALAR AGGREGATE))", Names(root));
        Assert.Contains("Run subquery 1", root.Children[0].Detail);
    }

    [Theory]
    [InlineData("")]
    [InlineData("(el servidor no devolvió ningún plan)")]
    [InlineData("QUERY PLAN FOR STATEMENT 1 (at line 1).\n\n    STEP 1\n        The type of query is SET OPTION ON.\n")]
    [InlineData("\t4 operator(s) under root\n   |\n   |  FROM TABLE\n")]       // texto cortado: sin ningún operador
    public void Sin_operadores_no_hay_diagrama_y_se_deja_el_texto(string text)
    {
        Assert.Null(PlanParser.FromSybase(text));
    }

    [Fact]
    public void Una_sentencia_sin_operadores_no_estorba_a_las_demas()
    {
        string text = "QUERY PLAN FOR STATEMENT 1 (at line 1).\n    STEP 1\n        The type of query is DECLARE.\n"
            + Statement(2, 2, "t", 5);

        Assert.Equal(Tree, Names(PlanParser.FromSybase(text)!));
    }
}
