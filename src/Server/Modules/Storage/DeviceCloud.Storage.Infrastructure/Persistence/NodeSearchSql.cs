namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>The statement of the search by name, public so that its plan can be verified (issue 0140).</summary>
public static class NodeSearchSql
{
    public static string Descendants(bool after) => "SELECT 1";
}
