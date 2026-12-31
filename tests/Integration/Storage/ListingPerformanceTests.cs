using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Authorization;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Xunit.Abstractions;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0176 / Q55 / Q56: cost, end to end over HTTP, of the filtered listing, the breadcrumbs, the search and the preparation of a ZIP on the
/// data of 0094 (100 000 Nodes, depth 128, 10 000 ACEs, 50 groups), with real PostgreSQL and the real Host behind the in-memory test server.
/// On top of the data of 0094 it adds: a folder of 500 files at depth 119, a folder of 10 000 files under the root, and 1 % of the Nodes of the
/// tree renamed to «Foto …» (what the search finds). <c>DC_PERF_SCALE=n</c> divides volumes and repetitions while the bench is developed;
/// the numbers of a scaled run are not a measurement.
/// </summary>
[Trait("Category", "Performance")]
public sealed class ListingPerformanceTests(IdentityDatabaseFixture fixture, ITestOutputHelper output) : IClassFixture<IdentityDatabaseFixture>
{
    private const int TotalNodes = 100_000;
    private const int AceCount = 10_000;
    private const int FolderChildren = 500;
    private const int ZipFiles = 10_000;
    private const int RenamedForSearch = 1_000;
    private const int Repetitions = 200;
    private const int WarmUp = 20;
    private const int FileSize = 1000;

    private readonly List<string> _report = [];
    private readonly List<string> _failures = [];

