using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Agent.Pc.State.Sqlite;
using Xunit;

namespace DeviceCloud.Integration.Tests.Agent;

public sealed class AgentStateStoreTests : IDisposable
{
    private readonly StateFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task A_result_and_its_index_row_are_saved_in_the_same_transaction()
    {
        var run = Guid.NewGuid();
        var scan = Guid.NewGuid();
        var crash = new StateFolder();
        var armed = false;
        var commits = 0;
        var options = new SqliteStateOptions
        {
            BeforeCommit = () =>
            {
                if (!armed)
                    return;
                commits++;
                // What a process that dies here leaves on disk.
                foreach (var file in new[] { "state.db", "state.db-wal" })
                    File.Copy(Path.Combine(_folder.Root, file), Path.Combine(crash.Root, file), overwrite: true);
                throw new InvalidOperationException("The process dies.");
            },
        };
        using (crash)
        {
            await using var store = await _folder.OpenAsync(options);
            await store.SaveRunAsync(StateFolder.Run(run));
            await store.SaveRunEntriesAsync([StateFolder.RunEntry(run, 1, "a.txt")]);
            armed = true;

            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveEntryResultsAsync(
                [StateFolder.RunEntry(run, 1, "a.txt", "unchanged")], [StateFolder.Index("a.txt", scan)]));

            Assert.Equal(1, commits);
            Assert.Null(Assert.Single(await store.GetRunEntriesAsync(run)).Result);
            Assert.Null(await store.GetIndexEntryAsync(StateFolder.Job, "Docs", "a.txt"));

            await using var after = await crash.OpenAsync();
            Assert.Equal(StateOpening.Existing, after.Opening);
            Assert.Null(Assert.Single(await after.GetRunEntriesAsync(run)).Result);
            Assert.Null(await after.GetIndexEntryAsync(StateFolder.Job, "Docs", "a.txt"));
        }
    }

    [Fact]
    public async Task The_cli_reads_the_committed_state_while_the_owner_is_writing()
    {
        var run = Guid.NewGuid();
        SqliteAgentStateStore? cli = null;
        IReadOnlyList<LocalRunEntry>? seen = null;
        var options = new SqliteStateOptions
        {
            BeforeCommit = () =>
            {
                if (cli is not null)
                    seen = cli.GetRunEntriesAsync(run).GetAwaiter().GetResult();
            },
        };
        await using var owner = await _folder.OpenAsync(options);
        await owner.SaveRunAsync(StateFolder.Run(run));
        await owner.SaveRunEntriesAsync([StateFolder.RunEntry(run, 1, "a.txt")]);
        await using var reader = await _folder.OpenClientAsync();
        cli = reader;

        await owner.SaveRunEntriesAsync([StateFolder.RunEntry(run, 1, "a.txt", "unchanged")]);

        cli = null;
        Assert.Null(Assert.Single(seen!).Result);
        Assert.Equal("unchanged", Assert.Single(await reader.GetRunEntriesAsync(run)).Result);
    }

    [Fact]
    public async Task The_cli_and_the_owner_write_at_the_same_time()
    {
        var run = Guid.NewGuid();
        await using var owner = await _folder.OpenAsync();
        await owner.SaveRunAsync(StateFolder.Run(run));
        await using var cli = await _folder.OpenClientAsync();

        await Task.WhenAll(
            Task.Run(async () =>
            {
                for (var i = 0; i < 200; i++)
                    await owner.SaveRunEntriesAsync([StateFolder.RunEntry(run, i, $"f{i}")]);
            }),
            Task.Run(async () =>
            {
                for (var i = 0; i < 200; i++)
                {
                    await cli.AddCommandAsync(Command(Guid.NewGuid()));
                    await cli.GetRunEntriesAsync(run);
                }
            }));

        Assert.Equal(200, (await owner.GetRunEntriesAsync(run)).Count);
        Assert.Equal(200, (await owner.GetCommandsAsync(LocalCommandState.Queued)).Count);
    }

    [Fact]
    public async Task Every_record_survives_a_reopen()
    {
        var run = Guid.NewGuid();
        var command = Command(Guid.NewGuid());
        var job = new JobCopy(StateFolder.Job, 3, true, "{\"name\":\"Fotos\"}", StateFolder.Now);
        var pending = new PendingPlanEntry(StateFolder.Job, 1, "Docs", "p.txt", PlanEntryKind.Deletion, null, null, null);
        var batch = new LocalRunBatch(run, 1, Guid.NewGuid(), 5, 1, LocalRunBatchState.Accepted);
        var issue = new LocalRunIssue(run, 1, "Docs", null, "client_unreadable");
        var item = new RestoreItem(command.Id, 1, "Docs/a", Guid.NewGuid(), Guid.NewGuid(), new string('b', 64), 4,
            StateFolder.Now, "/tmp/a", RestoreItemState.Skipped, "exists");
        var note = new StatusNote("clock", StatusSeverity.Warning, "{}", StateFolder.Now);
        var entry = StateFolder.RunEntry(run, 1, "a.txt", "upload") with
        {
            EntryId = Guid.NewGuid(), UploadId = "u1", TusLocation = "/tus/u1", Attempts = 2,
        };
        var saved = StateFolder.Run(run) with { FinishedAt = StateFolder.Now, EndReason = "x", StatsJson = "{}" };

        await using (var store = await _folder.OpenAsync())
        {
            await store.SetConfigAsync(new Dictionary<string, string?> { [AgentConfigKeys.DeviceId] = "d", ["gone"] = "1" });
            await store.SetConfigAsync(new Dictionary<string, string?> { ["gone"] = null });
            await store.ReplaceJobCopiesAsync([job], "\"etag-1\"");
            await store.SaveRunAsync(saved);
            await store.ReplacePendingPlanAsync(StateFolder.Job, [pending]);
            await store.SaveRunBatchAsync(batch);
            await store.SaveRunEntriesAsync([entry]);
            await store.AddRunIssuesAsync([issue]);
            await store.AddCommandAsync(command);
            await store.SaveRestoreItemsAsync([item]);
            await store.SaveStatusNoteAsync(note);
        }

        await using var read = await _folder.OpenAsync();

        Assert.Equal("d", await read.GetConfigAsync(AgentConfigKeys.DeviceId));
        Assert.Null(await read.GetConfigAsync("gone"));
        Assert.Equal("\"etag-1\"", await read.GetConfigAsync(AgentConfigKeys.JobsETag));
        Assert.Equal(job, Assert.Single(await read.GetJobCopiesAsync()));
        Assert.Equal(saved, await read.GetRunAsync(run));
        Assert.Equal(saved, await read.GetLatestRunAsync(StateFolder.Job));
        Assert.Equal(saved, Assert.Single(await read.GetUnfinishedRunsAsync()));
        Assert.Equal(pending, Assert.Single(await read.GetPendingPlanAsync(StateFolder.Job)));
        Assert.Equal(batch, Assert.Single(await read.GetRunBatchesAsync(run)));
        Assert.Equal(entry, Assert.Single(await read.GetRunEntriesAsync(run)));
        Assert.Equal(issue, Assert.Single(await read.GetRunIssuesAsync(run)));
        Assert.Equal(command, await read.GetCommandAsync(command.Id));
        Assert.Equal(item, Assert.Single(await read.GetRestoreItemsAsync(command.Id)));
        Assert.Equal(note, Assert.Single(await read.GetStatusNotesAsync()));

        await read.RemoveStatusNoteAsync(note.Key);
        await read.SaveRunAsync(saved with { Phase = LocalRunPhase.Done });
        Assert.Empty(await read.GetStatusNotesAsync());
        Assert.Empty(await read.GetUnfinishedRunsAsync());
    }

    [Fact]
    public async Task Candidates_need_a_baseline_a_confirmed_entry_and_no_sighting_in_the_scan()
    {
        var previous = Guid.NewGuid();
        var scan = Guid.NewGuid();
        await using var store = await _folder.OpenAsync();
        await store.SaveSourceStateAsync(StateFolder.Source());
        await store.SaveSourceStateAsync(StateFolder.Source("New", BaselineState.None));
        await store.SaveIndexEntriesAsync(
        [
            StateFolder.Index("gone", previous),
            StateFolder.Index("seen", previous),
            StateFolder.Index("pending", previous, state: IndexEntryState.Pending),
            StateFolder.Index("reported", previous, state: IndexEntryState.DeletionReported),
            StateFolder.Index("gone", previous, "New"),
        ]);
        await store.MarkSeenAsync(StateFolder.Job, "Docs", ["seen"], scan);

        Assert.Equal("gone", Assert.Single(await store.GetDeletionCandidatesAsync(StateFolder.Job, "Docs", scan)).RelativePath);
        Assert.Empty(await store.GetDeletionCandidatesAsync(StateFolder.Job, "New", scan));

        await store.RemoveIndexEntriesAsync(StateFolder.Job, "Docs", ["gone"]);
        Assert.Empty(await store.GetDeletionCandidatesAsync(StateFolder.Job, "Docs", scan));
    }

    [Fact]
    public async Task A_renamed_source_takes_its_index_and_a_removed_one_loses_it()
    {
        await using var store = await _folder.OpenAsync();
        await store.SaveSourceStateAsync(StateFolder.Source());
        await store.SaveIndexEntriesAsync([StateFolder.Index("Ab", Guid.NewGuid()), StateFolder.Index("ab", Guid.NewGuid())]);

        await store.RenameSourceAsync(StateFolder.Job, "Docs", "Papers");

        Assert.Null(await store.GetSourceStateAsync(StateFolder.Job, "Docs"));
        Assert.NotNull(await store.GetSourceStateAsync(StateFolder.Job, "Papers"));
        Assert.Equal(["Ab", "ab"], (await store.GetIndexEntriesAsync(StateFolder.Job, "Papers")).Select(e => e.RelativePath));

        await store.RemoveSourceAsync(StateFolder.Job, "Papers");

        Assert.Empty(await store.GetSourceStatesAsync());
        Assert.Empty(await store.GetIndexEntriesAsync(StateFolder.Job, "Papers"));
    }

    [Fact]
    public async Task A_run_keeps_at_most_a_thousand_issues()
    {
        var run = Guid.NewGuid();
        await using var store = await _folder.OpenAsync();
        await store.SaveRunAsync(StateFolder.Run(run));

        await store.AddRunIssuesAsync([.. Enumerable.Range(1, 999).Select(i => new LocalRunIssue(run, i, "Docs", $"f{i}", "client_locked"))]);
        await store.AddRunIssuesAsync([.. Enumerable.Range(1000, 5).Select(i => new LocalRunIssue(run, i, "Docs", $"f{i}", "client_locked"))]);

        Assert.Equal(1000, (await store.GetRunIssuesAsync(run)).Count);
    }

    [Fact]
    public async Task A_finished_command_is_not_overwritten()
    {
        await using var store = await _folder.OpenAsync();
        var command = Command(Guid.NewGuid());
        await store.AddCommandAsync(command);

        Assert.True(await store.UpdateCommandAsync(command with { State = LocalCommandState.Cancelled }));
        Assert.False(await store.UpdateCommandAsync(command with { State = LocalCommandState.Running }));

        Assert.Equal(LocalCommandState.Cancelled, (await store.GetCommandAsync(command.Id))!.State);
    }

    [Fact]
    public async Task A_redeemed_link_code_is_not_left_in_the_database_files()
    {
        const string code = "LINKCODE-7Q2M-93KD-XW41";
        await using var store = await _folder.OpenAsync();
        var command = Command(Guid.NewGuid()) with { Kind = LocalCommandKind.Link, ArgsJson = $"{{\"code\":\"{code}\"}}" };
        await store.AddCommandAsync(command);
        Assert.Contains(code, ReadDatabaseFiles(), StringComparison.Ordinal);

        await store.UpdateCommandAsync(command with { ArgsJson = "{}", State = LocalCommandState.Succeeded });

        Assert.DoesNotContain(code, ReadDatabaseFiles(), StringComparison.Ordinal);
    }

    private string ReadDatabaseFiles()
    {
        var text = new System.Text.StringBuilder();
        foreach (var file in Directory.GetFiles(_folder.Root, "state.db*").Where(f => !f.EndsWith("-shm", StringComparison.Ordinal)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            text.Append(System.Text.Encoding.Latin1.GetString(bytes));
        }

        return text.ToString();
    }

    private static LocalCommand Command(Guid id) => new(
        id, LocalCommandKind.RunNow, "{}", LocalCommandState.Queued, null, null, StateFolder.Now, StateFolder.Now, 1234);
}
