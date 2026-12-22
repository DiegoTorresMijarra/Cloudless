namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>The statement of the search by name, public so that its plan can be verified (issue 0140).</summary>
public static class NodeSearchSql
{
    /// <summary>
    /// The state is a literal so that the partial trigram index <c>ix_nodes_name_trgm</c> can be used. Parameters: <c>root</c>, <c>pattern</c>,
    /// <c>take</c> and, when <paramref name="after"/>, <c>afterName</c> and <c>afterId</c>.
    /// </summary>
    public static string Descendants(bool after) =>
        $"""
        SELECT n.*, n.xmin FROM storage.nodes AS n
        JOIN storage.node_closure AS c ON c."DescendantId" = n."Id"
        WHERE c."AncestorId" = @root AND c."Depth" > 0 AND n."State" = 'Active' AND n."NormalizedName" LIKE @pattern
        {(after ? "AND (n.\"NormalizedName\", n.\"Id\") > (@afterName, @afterId)" : "")}
        ORDER BY n."NormalizedName", n."Id"
        LIMIT @take
        """;
}
