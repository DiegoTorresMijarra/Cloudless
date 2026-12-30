using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using Xunit;

namespace DeviceCloud.Integration.Tests.Mcp;

/// <summary>Issues 0291 and 0304: the sensitive operations the Host registers, against the tools and the closed lists.</summary>
public sealed class McpSensitiveCatalogTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>The tools that never execute and the operations each one leaves a request for.</summary>
    private static readonly Dictionary<string, string[]> Tools = new(StringComparer.Ordinal)
    {
        ["set_acl"] = ["authorization.set_ace", "authorization.remove_ace"],
        ["issue_token"] = ["identity.issue_token"],
        ["manage_user"] = ["identity.manage_user"],
        ["create_backup_job"] = ["backup.create_job"],
        ["update_backup_job"] = ["backup.update_job"],
        ["delete_backup_job"] = ["backup.delete_job"],
        ["cancel_backup_run"] = ["backup.cancel_run"],
    };

    /// <summary>The closed list of ADR-0037.</summary>
    private static readonly string[] Reauthenticated =
    [
        "authorization.set_ace", "authorization.remove_ace", "identity.issue_token", "identity.manage_user",
        ReservedOperations.ConfigureReplication, "backup.create_job", "backup.update_job",
    ];

    private sealed class FixtureOperation(string name, bool reauthentication) : IApprovalOperation
    {
        public string Operation => name;
        public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
        public bool RequiresReauthentication => reauthentication;

        public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct) => throw new NotSupportedException();

        public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    /// <summary>Operations that only run by approval with no tool, and operations of a tool that nobody registers.</summary>
    private static string[] Uncovered(IReadOnlyCollection<IApprovalOperation> registered)
    {
        var approvalOnly = registered.Where(o => o.Kind == ApprovalOperationKind.ApprovalOnly).Select(o => o.Operation).ToArray();
        var withTool = Tools.Values.SelectMany(o => o).ToArray();
        return
        [
            .. approvalOnly.Except(withTool).Except([ReservedOperations.ConfigureReplication]),
            .. withTool.Except(approvalOnly),
        ];
    }

    /// <summary>Registered operations whose declaration does not match the closed list.</summary>
    private static string[] WronglyDeclared(IEnumerable<IApprovalOperation> registered) =>
        [.. registered.Where(o => Reauthenticated.Contains(o.Operation) != o.RequiresReauthentication).Select(o => o.Operation)];

    private async Task<T> WithOperationsAsync<T>(Func<IReadOnlyCollection<IApprovalOperation>, T> read,
        Action<IServiceCollection>? configure = null)
    {
        await using var mcp = await McpHost.StartAsync(fixture, configure: configure);
        await using var scope = mcp.Host.Factory.Services.CreateAsyncScope();
        return read([.. scope.ServiceProvider.GetServices<IApprovalOperation>()]);
    }

    [Fact]
    public async Task Every_operation_that_only_runs_by_approval_has_its_tool_and_the_other_way_round() =>
        Assert.Empty(await WithOperationsAsync(Uncovered));

    [Fact]
    public async Task An_operation_without_a_tool_is_reported_by_name() =>
        Assert.Equal(["fixture.without_tool"], await WithOperationsAsync(Uncovered,
            services => services.AddScoped<IApprovalOperation>(_ => new FixtureOperation("fixture.without_tool", false))));

    [Fact]
    public async Task The_operations_that_ask_for_the_password_again_are_those_of_the_closed_list()
    {
        var (wrong, sensitive) = await WithOperationsAsync(o =>
            (WronglyDeclared(o), o.Where(x => x.RequiresReauthentication).Select(x => x.Operation).Order(StringComparer.Ordinal).ToArray()));

        Assert.Empty(wrong);
        Assert.Equal(Reauthenticated.Except([ReservedOperations.ConfigureReplication]).Order(StringComparer.Ordinal), sensitive);
    }

    [Fact]
    public void A_sensitive_operation_that_does_not_ask_for_the_password_is_reported_by_name() =>
        Assert.Equal(["identity.issue_token", "fixture.too_much"], WronglyDeclared(
        [
            new FixtureOperation("identity.issue_token", false), new FixtureOperation("fixture.too_much", true),
            new FixtureOperation("backup.create_job", true), new FixtureOperation("fixture.plain", false),
        ]));

    [Fact]
    public async Task Configure_replication_is_an_unknown_tool_and_leaves_no_request()
    {
        await using var w = await McpDestructiveToolsTests.WorldAsync(fixture, "2024");
        var ai = await w.ClientAsync(oob: true, confirm: true);

        var error = await Assert.ThrowsAsync<McpProtocolException>(async () =>
            await ai.CallToolAsync("configure_replication", new Dictionary<string, object?>()));

        Assert.Contains("configure_replication", error.Message);
        Assert.Equal(0, await w.RequestsAsync());
    }
}
