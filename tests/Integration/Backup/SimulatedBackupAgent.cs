using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0131: a Device agent simulated over HTTP, following protocolo-backup.md section 4 end to end: tree walk, in-memory local index with the
/// size+mtime prefilter, SHA-256, manifest batches, close with retries on 202, tus uploads (4 in parallel), replan after 460 and complete.
/// </summary>
internal sealed class SimulatedBackupAgent(OidcTestHost host, string deviceToken, Guid jobId, string source, string root, bool propagateDeletions)
{
    public sealed record IndexEntry(long Size, string Mtime, string Sha256);

    /// <summary>What a pass left behind.</summary>
    public sealed class Outcome
    {
        public Guid RunId { get; set; }
        public bool Resumed { get; set; }
        public int Sent { get; set; }
        public int SentDeletions { get; set; }
        public int Prefiltered { get; set; }
        public int Unchanged { get; set; }
        public int Linked { get; set; }
        public int Uploaded { get; set; }
        public int Replans { get; set; }
        public int CloseAttempts { get; set; }
        public int Skipped { get; set; }
        public long BytesSent { get; set; }
        public HttpStatusCode? CloseStatus { get; set; }
        public JsonElement? CloseBody { get; set; }
        public bool Interrupted { get; set; }
        public RunReport? Report { get; set; }
    }

    private readonly Dictionary<string, string> planned = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private readonly Dictionary<string, IndexEntry> index = new(StringComparer.Ordinal);
    private readonly HttpClient http = CreateHttp(host, deviceToken);

    /// <summary>The in-memory local index (path relative to the source, with <c>/</c>).</summary>
    public IReadOnlyDictionary<string, IndexEntry> Index => index;

    /// <summary>Called right before the bytes of a file are sent (a writer that touches the file while the agent uploads it).</summary>
    public Action<string>? BeforeUpload { get; set; }

    /// <summary>When set, the pass stops after this many bytes of the first upload (a cut connection) and the Run is left open.</summary>
    public long? CutAfterBytes { get; set; }

    public long MaxPatchBytes { get; set; } = 64L * 1024 * 1024;

    private static HttpClient CreateHttp(OidcTestHost host, string token)
    {
        var client = host.SecureClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        client.DefaultRequestHeaders.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        client.Timeout = TimeSpan.FromMinutes(10);
        return client;
    }

