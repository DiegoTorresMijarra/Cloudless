using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using DeviceCloud.Approvals.Infrastructure.Persistence;
using DeviceCloud.Approvals.Infrastructure;
using System.Data.Common;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Approvals.ApprovalData;

namespace DeviceCloud.Integration.Tests.Approvals;

/// <summary>Issue 0270: conditional transitions, deduplication, queries and maintenance against PostgreSQL.</summary>
public sealed class ApprovalRepositoryTests(ApprovalsDatabaseFixture fixture) : IClassFixture<ApprovalsDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Runs <paramref name="first"/> in a transaction kept open until <paramref name="second"/> is blocked by it.</summary>
    private static async Task<(T First, T Second)> OverlapAsync<T>(ApprovalsTestDatabase db,
        Func<IApprovalRepository, Task<T>> first, Func<IApprovalRepository, Task<T>> second)
    {
        var done = Signal();
        var release = Signal();
        await using var scope = db.Scope();
        var holder = scope.ServiceProvider.GetRequiredService<IApprovalsUnitOfWork>().ExecuteAsync(async _ =>
        {
            var result = await first(scope.ServiceProvider.GetRequiredService<IApprovalRepository>());
            done.TrySetResult();
            await release.Task;
            return result;
        }, Ct);
        await Task.WhenAny(done.Task, holder);
        var other = Task.Run(() => db.WithRepository(second));
        try
        {
            await db.WaitForBlockedBackendAsync();
        }
        finally
        {
            release.TrySetResult();
        }

        return (await holder, await other);
    }

    [Fact]
    public async Task A_stored_request_is_read_back_whole()
    {
        await using var db = await fixture.CreateAsync();
        var request = ApprovalRequest.Create(new NewApprovalRequest(Owner, RequesterKind.ClientGrant, Credential, "Cliente", "storage.move_node",
            Json("""{"b":1,"a":"é","n":1.50,"big":1e23,"small":1e-7}"""), Json("""[{"id":"n1","version":3}]"""), [Guid.NewGuid(), Guid.NewGuid()], "Mover")
        {
            RequesterSessionId = Session, ClientId = "cli", AiText = Json("""[{"label":"Motivo","value":"orden"}]"""),
            McpCallId = "call-1", DeliveredAsTask = true,
        }, Lifetime, Now);

        Assert.True(await db.AddAsync(request));
        var stored = await db.GetAsync(request.Id);

        Assert.NotNull(stored);
        Assert.Equivalent(request, stored);
        Assert.Equal(request.ParamsHash, CanonicalJson.Hash(CanonicalJson.Canonicalize(stored.ParamsJson)));
        Assert.Equal(request.Targets, stored.Targets);
        Assert.Null(await db.GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Of_two_concurrent_approvals_exactly_one_wins()
    {
        await using var db = await fixture.CreateAsync();
        for (var i = 0; i < 20; i++)
        {
            var request = Request($"n{i}");
            await db.AddAsync(request);
            var go = Signal();
            var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                await go.Task;
                return await db.TransitionAsync(request.Id, 1, Approval());
            })).ToArray();
            go.SetResult();

            var results = await Task.WhenAll(tasks);

            Assert.Single(results, won => won);
            var stored = await db.GetAsync(request.Id);
            Assert.Equal(ApprovalStatus.Executing, stored!.Status);
            Assert.Equal(2, stored.Version);
        }
    }

    [Fact]
    public async Task A_decision_that_waits_for_another_one_loses()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);

        var (approved, rejected) = await OverlapAsync(db,
            r => r.TryTransitionAsync(request.Id, 1, Approval(), Ct),
            r => r.TryTransitionAsync(request.Id, 1, Rejection(), Ct));

        Assert.True(approved);
        Assert.False(rejected);
        Assert.Equal(ApprovalStatus.Executing, (await db.GetAsync(request.Id))!.Status);
    }

    /// <summary>A stored request that is being executed, with the object as the process that executes it holds it.</summary>
    private static async Task<ApprovalRequest> ExecutingAsync(ApprovalsTestDatabase db)
    {
        var request = Request();
        await db.AddAsync(request);
        Assert.True(await db.TransitionAsync(request.Id, 1, request.Approve(Owner, Session, Instance, true, Now.AddMinutes(1))));
        return request;
    }

    private static Task<bool> InterruptAsync(IApprovalRepository repository) =>
        repository.MarkStaleInterruptedAsync(Now.AddMinutes(20), 10, Ct).ContinueWith(t => t.Result.Count == 1, Ct,
            TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

    [Fact]
    public async Task A_result_that_waits_for_the_interruption_is_still_recorded()
    {
        await using var db = await fixture.CreateAsync();
        var request = await ExecutingAsync(db);
        var success = request.Succeed(Instance, Json("""{"b":1.0,"a":"x"}"""), Now.AddMinutes(30));

        var (interrupted, closed) = await OverlapAsync(db, InterruptAsync,
            r => r.TryTransitionAsync(request.Id, 2, success, Ct));

        Assert.True(interrupted);
        Assert.True(closed);
        var stored = await db.GetAsync(request.Id);
        Assert.Equal((ApprovalStatus.Succeeded, 4), (stored!.Status, stored.Version));
        Assert.Equal("""{"a":"x","b":1}""", stored.ResultJson);
        Assert.Equal(Now.AddMinutes(30), stored.FinishedAt);
    }

    [Fact]
    public async Task A_late_failure_of_an_interrupted_execution_is_recorded()
    {
        await using var db = await fixture.CreateAsync();
        var request = await ExecutingAsync(db);
        Assert.True(await db.WithRepository(InterruptAsync));

        Assert.True(await db.TransitionAsync(request.Id, 2, request.Fail(Instance, "busy", null, Now.AddMinutes(30))));

        var stored = await db.GetAsync(request.Id);
        Assert.Equal((ApprovalStatus.Failed, "busy"), (stored!.Status, stored.FailureCode));
    }

    [Fact]
    public async Task Only_the_executing_instance_closes_a_request_and_only_once()
    {
        await using var db = await fixture.CreateAsync();
        var request = await ExecutingAsync(db);
        var foreign = new ApprovalTransition(ApprovalStatus.Executing, ApprovalStatus.Succeeded, Now.AddMinutes(30))
        {
            ExecutingInstanceId = Guid.NewGuid(), FinishedAt = Now.AddMinutes(30),
        };

        Assert.False(await db.TransitionAsync(request.Id, 2, foreign));
        Assert.Equal(ApprovalStatus.Executing, (await db.GetAsync(request.Id))!.Status);

        var success = request.Succeed(Instance, null, Now.AddMinutes(30));
        Assert.True(await db.TransitionAsync(request.Id, 2, success));
        Assert.False(await db.TransitionAsync(request.Id, 2, success));
        Assert.False(await db.TransitionAsync(request.Id, 3, success));
        Assert.Equal(3, (await db.GetAsync(request.Id))!.Version);
    }

    [Fact]
    public async Task An_approval_that_waits_for_the_expiry_job_loses()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);

        var (expired, approved) = await OverlapAsync(db,
            async r => (await r.ExpireDueAsync(request.ExpiresAt, 10, Ct)).Count == 1,
            r => r.TryTransitionAsync(request.Id, 1, Approval(), Ct));

        Assert.True(expired);
        Assert.False(approved);
        Assert.Equal(ApprovalStatus.Expired, (await db.GetAsync(request.Id))!.Status);
    }

    [Fact]
    public async Task The_expiry_job_leaves_alone_a_request_that_is_being_approved()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);
        await using var scope = db.Scope();
        var expiredMeanwhile = -1;

        var approved = await scope.ServiceProvider.GetRequiredService<IApprovalsUnitOfWork>().ExecuteAsync(async _ =>
        {
            var result = await scope.ServiceProvider.GetRequiredService<IApprovalRepository>()
                .TryTransitionAsync(request.Id, 1, Approval(), Ct);
            // Not committed yet: the job runs on its own connection and must neither wait nor take the row.
            expiredMeanwhile = (await db.WithRepository(r => r.ExpireDueAsync(request.ExpiresAt, 10, Ct))
                .WaitAsync(TimeSpan.FromSeconds(30))).Count;
            return result;
        }, Ct);

        Assert.True(approved);
        Assert.Equal(0, expiredMeanwhile);
        Assert.Equal(ApprovalStatus.Executing, (await db.GetAsync(request.Id))!.Status);
    }

    [Fact]
    public async Task Parameters_nested_64_levels_are_stored_and_read_back()
    {
        await using var db = await fixture.CreateAsync();
        var parameters = string.Concat(Enumerable.Repeat("{\"a\":", 63)) + "{}" + new string('}', 63);
        var request = ApprovalRequest.Create(new NewApprovalRequest(Owner, RequesterKind.Token, Credential, "Asistente",
            "storage.trash_node", Json(parameters), Json("[]"), [], "Hondo"), Lifetime, Now);

        Assert.True(await db.AddAsync(request));

        var stored = await db.GetAsync(request.Id);
        Assert.Equal(parameters, stored!.ParamsJson);
        Assert.Equal(request.ParamsHash, CanonicalJson.Hash(stored.ParamsJson));
    }

    [Fact]
    public async Task An_expired_request_is_not_approved_and_does_not_change()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request(createdAt: Now.AddHours(-2));
        await db.AddAsync(request);
        var atExpiry = new ApprovalTransition(ApprovalStatus.Pending, ApprovalStatus.Executing, request.ExpiresAt);

        Assert.False(await db.TransitionAsync(request.Id, 1, atExpiry));
        Assert.False(await db.TransitionAsync(request.Id, 1, Approval()));

        var stored = await db.GetAsync(request.Id);
        Assert.Equal((ApprovalStatus.Pending, 1), (stored!.Status, stored.Version));
    }

    [Fact]
    public async Task A_request_expires_only_once_its_time_has_passed()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);
        ApprovalTransition ExpiryAt(DateTimeOffset at) => new(ApprovalStatus.Pending, ApprovalStatus.Expired, at) { FinishedAt = at };

        Assert.False(await db.TransitionAsync(request.Id, 1, ExpiryAt(request.ExpiresAt.AddSeconds(-1))));
        Assert.True(await db.TransitionAsync(request.Id, 1, ExpiryAt(request.ExpiresAt)));

        Assert.Equal(ApprovalStatus.Expired, (await db.GetAsync(request.Id))!.Status);
    }

    [Fact]
    public async Task A_transition_needs_the_expected_state_and_version_and_keeps_what_it_does_not_set()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);
        var approval = Approval();

        Assert.False(await db.TransitionAsync(request.Id, 2, approval));
        Assert.True(await db.TransitionAsync(request.Id, 1, approval));
        Assert.False(await db.TransitionAsync(request.Id, 2, approval));
        var finishedAt = Now.AddMinutes(2);
        var success = new ApprovalTransition(ApprovalStatus.Executing, ApprovalStatus.Succeeded, finishedAt)
        {
            ExecutingInstanceId = Instance, ResultJson = """{"ok":true}""", FinishedAt = finishedAt,
        };
        Assert.True(await db.TransitionAsync(request.Id, 2, success));

        var stored = await db.GetAsync(request.Id);
        Assert.Equal((ApprovalStatus.Succeeded, 3), (stored!.Status, stored.Version));
        Assert.Equal(approval.DecidedAt, stored.DecidedAt);
        Assert.Equal((Owner, Session, Instance), (stored.DecidedByUserId!.Value, stored.DecidedSessionId!.Value, stored.ExecutingInstanceId!.Value));
        Assert.Equal(approval.ExecutingSince, stored.ExecutingSince);
        Assert.Equal(finishedAt, stored.FinishedAt);
        Assert.True(stored.Reauthenticated);
        Assert.False(stored.DecidedBySuperadmin);
        Assert.Contains("true", stored.ResultJson);
    }

    [Fact]
    public async Task A_rejection_by_someone_else_is_kept_as_the_superadmins()
    {
        await using var db = await fixture.CreateAsync();
        var request = Request();
        await db.AddAsync(request);

        Assert.True(await db.TransitionAsync(request.Id, 1, Rejection(by: Guid.NewGuid())));

        Assert.True((await db.GetAsync(request.Id))!.DecidedBySuperadmin);
    }

    [Fact]
    public async Task A_second_equal_pending_request_is_not_inserted_and_the_first_is_found()
    {
        await using var db = await fixture.CreateAsync();
        var first = Request();
        Assert.True(await db.AddAsync(first));

        Assert.False(await db.AddAsync(Request()));

        var found = await db.WithRepository(r => r.FindPendingDuplicateAsync(Credential, first.Operation, first.ParamsHash, Ct));
        Assert.Equal(first.Id, found?.Id);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task A_duplicate_does_not_abort_the_transaction_of_the_unit_of_work()
    {
        await using var db = await fixture.CreateAsync();
        var first = Request();
        await db.AddAsync(first);
        await using var scope = db.Scope();
        var repository = scope.ServiceProvider.GetRequiredService<IApprovalRepository>();

        var found = await scope.ServiceProvider.GetRequiredService<IApprovalsUnitOfWork>().ExecuteAsync(async ct =>
        {
            Assert.False(await repository.TryAddAsync(Request(), ct));
            var existing = await repository.FindPendingDuplicateAsync(Credential, first.Operation, first.ParamsHash, ct);
            Assert.True(await repository.TryAddAsync(Request("n2"), ct));
            return existing;
        }, Ct);

        Assert.Equal(first.Id, found?.Id);
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task Of_two_equal_requests_at_the_same_time_one_is_inserted()
    {
        await using var db = await fixture.CreateAsync();

        var (first, second) = await OverlapAsync(db, r => r.TryAddAsync(Request(), Ct), r => r.TryAddAsync(Request(), Ct));

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task Only_pending_requests_of_the_same_credential_operation_and_parameters_deduplicate()
    {
        await using var db = await fixture.CreateAsync();
        var rejected = Request();
        await db.AddAsync(rejected);
        await db.TransitionAsync(rejected.Id, 1, Rejection());

        Assert.True(await db.AddAsync(Request()));
        Assert.True(await db.AddAsync(Request(node: "n2")));
        Assert.True(await db.AddAsync(Request(operation: "storage.move_node")));
        Assert.True(await db.AddAsync(Request(credential: Guid.NewGuid())));
        Assert.Null(await db.WithRepository(r => r.FindPendingDuplicateAsync(Guid.NewGuid(), rejected.Operation, rejected.ParamsHash, Ct)));
    }

    [Fact]
    public async Task The_deduplication_index_is_unique_and_partial()
    {
        await using var db = await fixture.CreateAsync();

        var definitions = await db.ScalarAsync<string>(
            "SELECT string_agg(indexdef, ' | ') FROM pg_indexes WHERE schemaname = 'approvals' AND tablename = 'approval_requests'");

        Assert.Contains("UNIQUE INDEX", definitions);
        Assert.Contains("(\"RequesterCredentialId\", \"Operation\", \"ParamsHash\") WHERE", definitions);
        Assert.Contains("(\"OwnerUserId\", \"Status\", \"CreatedAt\")", definitions);
        Assert.Contains("(\"Status\", \"ExpiresAt\")", definitions);
        Assert.Contains("(\"Status\", \"ExecutingSince\")", definitions);
    }

    [Fact]
    public async Task Pending_requests_are_counted_by_credential_and_by_owner()
    {
        await using var db = await fixture.CreateAsync();
        var other = Guid.NewGuid();
        var rejected = Request("n3");
        foreach (var request in new[] { Request("n1"), Request("n2", credential: other), rejected, Request("n4", owner: other, credential: other) })
            await db.AddAsync(request);
        await db.TransitionAsync(rejected.Id, 1, Rejection());

        Assert.Equal(1, await db.WithRepository(r => r.CountPendingAsync(Credential, null, Ct)));
        Assert.Equal(2, await db.WithRepository(r => r.CountPendingAsync(null, Owner, Ct)));
        Assert.Equal(1, await db.WithRepository(r => r.CountPendingAsync(other, Owner, Ct)));
    }

    [Fact]
    public async Task Every_request_that_ended_without_success_counts_against_the_credential()
    {
        await using var db = await fixture.CreateAsync();
        var statuses = new[]
        {
            ApprovalStatus.Rejected, ApprovalStatus.Failed, ApprovalStatus.Interrupted, ApprovalStatus.Succeeded, ApprovalStatus.Pending,
        };
        foreach (var (status, i) in statuses.Select((x, i) => (x, i)))
        {
            var request = Request($"n{i}");
            await db.AddAsync(request);
            await db.ScalarAsync<object>($"UPDATE approvals.approval_requests SET \"Status\" = '{status}' WHERE \"Id\" = '{request.Id}' RETURNING 1");
        }
        var operation = Request("x").Operation;

        Assert.Equal(3, await db.WithRepository(r => r.CountUnsuccessfulOfOperationAsync(Credential, operation, Now.AddHours(-1), Ct)));
    }

    [Fact]
    public async Task The_list_is_filtered_by_owner_and_status_and_paged_from_newest_to_oldest()
    {
        await using var db = await fixture.CreateAsync();
        var mine = Enumerable.Range(0, 5).Select(i => Request($"n{i}", createdAt: Now.AddSeconds(i / 2))).ToList();
        foreach (var request in mine)
            await db.AddAsync(request);
        await db.AddAsync(Request("theirs", owner: Guid.NewGuid()));
        await db.TransitionAsync(mine[0].Id, 1, Rejection());

        var seen = new List<Guid>();
        ApprovalCursor? after = null;
        var pages = 0;
        do
        {
            var page = await db.WithRepository(r => r.ListAsync(new ApprovalQuery(Owner, null, after, 2), Ct));
            seen.AddRange(page.Items.Select(i => i.Id));
            Assert.True(page.NextCursor is null || ApprovalCursor.TryDecode(page.NextCursor, out _));
            ApprovalCursor.TryDecode(page.NextCursor, out after);
        }
        while (after is not null && ++pages < 10);

        Assert.Equal(mine.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Select(r => r.Id), seen);
        var pending = await db.WithRepository(r => r.ListAsync(new ApprovalQuery(Owner, ApprovalStatus.Pending, null, 50), Ct));
        Assert.Equal(4, pending.Items.Count);
        Assert.Null(pending.NextCursor);
        var everybody = await db.WithRepository(r => r.ListAsync(new ApprovalQuery(null, null, null, 50), Ct));
        Assert.Equal(6, everybody.Items.Count);
    }

    private static async Task<(List<Guid> Ids, string? Next)> PageAsync(ApprovalsTestDatabase db, ApprovalStatus? status, string? cursor,
        DateTimeOffset asOf)
    {
        ApprovalCursor? after = null;
        Assert.True(cursor is null || ApprovalCursor.TryDecode(cursor, out after));
        var page = await db.WithRepository(r => r.ListAsync(new ApprovalQuery(Owner, status, after, 2) { AsOf = asOf }, Ct));
        return (page.Items.Select(i => i.Id).ToList(), page.NextCursor);
    }

    private static async Task<List<Guid>> AllAsync(ApprovalsTestDatabase db, ApprovalStatus? status, DateTimeOffset asOf, string? cursor = null)
    {
        var seen = new List<Guid>();
        var pages = 0;
        do
        {
            var (ids, next) = await PageAsync(db, status, cursor, asOf);
            seen.AddRange(ids);
            cursor = next;
        }
        while (cursor is not null && ++pages < 10);
        return seen;
    }

    [Fact]
    public async Task Pending_requests_come_first_by_expiry_and_the_rest_from_newest_to_oldest()
    {
        await using var db = await fixture.CreateAsync();
        var pending = Enumerable.Range(0, 3).Select(i => Request($"p{i}", createdAt: Now.AddMinutes(i))).ToList();
        var due = Request("due", createdAt: Now.AddHours(-2));
        var rejected = Request("rejected", createdAt: Now.AddMinutes(5));
        foreach (var request in pending.AsEnumerable().Reverse().Append(due).Append(rejected))
            await db.AddAsync(request);
        await db.TransitionAsync(rejected.Id, 1, Rejection());
        var asOf = Now.AddMinutes(10);

        Assert.Equal([pending[0].Id, pending[1].Id, pending[2].Id, rejected.Id, due.Id], await AllAsync(db, null, asOf));
        Assert.Equal(pending.Select(r => r.Id), await AllAsync(db, ApprovalStatus.Pending, asOf));
        Assert.Equal([due.Id], await AllAsync(db, ApprovalStatus.Expired, asOf));
    }

    [Fact]
    public async Task A_request_that_leaves_the_pending_group_between_pages_is_not_repeated()
    {
        await using var db = await fixture.CreateAsync();
        var pending = Enumerable.Range(0, 4).Select(i => Request($"p{i}", createdAt: Now.AddMinutes(i))).ToList();
        var old = new[] { Request("r1", createdAt: Now.AddMinutes(-10)), Request("r2", createdAt: Now.AddMinutes(-20)) };
        foreach (var request in pending.Concat(old))
            await db.AddAsync(request);
        foreach (var request in old)
            await db.TransitionAsync(request.Id, 1, Rejection());

        var (first, cursor) = await PageAsync(db, null, null, Now.AddMinutes(10));
        Assert.Equal([pending[0].Id, pending[1].Id], first);

        // One already shown and one not shown yet change group after the first page.
        foreach (var request in new[] { pending[0], pending[2] })
            Assert.True(await db.TransitionAsync(request.Id, 1, Request().Reject(Owner, Session, Now.AddMinutes(11))));

        Assert.Equal([pending[3].Id, old[0].Id, old[1].Id], await AllAsync(db, null, Now.AddMinutes(12), cursor));
    }

    [Fact]
    public async Task A_request_decided_between_the_two_queries_of_the_first_page_does_not_end_the_list()
    {
        await using var db = await fixture.CreateAsync();
        var pending = new[] { Request("p0"), Request("p1", createdAt: Now.AddMinutes(1)) };
        var old = Request("r1", createdAt: Now.AddMinutes(-10));
        foreach (var request in pending.Append(old))
            await db.AddAsync(request);
        await db.TransitionAsync(old.Id, 1, Rejection());

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new ApprovalsTestDatabase.FixedTime(Now));
        services.AddApprovalsPersistence(o => o.ConnectionString = db.ConnectionString);
        services.ConfigureDbContext<ApprovalsDbContext>(o => o.AddInterceptors(new AfterFirstQuery(() =>
            db.TransitionAsync(pending[1].Id, 1, Request().Reject(Owner, Session, Now.AddMinutes(10))))));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var page = await scope.ServiceProvider.GetRequiredService<IApprovalRepository>()
            .ListAsync(new ApprovalQuery(Owner, null, null, 2) { AsOf = Now.AddMinutes(10) }, Ct);

        Assert.Equal(2, page.Items.Count);
        Assert.NotNull(page.NextCursor);
        Assert.Equal([old.Id], await AllAsync(db, null, Now.AddMinutes(12), page.NextCursor));
    }

    private sealed class AfterFirstQuery(Func<Task> meanwhile) : DbCommandInterceptor
    {
        private Func<Task>? _meanwhile = meanwhile;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _meanwhile, null) is { } once)
                await once();
            return result;
        }
    }

    [Fact]
    public async Task Due_requests_are_expired_in_batches_skipping_the_locked_ones()
    {
        await using var db = await fixture.CreateAsync();
        var due = Enumerable.Range(0, 5).Select(i => Request($"n{i}", createdAt: Now.AddHours(-3).AddMinutes(i))).ToList();
        var live = Request("live");
        foreach (var request in due.Append(live))
            await db.AddAsync(request);

        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand($"SELECT 1 FROM approvals.approval_requests WHERE \"Id\" = '{due[0].Id}' FOR UPDATE", connection, transaction);
            await command.ExecuteScalarAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Assert.Equal(3, (await db.WithRepository(r => r.ExpireDueAsync(Now, 3, timeout.Token))).Count);
            Assert.Single(await db.WithRepository(r => r.ExpireDueAsync(Now, 3, timeout.Token)));
        }

        Assert.Single(await db.WithRepository(r => r.ExpireDueAsync(Now, 3, Ct)));
        Assert.Empty(await db.WithRepository(r => r.ExpireDueAsync(Now, 3, Ct)));
        var expired = await db.GetAsync(due[0].Id);
        Assert.Equal((ApprovalStatus.Expired, 2), (expired!.Status, expired.Version));
        Assert.Equal(Now, expired.FinishedAt);
        Assert.Equal(ApprovalStatus.Pending, (await db.GetAsync(live.Id))!.Status);
    }

    [Fact]
    public async Task Executions_older_than_the_limit_are_marked_interrupted_in_batches()
    {
        await using var db = await fixture.CreateAsync();
        var old = new[] { Request("old1"), Request("old2") };
        var recent = Request("recent");
        var pending = Request("pending");
        foreach (var request in old.Append(recent).Append(pending))
            await db.AddAsync(request);
        foreach (var request in old)
            await db.TransitionAsync(request.Id, 1, Approval(Now.AddMinutes(-20)));
        await db.TransitionAsync(recent.Id, 1, Approval(Now.AddMinutes(-1)));
        var limit = Now.AddMinutes(-10);

        Assert.Single(await db.WithRepository(r => r.MarkStaleInterruptedAsync(limit, 1, Ct)));
        Assert.Single(await db.WithRepository(r => r.MarkStaleInterruptedAsync(limit, 10, Ct)));
        Assert.Empty(await db.WithRepository(r => r.MarkStaleInterruptedAsync(limit, 10, Ct)));

        var interrupted = await db.GetAsync(old[0].Id);
        Assert.Equal((ApprovalStatus.Interrupted, 3), (interrupted!.Status, interrupted.Version));
        Assert.Equal(Now, interrupted.FinishedAt);
        Assert.Equal(ApprovalStatus.Executing, (await db.GetAsync(recent.Id))!.Status);
        Assert.Equal(ApprovalStatus.Pending, (await db.GetAsync(pending.Id))!.Status);
    }

    [Fact]
    public async Task Only_requests_finished_before_the_limit_are_purged_in_batches()
    {
        await using var db = await fixture.CreateAsync();
        var finished = new[] { Request("r1"), Request("r2") };
        var recent = Request("recent");
        var pending = Request("pending", createdAt: Now.AddDays(-200));
        var executing = Request("executing");
        foreach (var request in finished.Append(recent).Append(pending).Append(executing))
            await db.AddAsync(request);
        foreach (var request in finished.Append(recent))
            await db.TransitionAsync(request.Id, 1, Rejection());
        await db.TransitionAsync(executing.Id, 1, Approval());
        await db.ScalarAsync<long>(
            $"WITH u AS (UPDATE approvals.approval_requests SET \"FinishedAt\" = \"FinishedAt\" - interval '100 days' WHERE \"Id\" IN ('{finished[0].Id}', '{finished[1].Id}') RETURNING 1) SELECT count(*) FROM u");
        var limit = Now.AddDays(-90);

        Assert.Equal(1, await db.WithRepository(r => r.PurgeFinishedAsync(limit, 1, Ct)));
        Assert.Equal(1, await db.WithRepository(r => r.PurgeFinishedAsync(limit, 10, Ct)));
        Assert.Equal(0, await db.WithRepository(r => r.PurgeFinishedAsync(limit, 10, Ct)));

        Assert.Equal(3L, await db.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
        Assert.NotNull(await db.GetAsync(recent.Id));
        Assert.NotNull(await db.GetAsync(pending.Id));
        Assert.NotNull(await db.GetAsync(executing.Id));
    }

    [Fact]
    public async Task A_nonce_is_consumed_once_also_after_the_process_restarts()
    {
        await using var db = await fixture.CreateAsync();
        var jti = Guid.NewGuid();

        Assert.True(await db.ConsumeAsync(jti));
        Assert.False(await db.ConsumeAsync(jti));

        await using var restarted = new ApprovalsTestDatabase(db.ConnectionString);
        Assert.False(await restarted.ConsumeAsync(jti));
    }

    [Fact]
    public async Task Of_many_concurrent_consumptions_of_a_nonce_one_succeeds()
    {
        await using var db = await fixture.CreateAsync();
        var jti = Guid.NewGuid();
        var go = Signal();
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await go.Task;
            return await db.ConsumeAsync(jti);
        })).ToArray();
        go.SetResult();

        Assert.Single(await Task.WhenAll(tasks), won => won);
    }

    [Fact]
    public async Task Only_expired_nonces_are_purged()
    {
        await using var db = await fixture.CreateAsync();
        var live = Guid.NewGuid();
        Assert.True(await db.ConsumeAsync(Guid.NewGuid(), Now.AddMinutes(-1)));
        Assert.True(await db.ConsumeAsync(live, Now.AddMinutes(1)));

        await using var scope = db.Scope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IConfirmationNonceStore>().PurgeExpiredAsync(Now, Ct));

        Assert.False(await db.ConsumeAsync(live));
    }

    [Fact]
    public async Task The_unit_of_work_rolls_back_on_failure_and_repeats_a_serialization_failure()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var work = scope.ServiceProvider.GetRequiredService<IApprovalsUnitOfWork>();
        var repository = scope.ServiceProvider.GetRequiredService<IApprovalRepository>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => work.ExecuteAsync<bool>(async ct =>
        {
            await repository.TryAddAsync(Request("lost"), ct);
            throw new InvalidOperationException("boom");
        }, Ct));
        var attempts = 0;
        var kept = Request("kept");
        await work.ExecuteAsync(async ct =>
        {
            Assert.True(await repository.TryAddAsync(kept, ct));
            if (++attempts == 1)
                throw new PostgresException("retry me", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
            return true;
        }, Ct);

        Assert.Equal(2, attempts);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM approvals.approval_requests"));
    }

    [Fact]
    public async Task Only_the_executions_of_other_instances_are_interrupted_at_startup()
    {
        await using var db = await fixture.CreateAsync();
        var own = await ExecutingAsync(db);
        var foreign = Request("foreign");
        await db.AddAsync(foreign);
        Assert.True(await db.TransitionAsync(foreign.Id, 1, foreign.Approve(Owner, Session, Guid.NewGuid(), false, Now)));

        var interrupted = await db.WithRepository(r => r.MarkInterruptedOfOtherInstancesAsync(Instance, 10, Ct));

        Assert.Equal([new ApprovalRef(foreign.Id, Owner)], interrupted);
        Assert.Equal(ApprovalStatus.Executing, (await db.GetAsync(own.Id))!.Status);
        Assert.Equal(ApprovalStatus.Interrupted, (await db.GetAsync(foreign.Id))!.Status);
    }

    [Fact]
    public async Task Pending_requests_are_listed_by_credential_and_cancelled_by_selector_unless_due()
    {
        await using var db = await fixture.CreateAsync();
        var requests = new[] { Request("a"), Request("b") };
        var due = Request("due", createdAt: Now.AddHours(-2));
        foreach (var request in requests.Append(due))
            await db.AddAsync(request);
        var kind = requests[0].RequesterKind;
        var credential = requests[0].RequesterCredentialId;

        var listed = await db.WithRepository(r => r.ListPendingRequestersAsync(Guid.Empty, 10, Ct));
        Assert.Equal([new PendingRequester(kind, credential)], listed);
        Assert.Empty(await db.WithRepository(r => r.ListPendingRequestersAsync(credential, 10, Ct)));

        foreach (var other in new PendingSelector[] { new(CredentialId: Guid.NewGuid()), new(OwnerUserId: Guid.NewGuid()), new(ClientId: "x") })
            Assert.Empty(await db.WithRepository(r => r.CancelPendingAsync(other, "requester_revoked", Now, 10, Ct)));
        var selector = new PendingSelector(credential, Owner, requests[0].ClientId);
        Assert.Single(await db.WithRepository(r => r.CancelPendingAsync(selector, "requester_revoked", Now, 1, Ct)));
        Assert.Single(await db.WithRepository(r => r.CancelPendingAsync(selector, "requester_revoked", Now, 10, Ct)));
        Assert.Empty(await db.WithRepository(r => r.CancelPendingAsync(selector, "requester_revoked", Now, 10, Ct)));

        var cancelled = (await db.GetAsync(requests[0].Id))!;
        Assert.Equal((ApprovalStatus.Cancelled, "requester_revoked", 2), (cancelled.Status, cancelled.FailureCode, cancelled.Version));
        Assert.Equal(Now, cancelled.FinishedAt);
        Assert.Equal(ApprovalStatus.Pending, (await db.GetAsync(due.Id))!.Status);
    }
}
