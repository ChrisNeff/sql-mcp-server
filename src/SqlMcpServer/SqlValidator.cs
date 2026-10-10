using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SqlMcpServer;

/// <summary>Accepts exactly one SELECT over allow-listed tables. Everything else is a finding.</summary>
public static class SqlValidator
{
    public static IReadOnlyList<string> Validate(string sql, IReadOnlySet<string> allowedTables)
    {
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out var errors);
        if (errors.Count > 0)
            return errors.Take(3).Select(e => $"Syntax error at line {e.Line}, column {e.Column}: {e.Message}").ToList();

        var statements = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).ToList();
        if (statements is not [SelectStatement select])
            return ["Exactly one SELECT statement is allowed."];
        if (select.Into is not null)
            return ["SELECT ... INTO creates a table and is not allowed."];

        var visitor = new AllowListVisitor(allowedTables);
        select.Accept(visitor);
        return visitor.Problems;
    }

    private sealed class AllowListVisitor(IReadOnlySet<string> allowedTables) : TSqlFragmentVisitor
    {
        private readonly HashSet<string> _ctes = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Problems { get; } = [];

        public override void ExplicitVisit(SelectStatement node)
        {
            foreach (var cte in node.WithCtesAndXmlNamespaces?.CommonTableExpressions ?? [])
                _ctes.Add(cte.ExpressionName.Value);
            base.ExplicitVisit(node);
        }

        public override void Visit(TableReference node)
        {
            // OPENROWSET, OPENQUERY, table-valued functions, ...
            if (node is not (NamedTableReference or QueryDerivedTable or JoinTableReference or JoinParenthesisTableReference))
                Problems.Add($"Not allowed: table source {node.GetType().Name}.");
        }

        public override void Visit(NamedTableReference node)
        {
            var name = node.SchemaObject;
            if (name.ServerIdentifier is not null || name.DatabaseIdentifier is not null)
            {
                Problems.Add("Not allowed: references to other databases or linked servers.");
                return;
            }
            if (name.SchemaIdentifier is null && _ctes.Contains(name.BaseIdentifier.Value))
                return;
            var qualified = $"{name.SchemaIdentifier?.Value}.{name.BaseIdentifier.Value}";
            if (!allowedTables.Contains(qualified))
                Problems.Add($"Table '{qualified}' does not exist or is not available. Use list_tables.");
        }

        public override void Visit(VariableReference node) =>
            Problems.Add($"Not allowed: variable {node.Name}.");

        public override void Visit(FunctionCall node)
        {
            if (node.CallTarget is not null)
                Problems.Add($"Not allowed: user-defined function '{node.FunctionName.Value}'.");
        }
    }
}