    private static string Mtime(DateTime utc) => new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    private static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    public static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object? body)
    {
        using var response = await http.PostAsJsonAsync(path, body ?? new { }, ProtocolJson.Options);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>One whole pass of the protocol: open (or resume) the Run, plan, upload and complete.</summary>
    public async Task<Outcome> RunOnceAsync()
    {
        var outcome = new Outcome();
        var open = await PostAsync("/api/backup/runs", new { jobId, trigger = "manual" });
        if (open.Status is not (HttpStatusCode.Created or HttpStatusCode.OK))
            throw new InvalidOperationException($"open run answered {(int)open.Status}: {open.Body}");
        outcome.RunId = open.Body.GetProperty("id").GetGuid();
        outcome.Resumed = open.Body.TryGetProperty("resumed", out var resumed) && resumed.GetBoolean();
        var state = open.Body.GetProperty("state").GetString();

        var committed = new Dictionary<string, IndexEntry>();
        if (state == "planning")
        {
            var plan = await PlanAsync(outcome, committed);
            if (plan is null) return outcome;
        }

        if (!await UploadAllAsync(outcome, committed)) { outcome.Interrupted = true; return outcome; }

        lock (gate) foreach (var (path, entry) in committed) index[path] = entry;
        var complete = await PostAsync($"/api/backup/runs/{outcome.RunId}/complete", new { clientIssues = Array.Empty<object>() });
        if (complete.Status != HttpStatusCode.OK) throw new InvalidOperationException($"complete answered {(int)complete.Status}: {complete.Body}");
        outcome.Report = complete.Body.Deserialize<RunReport>(ProtocolJson.Options);
        return outcome;
    }

    private async Task<bool?> PlanAsync(Outcome outcome, Dictionary<string, IndexEntry> committed)
    {
        // Walk the tree, prefilter by size + mtime, hash what is left.
        var files = new List<ManifestFileEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Rel(root, file);
            seen.Add(rel);
            var info = new FileInfo(file);
            var mtime = Mtime(info.LastWriteTimeUtc);
            if (index.TryGetValue(rel, out var known) && known.Size == info.Length && known.Mtime == mtime) { outcome.Prefiltered++; continue; }
            files.Add(new ManifestFileEntry(source, rel, info.Length, mtime, "sha256:" + HashOf(file)));
            planned[rel] = mtime;
        }
        var deletions = propagateDeletions
            ? index.Keys.Where(k => !seen.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).Select(k => new ManifestDeletionEntry(source, k)).ToList()
            : [];

        var batches = 0;
        var entryResults = new List<(ManifestFileEntry Entry, FileEntryResult Result)>();
        var deletionResults = new List<(ManifestDeletionEntry Entry, DeletionEntryResult Result)>();
        for (int i = 0, d = 0; i < files.Count || d < deletions.Count;)
        {
            var batchFiles = files.Skip(i).Take(1000).ToList();
            var batchDeletions = deletions.Skip(d).Take(1000 - batchFiles.Count).ToList();
            i += batchFiles.Count;
            d += batchDeletions.Count;
            var response = await PostAsync($"/api/backup/runs/{outcome.RunId}/manifest", new ManifestBatchRequest(Guid.NewGuid(), batchFiles, batchDeletions));
            if (response.Status != HttpStatusCode.OK) throw new InvalidOperationException($"manifest answered {(int)response.Status}: {response.Body}");
            batches++;
            var parsed = response.Body.Deserialize<ManifestBatchResponse>(ProtocolJson.Options)!;
            foreach (var r in parsed.Entries) entryResults.Add((batchFiles[r.Index], r));
            foreach (var r in parsed.Deletions) deletionResults.Add((batchDeletions[r.Index], r));
        }
        outcome.Sent = files.Count;
        outcome.SentDeletions = deletions.Count;

        // Close the plan; 202 means "linking in progress, ask again".
        HttpStatusCode status;
        JsonElement body;
        do
        {
            (status, body) = await PostAsync($"/api/backup/runs/{outcome.RunId}/plan/close", new ClosePlanRequest(batches, files.Count, deletions.Count));
            outcome.CloseAttempts++;
        } while (status == HttpStatusCode.Accepted && outcome.CloseAttempts < 200);
        outcome.CloseStatus = status;
        outcome.CloseBody = body;
        if (status != HttpStatusCode.OK) { outcome.Interrupted = false; return null; }

        foreach (var (entry, result) in entryResults)
        {
            switch (result.Result)
            {
                case FileEntryResults.Unchanged: outcome.Unchanged++; Commit(committed, entry); break;
                case FileEntryResults.Link: outcome.Linked++; Commit(committed, entry); break;
            }
        }
        foreach (var (entry, result) in deletionResults)
            if (result.Result == DeletionEntryResults.Accepted) lock (gate) index.Remove(entry.Path);
        return true;
    }

    private static void Commit(Dictionary<string, IndexEntry> committed, ManifestFileEntry entry) =>
        committed[entry.Path] = new IndexEntry(entry.Size, entry.Mtime, entry.Sha256["sha256:".Length..]);

    private async Task<bool> UploadAllAsync(Outcome outcome, Dictionary<string, IndexEntry> committed)
    {
        var listing = new Dictionary<Guid, PendingUploadDto>();
        string? cursor = null;
        do
        {
            var url = $"/api/backup/runs/{outcome.RunId}/uploads?limit=1000" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var page = (await http.GetFromJsonAsync<PendingUploadsResponse>(url, ProtocolJson.Options))!;
            foreach (var p in page.Items) listing[p.EntryId] = p;
            cursor = page.NextCursor;
        } while (cursor is not null);

        if (listing.Count == 0) return true;
        var cut = false;
        using var slots = new SemaphoreSlim(4);
        var tasks = listing.Values.Select(async item =>
        {
            await slots.WaitAsync();
            try
            {
                if (Volatile.Read(ref cut)) return;
                if (await UploadOneAsync(outcome, item, committed) == false) Volatile.Write(ref cut, true);
            }
            finally { slots.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
        return !cut;
    }

    /// <summary>Uploads one file; false when the pass was cut on purpose.</summary>
    private async Task<bool> UploadOneAsync(Outcome outcome, PendingUploadDto item, Dictionary<string, IndexEntry> committed)
    {
        var uploadId = item.UploadId;
        var size = item.Size;
        var hash = item.Sha256["sha256:".Length..];
        var mtime = planned.TryGetValue(item.Path, out var p) ? p : Mtime(new FileInfo(Path.Combine(root, item.Path)).LastWriteTimeUtc);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var path = Path.Combine(root, item.Path);
            BeforeUpload?.Invoke(item.Path);
            var client = new TusTestClient(http);
            var metadata = new Dictionary<string, string>
            {
                [TusMetadataKeys.UploadId] = uploadId, [TusMetadataKeys.RunId] = outcome.RunId.ToString(), [TusMetadataKeys.NodePath] = $"{source}/{item.Path}",
                [TusMetadataKeys.Sha256] = "sha256:" + hash, [TusMetadataKeys.Size] = size.ToString(), [TusMetadataKeys.Mtime] = mtime,
            };
            using var created = await client.CreateAsync("/uploads", size, metadata);
            if (created.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.Conflict))
                throw new InvalidOperationException($"tus create answered {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync()}");
            if (size == 0 && created.StatusCode == HttpStatusCode.Created)
            {
                // An empty file is complete as soon as the resource exists (protocolo-backup.md 4.5: Upload-Length 0).
                lock (gate) { outcome.Uploaded++; committed[item.Path] = new IndexEntry(0, mtime, hash); }
                return true;
            }
            var location = new Uri(http.BaseAddress!, created.Headers.Location!);
            var offset = await client.OffsetAsync(location) ?? throw new InvalidOperationException("HEAD did not answer 200.");

            HttpResponseMessage? last = null;
            var cutAt = CutAfterBytes;
            while (offset < size)
            {
                var count = Math.Min(MaxPatchBytes, size - offset);
                if (cutAt is { } limit && offset >= limit) return false;
                if (cutAt is { } l2) count = Math.Min(count, l2 - offset);
                await using var stream = File.OpenRead(path);
                stream.Seek(offset, SeekOrigin.Begin);
                last?.Dispose();
                last = await client.PatchAsync(location, offset, new TusLimitedStream(stream, count), count);
                if (last.StatusCode != HttpStatusCode.NoContent) break;
                outcome.BytesSent += count;
                offset = long.Parse(last.Headers.GetValues("Upload-Offset").Single());
                if (cutAt is { } c && offset >= c && offset < size) { last.Dispose(); return false; }
            }
            using (last)
            {
                if (last!.StatusCode == HttpStatusCode.NoContent)
                {
                    lock (gate) outcome.Uploaded++;
                    lock (gate) committed[item.Path] = new IndexEntry(size, mtime, hash);
                    return true;
                }
                if ((int)last.StatusCode != 460) throw new InvalidOperationException($"PATCH answered {(int)last.StatusCode}: {await last.Content.ReadAsStringAsync()}");
            }

            // 460: the file is not what the plan said. Re-read it and ask for a replan.
            var info = new FileInfo(path);
            size = info.Length;
            mtime = Mtime(info.LastWriteTimeUtc);
            hash = HashOf(path);
            lock (gate) outcome.Replans++;
            var replan = await PostAsync($"/api/backup/runs/{outcome.RunId}/replans", new ReplanRequest(item.EntryId, size, mtime, "sha256:" + hash));
            if (replan.Status != HttpStatusCode.OK) throw new InvalidOperationException($"replan answered {(int)replan.Status}: {replan.Body}");
            var result = replan.Body.GetProperty("result").GetString();
            if (result == "upload") { uploadId = replan.Body.GetProperty("uploadId").GetString()!; continue; }
            if (result == "skipped") { lock (gate) outcome.Skipped++; return true; }
            lock (gate) committed[item.Path] = new IndexEntry(size, mtime, hash);
            return true;
        }
        throw new InvalidOperationException("too many replans");
    }
}