    [PerformanceFact]
    public async Task Listing_breadcrumbs_search_and_zip_preparation_meet_their_targets()
    {
        var scale = int.TryParse(Environment.GetEnvironmentVariable("DC_PERF_SCALE"), out var s) && s > 1 ? s : 1;
        var (totalNodes, aceCount, zipFiles, renamed, repetitions) =
            (TotalNodes / scale, AceCount / scale, ZipFiles / scale, RenamedForSearch / scale, Math.Max(5, Repetitions / scale));

        var database = $"listperf_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = fixture.ConnectionStringFor(database);
        var recorder = new SearchCommandRecorder();
        // The only limit raised for the bench: the one of the login, so that each case can open its own fresh Session.
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services => services.ConfigureDbContext<StorageDbContext>(o => o.AddInterceptors(recorder)));
        try
        {
            var setup = Stopwatch.StartNew();
            var acl = await IdentityHttp.SeedUserAsync(host, "acl", GlobalRole.User);
            var owner = await IdentityHttp.SeedUserAsync(host, "duena", GlobalRole.User);
            var random = new Random(94);
            var (spine, _, all) = await AuthorizationPerformanceTests.LoadAsync(host, connectionString, random, acl.Value, totalNodes, aceCount);
            var data = await ExtendAsync(connectionString, spine, all, random, acl.Value, owner.Value, zipFiles, renamed);
            setup.Stop();

            Line($"ENV cores={Environment.ProcessorCount} memory={MemoryGiB():F1}GiB postgres=\"{await ScalarAsync(connectionString, "SHOW server_version")}\" scale={scale}");
            Line($"DATA nodes={await ScalarAsync(connectionString, "SELECT count(*) FROM storage.nodes")} closure={await ScalarAsync(connectionString, "SELECT count(*) FROM storage.node_closure")} " +
                 $"aces={await ScalarAsync(connectionString, "SELECT count(*) FROM \"authorization\".aces")} files={await ScalarAsync(connectionString, "SELECT count(*) FROM storage.file_versions")} " +
                 $"searchMatches={renamed} setup={setup.Elapsed.TotalSeconds:F1}s repetitions={repetitions} warmUp={WarmUp}");

            using var client = host.SecureClient();
            client.Timeout = TimeSpan.FromMinutes(5);
            Task<string> Acl() => IdentityHttp.LoginAsync(host, "acl");
            Task<string> Owner() => IdentityHttp.LoginAsync(host, "duena");

            // ListChildren of 500 children: per child (ACL) and with the shortcut of the basis (owner).
            var listing = $"/api/nodes/{data.Folder}/children?limit={FolderChildren}";
            void All500(JsonElement page)
            {
                var ids = page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToHashSet();
                Assert.Equal(FolderChildren, ids.Count);
                Assert.True(ids.SetEquals(data.FolderFiles), "The listing returned Nodes that are not the files of the folder.");
                Assert.All(page.GetProperty("items").EnumerateArray(), i => Assert.Equal(FileSize, i.GetProperty("current").GetProperty("size").GetInt32()));
                Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
            }

            await MeasureAsync(client, "ListChildren 500, ACL", 150, repetitions, await Acl(), () => Get(listing), HttpStatusCode.OK, All500);
            await MeasureAsync(client, "ListChildren 500, owner shortcut", 50, repetitions, await Owner(), () => Get(listing), HttpStatusCode.OK, All500);

            // GetNode with breadcrumbs at depth 64.
            var deep = spine[63];
            var node = $"/api/nodes/{deep}";
            var shown = "";
            void Breadcrumbs(JsonElement view, bool whole)
            {
                var path = view.GetProperty("path").EnumerateArray().ToList();
                Assert.Equal(deep, path[^1].GetProperty("id").GetGuid());
                var hidden = path.Count(p => !p.TryGetProperty("id", out var id) || id.ValueKind == JsonValueKind.Null); // a hidden run has no id
                shown = $"items={path.Count} hiddenRuns={hidden}";
                if (whole)
                {
                    Assert.Equal(65, path.Count); // the root of the Space and the 64 levels
                    Assert.Equal(0, hidden);
                }
            }

            await MeasureAsync(client, "GetNode depth 64, ACL", 50, repetitions, await Acl(), () => Get(node), HttpStatusCode.OK, v => Breadcrumbs(v, false));
            Line($"  breadcrumbs ACL: {shown}");
            await MeasureAsync(client, "GetNode depth 64, owner", 50, repetitions, await Owner(), () => Get(node), HttpStatusCode.OK, v => Breadcrumbs(v, true));
            Line($"  breadcrumbs owner: {shown}");

            // Search of «fot» from the root of the Space, first page.
            var search = $"/api/nodes/{data.Root}/search?q=fot";
            var found = new HashSet<Guid>();
            var depth = 0;
            void Results(JsonElement page)
            {
                var items = page.GetProperty("items").EnumerateArray().ToList();
                Assert.NotEmpty(items);
                if (scale == 1) Assert.Equal(100, items.Count); // a whole page, and more to come
                Assert.All(items, i => Assert.StartsWith("Foto ", i.GetProperty("name").GetString(), StringComparison.Ordinal));
                found = items.Select(i => i.GetProperty("id").GetGuid()).ToHashSet();
                depth = items.Max(i => i.GetProperty("path").GetArrayLength());
                if (scale == 1) Assert.Equal(JsonValueKind.String, page.GetProperty("nextCursor").ValueKind);
            }

            await MeasureAsync(client, "Search \"fot\", owner shortcut", 300, repetitions, await Owner(), () => Get(search), HttpStatusCode.OK, Results);
            var ownerPage = found;
            Line($"  search owner: results={ownerPage.Count} longestPath={depth}");
            recorder.Capturing = true;
            await MeasureAsync(client, "Search \"fot\", ACL", 300, repetitions, await Acl(), () => Get(search), HttpStatusCode.OK, Results);
            var aclPage = found;
            Line($"  search ACL: results={aclPage.Count} longestPath={depth} notInOwnerPage={aclPage.Except(ownerPage).Count()}");
            Assert.False(aclPage.SetEquals(ownerPage), "The ACL user got the page of the owner: nothing was filtered.");
            await AssertReadableAsync(host, acl.Value, aclPage);

            // Q143: the statement the server really sent for that request, with its parameters, must be able to use the trigram index. Which plan
            // PostgreSQL picks on its own depends on the volume, so it is only reported.
            var (sql, parameters) = recorder.Search ?? throw new InvalidOperationException("The search statement was not recorded.");
            var plan = await ExplainAsync(connectionString, sql, parameters);
            Line($"SQL {sql.ReplaceLineEndings(" ")}");
            Line($"PARAMS {string.Join(", ", parameters.Select(x => $"{x.Name}={x.Value}"))}");
            var used = plan.Contains("ix_nodes_name_trgm", StringComparison.Ordinal) ? "uses" : "does not use";
            Line($"PLAN (informative: {used} ix_nodes_name_trgm)\n{plan}");
            var forced = await ExplainAsync(connectionString, sql, parameters, seqScan: false);
            Line("PLAN with enable_seqscan=off\n" + forced);
            if (!forced.Contains("ix_nodes_name_trgm", StringComparison.Ordinal))
                _failures.Add("The search statement cannot use ix_nodes_name_trgm: it is not in its plan even with enable_seqscan=off.");
            // Informative: the same statement with a text far less frequent.
            Line("PLAN of the same statement for «DOC-001», 100 matches (informative)\n" + await ExplainAsync(connectionString, sql,
                [.. parameters.Select(x => x.Name.TrimStart('@') == "pattern" ? (x.Name, (object?)"%DOC-001%") : x)]));

            // Preparation of a ZIP of 10 000 files.
            var zip = $"/api/nodes/{data.ZipFolder}/zip-tickets";
            void Prepared(JsonElement ticket)
            {
                Assert.Equal(zipFiles, ticket.GetProperty("fileCount").GetInt32());
                Assert.Equal((long)zipFiles * FileSize, ticket.GetProperty("totalBytes").GetInt64());
            }

            await MeasureAsync(client, $"ZIP ticket {zipFiles} files, owner shortcut", 5000, repetitions, Owner, () => Post(zip), HttpStatusCode.Created, Prepared);
            await MeasureAsync(client, $"ZIP ticket {zipFiles} files, ACL", 5000, repetitions, Acl, () => Post(zip), HttpStatusCode.Created, Prepared);

            // A Token scoped to the folder: the shortcuts do not skip the scope. Informative times, the issue sets no target for a Token.
            foreach (var (label, user, target) in new[] { ("owner", owner, 50), ("ACL user", acl, 150) })
            {
                var token = await ScopedTokenAsync(host, user, data.Folder);
                await MeasureAsync(client, $"ListChildren 500, Token of the {label} scoped to the folder (informative)", target, repetitions, token,
                    () => Get(listing), HttpStatusCode.OK, All500, enforce: false);
                foreach (var outside in new[] { data.ZipFolder, data.Root, spine[117] })
                {
                    using var request = Get($"/api/nodes/{outside}/children");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var response = await client.SendAsync(request);
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
            }

            Assert.True(_failures.Count == 0, string.Join("\n", _failures) + "\n" + string.Join("\n", _report.Where(l => l.StartsWith("PERF", StringComparison.Ordinal))));
        }
        finally
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        }
    }

    private static HttpRequestMessage Get(string path) => new(HttpMethod.Get, path);

    private static HttpRequestMessage Post(string path) => new(HttpMethod.Post, path);

    private void Line(string line)
    {
        _report.Add(line);
        output.WriteLine(line);
        Console.WriteLine(line);
    }

    private Task MeasureAsync(HttpClient client, string name, int targetMs, int repetitions, string bearer, Func<HttpRequestMessage> request,
        HttpStatusCode expected, Action<JsonElement> check, bool enforce = true) =>
        MeasureAsync(client, name, targetMs, repetitions, () => Task.FromResult(bearer), request, expected, check, enforce);

    /// <summary>
    /// Times from sending the request until the whole body is read. Every response, measured or not, must have the expected status (so a 429 or a
    /// 401 fails the bench) and the expected content. The Session is renewed every 50 repetitions, outside the timing, for the slow cases.
    /// </summary>
    private async Task MeasureAsync(HttpClient client, string name, int targetMs, int repetitions, Func<Task<string>> login, Func<HttpRequestMessage> request,
        HttpStatusCode expected, Action<JsonElement> check, bool enforce = true)
    {
        var bearer = await login();
        var times = new List<double>(repetitions);
        for (var i = -WarmUp; i < repetitions; i++)
        {
            if (i > 0 && i % 50 == 0)
                bearer = await login();
            using var message = request();
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var watch = Stopwatch.StartNew();
            using var response = await client.SendAsync(message);
            var body = await response.Content.ReadAsByteArrayAsync();
            watch.Stop();
            Assert.True(response.StatusCode == expected, $"{name}: {(int)response.StatusCode} {System.Text.Encoding.UTF8.GetString(body)}");
            using var json = JsonDocument.Parse(body);
            check(json.RootElement);
            if (i >= 0)
                times.Add(watch.Elapsed.TotalMilliseconds);
        }

        var sorted = times.Order().ToArray();
        double At(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        var p95 = At(0.95);
        var met = p95 <= targetMs;
        Line(string.Create(CultureInfo.InvariantCulture,
            $"PERF {name}: n={times.Count} p50={At(0.50):F1} p95={p95:F1} max={sorted[^1]:F1} ms; target p95<={targetMs} ms: {(met ? "MET" : "NOT MET")}"));
        if (!met && enforce)
            _failures.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: p95 {p95:F1} ms > {targetMs} ms."));

        await BreakdownAsync(client, bearer, request);
    }

    /// <summary>
    /// One more request, outside the measurement, noting every statement it sends to PostgreSQL (Npgsql's own activities, so those of every
    /// module): how many, how long they took and the three costliest texts. It says where the time of a case goes.
    /// </summary>
    private async Task BreakdownAsync(HttpClient client, string bearer, Func<HttpRequestMessage> request)
    {
        var statements = new ConcurrentQueue<(double Ms, string Sql)>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => statements.Enqueue((activity.Duration.TotalMilliseconds,
                (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement") ?? activity.DisplayName).ToString()!)),
        };
        ActivitySource.AddActivityListener(listener);
        using var message = request();
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        var watch = Stopwatch.StartNew();
        using var response = await client.SendAsync(message);
        await response.Content.ReadAsByteArrayAsync();
        watch.Stop();
        Assert.True(response.IsSuccessStatusCode);
        var costliest = statements.GroupBy(x => x.Sql).Select(g => (Count: g.Count(), Ms: g.Sum(x => x.Ms), g.Key))
            .OrderByDescending(g => g.Ms).Take(3)
            .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Count}x {g.Ms:F1} ms [{Shorten(g.Key)}]"));
        Line(string.Create(CultureInfo.InvariantCulture,
            $"  one request: {watch.Elapsed.TotalMilliseconds:F1} ms; {statements.Count} statements, {statements.Sum(x => x.Ms):F1} ms in them; costliest: {string.Join(" | ", costliest)}"));
    }

    private static string Shorten(string sql)
    {
        var flat = string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var from = Math.Max(0, flat.IndexOf(" FROM ", StringComparison.OrdinalIgnoreCase));
        return flat.Length <= 160 ? flat : flat[..40] + " ..." + flat[from..Math.Min(flat.Length, from + 140)];
    }

    private sealed record Data(Guid Root, Guid Folder, HashSet<Guid> FolderFiles, Guid ZipFolder);

    /// <summary>What the bench adds to the data of 0094.</summary>
    private static async Task<Data> ExtendAsync(string connectionString, List<Guid> spine, List<Guid> all, Random random, Guid acl, Guid owner,
        int zipFiles, int renamed)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { CommandTimeout = 900 }.ConnectionString);
        await connection.OpenAsync();

        async Task RunAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync();
        }

        var root = all[0];
        await RunAsync("SET session_replication_role = replica");
        await RunAsync("CREATE TEMP TABLE added (id uuid, i bigint)");
        await RunAsync("UPDATE storage.spaces SET \"OwnerUserId\" = @owner", ("owner", owner));

        async Task<Guid> AddFolderAsync(Guid parent, string name)
        {
            var id = Guid.NewGuid();
            await RunAsync("""
                INSERT INTO storage.nodes ("Id","SpaceId","ParentId","Kind","Name","NormalizedName","State","CreatedAt","UpdatedAt")
                SELECT @id, "SpaceId", "Id", 'Folder', @name, upper(@name), 'Active', now(), now() FROM storage.nodes WHERE "Id" = @parent;
                INSERT INTO storage.node_closure ("AncestorId","DescendantId","Depth")
                SELECT "AncestorId", @id, "Depth" + 1 FROM storage.node_closure WHERE "DescendantId" = @parent
                UNION ALL SELECT @id, @id, 0;
                """, ("id", id), ("parent", parent), ("name", name));
            return id;
        }

        async Task<HashSet<Guid>> AddFilesAsync(Guid folder, int count, string prefix, int hashBase)
        {
            var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
            await RunAsync("""
                INSERT INTO added SELECT u.id, u.i FROM unnest(@ids) WITH ORDINALITY AS u(id, i);
                INSERT INTO storage.nodes ("Id","SpaceId","ParentId","Kind","Name","NormalizedName","State","CreatedAt","UpdatedAt")
                SELECT a.id, p."SpaceId", p."Id", 'File', @prefix || lpad(a.i::text, 5, '0') || '.jpg', upper(@prefix || lpad(a.i::text, 5, '0') || '.jpg'), 'Active', now(), now()
                FROM added a JOIN storage.nodes p ON p."Id" = @folder;
                INSERT INTO storage.node_closure ("AncestorId","DescendantId","Depth")
                SELECT c."AncestorId", a.id, c."Depth" + 1 FROM added a JOIN storage.node_closure c ON c."DescendantId" = @folder
                UNION ALL SELECT a.id, a.id, 0 FROM added a;
                INSERT INTO storage.blobs ("Hash","Size","ReservedAt","StoredAt","RefCount","State")
                SELECT lpad(to_hex(@base + a.i), 64, '0'), @size, now(), now(), 1, 'Present' FROM added a;
                INSERT INTO storage.file_versions ("Id","NodeId","BlobHash","Size","SourceMTime","UploadedAt","UploadedByType","UploadedById","UploadedByUserId","IsCurrent")
                SELECT gen_random_uuid(), a.id, lpad(to_hex(@base + a.i), 64, '0'), @size, now(), now(), 'User', @owner, @owner, true FROM added a;
                TRUNCATE added;
                """, ("ids", ids), ("folder", folder), ("prefix", prefix), ("base", (long)hashBase), ("size", (long)FileSize), ("owner", owner));
            return [.. ids];
        }

        // Depth 119 (under the spine node of depth 118), so the files are as deep as the 500 children of 0094.
        var listed = await AddFolderAsync(spine[117], "listado");
        var listedFiles = await AddFilesAsync(listed, FolderChildren, "doc-", 0);
        var zipFolder = await AddFolderAsync(root, "comprimir");
        await AddFilesAsync(zipFolder, zipFiles, "fichero-", 1_000_000);

        // What the search finds: Nodes spread over the tree of 0094 (deep paths and its random ACEs included). Hexadecimal names never contain «fot».
        var targets = all.Skip(spine.Count + 1).OrderBy(_ => random.Next()).Take(renamed).ToArray();
        await RunAsync("UPDATE storage.nodes SET \"Name\" = 'Foto ' || \"Name\", \"NormalizedName\" = 'FOTO ' || upper(\"NormalizedName\") WHERE \"Id\" = ANY(@ids)",
            ("ids", targets));

        // Read for the ACL user on the root (search, ZIP), on the listed folder and on the deep Node: its own ACE, which wins over the groups there.
        foreach (var target in new[] { root, listed, spine[63] })
            await RunAsync("""
                INSERT INTO "authorization".node_acls ("NodeId","SpaceId","InheritanceCut","Version","UpdatedAt","UpdatedByUserId")
                SELECT "Id", "SpaceId", false, 1, now(), @owner FROM storage.nodes WHERE "Id" = @node ON CONFLICT DO NOTHING;
                DELETE FROM "authorization".aces WHERE "NodeId" = @node AND "UserId" = @acl;
                INSERT INTO "authorization".aces ("Id","NodeId","PrincipalType","UserId","GroupId","Allow","Deny","CreatedAt","CreatedByUserId","UpdatedAt","UpdatedByUserId")
                VALUES (gen_random_uuid(), @node, 'User', @acl, NULL, 1, 0, now(), @owner, now(), @owner);
                """, ("node", target), ("acl", acl), ("owner", owner));

        // The steady state of a server: without this, autovacuum and a checkpoint of the bulk load run during the first cases measured.
        await RunAsync("SET session_replication_role = DEFAULT");
        await RunAsync("VACUUM (ANALYZE)");
        await RunAsync("CHECKPOINT");
        return new Data(root, listed, listedFiles, zipFolder);
    }

    private static async Task AssertReadableAsync(OidcTestHost host, Guid userId, IReadOnlyCollection<Guid> nodes)
    {
        var principal = new CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.User, userId, userId, DeviceCloud.Identity.Contracts.GlobalRole.User,
            null, Guid.NewGuid(), SessionKind.Pwa);
        foreach (var id in nodes)
        {
            await using var scope = host.Factory.Services.CreateAsyncScope();
            var decision = await scope.ServiceProvider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(principal, "read", id, CancellationToken.None);
            Assert.IsType<AuthorizationDecision.Allowed>(decision);
        }
    }

    private static async Task<string> ScopedTokenAsync(OidcTestHost host, IdentityUserId user, Guid folder)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(Token.Issue(TokenId.New(), user, TokenKind.ApiKey, "bench",
            generated.Prefix, generated.Hash, DeviceCloud.Identity.Domain.TokenScope.Create([folder], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    private static async Task<string> ExplainAsync(string connectionString, string sql, IReadOnlyList<(string Name, object? Value)> parameters,
        bool seqScan = true)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        if (!seqScan)
        {
            await using var discourage = new NpgsqlCommand("SET enable_seqscan = off", connection);
            await discourage.ExecuteNonQueryAsync();
        }

        await using var command = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value!);
        await using var reader = await command.ExecuteReaderAsync();
        var plan = new System.Text.StringBuilder();
        while (await reader.ReadAsync())
            plan.AppendLine(reader.GetString(0));
        return plan.ToString();
    }

    private static async Task<string> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
    }

    // The machine's memory (MemTotal), not what the GC of the test process is allowed to use.
    private static double MemoryGiB() => File.Exists("/proc/meminfo")
        ? long.Parse(File.ReadLines("/proc/meminfo").First(l => l.StartsWith("MemTotal:", StringComparison.Ordinal)).Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) / 1024d / 1024
        : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024d / 1024 / 1024;

    /// <summary>Keeps the text and parameters of the name search the server sends while <see cref="Capturing"/>.</summary>
    private sealed class SearchCommandRecorder : DbCommandInterceptor
    {
        public bool Capturing { get; set; }

        public (string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)? Search { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Capturing && Search is null && command.CommandText.Contains(" LIKE @pattern", StringComparison.Ordinal))
                Search = (command.CommandText, command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value)).ToArray());
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
