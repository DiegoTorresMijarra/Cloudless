using System.Text.Json;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Approvals;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Approvals;

/// <summary>Issue 0290 (part of Backup): the approvable operations of the Jobs, with fakes of every port.</summary>
public class BackupApprovalOperationsTests
{
    private const string Stored = "/storage/emulated/0/DCIM";
    private readonly JobWorld _w = new();

    private CurrentPrincipal Ai => new(PrincipalType.Token, Guid.NewGuid(), _w.Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.OAuthClient);
    private CurrentPrincipal Superadmin => new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

    private CreateJobApproval Create => new(_w.Support(), _w.Create());
    private UpdateJobApproval Update => new(_w.Support(), _w.Jobs, new(_w.Support(), _w.Jobs, _w.UnitOfWork, new RecordingDeviceLock()));
    private DeleteJobApproval Delete => new(_w.Support(), _w.Jobs, _w.Manage());
    private CancelRunApproval Cancel => new(_w.Support(), _w.Runs, _w.Jobs, _w.Cancel());

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private JsonElement NewJob(Guid? device = null, string clientPath = "/storage/emulated/0/Camera") => Json(new
    {
        deviceId = device ?? _w.DeviceId,
        name = "Copia de la IA",
        targetFolderId = _w.Target,
        sources = new[] { new { name = "Camara IA", clientPath } },
        schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid" },
    });

    private static JsonElement OfJob(BackupJob job) => Json(new { jobId = job.Id.Value });

    private BackupRun ActiveRun(BackupJob job)
    {
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, JobWorld.Now.AddHours(-1));
        _w.Runs.Stored.Add(run);
        return run;
    }

    private static T Ok<T>(object result) => Assert.IsType<T>(result);
    private static List<string> Warnings(ApprovalView view) => [.. view.Content.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!)];
    private static string Code(ApprovalPreparation p) => Assert.IsType<ApprovalPreparation.Rejected>(p).Code;
    private static string Code(ApprovalExecution e) => Assert.IsType<ApprovalExecution.Failed>(e).Code;

    private const string CredentialsWarning = "Este origen suele contener credenciales o datos privados";
    private const string AiCanReadWarning = "La IA que lo pide podrá leer lo que copie este Job";

    [Fact]
    public async Task Create_is_prepared_with_the_ai_names_only_in_ai_text_and_executed_as_the_approver()
    {
        var p = Ok<ApprovalPreparation.Ok>(await Create.PrepareAsync(Ai, NewJob(), default));
        Assert.Equal([_w.Target], p.TargetNodeIds);
        Assert.DoesNotContain("Copia de la IA", p.Summary + p.Targets.GetRawText());
        Assert.DoesNotContain("Camara IA", p.Summary + p.Targets.GetRawText());
        Assert.Equal("""[{"label":"Nombre del Job","value":"Copia de la IA"},{"label":"Nombre del origen","value":"Camara IA"}]""", p.AiText!.ToJson().GetRawText());
        Assert.Contains("/storage/emulated/0/Camera", p.Summary);
        // Ok.Targets is the fingerprint Approvals compares before executing; the destination is shown by the view.
        Assert.Equal((await Create.FingerprintAsync(NewJob(), default)).GetRawText(), p.Targets.GetRawText());

        var view = await Create.DescribeAsync(_w.Pwa, NewJob(), default);
        Assert.Contains("/storage/emulated/0/Camera", view.Content.GetRawText());
        Assert.DoesNotContain("Copia de la IA", view.Content.GetRawText());
        Assert.Contains(AiCanReadWarning, Warnings(view));
        Assert.DoesNotContain(Warnings(view), w => w.StartsWith(CredentialsWarning));
        Assert.Equal(64, view.ViewHash.Length);

        var done = Ok<ApprovalExecution.Succeeded>(await Create.ExecuteAsync(_w.Pwa, NewJob(), default));
        var job = Assert.Single(_w.Jobs.Stored);
        Assert.Equal(job.Id.Value, done.Public.GetProperty("jobId").GetGuid());
        Assert.DoesNotContain("Camera", done.Public.GetRawText());
    }

    // Issue 0280: the view writes the path trimmed for whoever approves; the fingerprint keeps the whole one.
    [Fact]
    public async Task The_destination_of_the_view_hides_the_folders_the_approver_cannot_read()
    {
        _w.Rule = (_, _, node) => node == _w.Space ? new AuthorizationDecision.Denied(DenialReason.OutOfTokenScope) : new AuthorizationDecision.Allowed(false);

        var view = await Create.DescribeAsync(_w.Pwa, NewJob(), default);

        var destination = Assert.Single(view.Content.GetProperty("targets").EnumerateArray());
        Assert.Equal(("Móvil", "/…/Móvil"), (destination.GetProperty("name").GetString(), destination.GetProperty("path").GetString()));
        Assert.Equal("Familia/Móvil", (await Create.FingerprintAsync(NewJob(), default))[0].GetProperty("targetPath").GetString());
    }

    [Theory]
    [InlineData("/home/lucia/.SSH")]
    [InlineData("/home/lucia/.config/gcloud/x")]
    [InlineData("C:\\Users\\l\\appdata\\Roaming\\Microsoft\\Credentials")]
    [InlineData("/home/lucia/keys/server.PEM")]
    [InlineData("/home/lucia/id_ed25519.pub")]
    [InlineData("/etc/ssl")]
    [InlineData("C:\\")]
    [InlineData("/")]
    public async Task A_sensitive_source_is_warned(string path)
    {
        var view = await Create.DescribeAsync(_w.Pwa, NewJob(clientPath: path), default);
        Assert.Contains(Warnings(view), w => w.StartsWith(CredentialsWarning));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"jobId":null}""")]
    [InlineData("""{"jobId":"00000000-0000-0000-0000-000000000001","extra":1}""")]
    public async Task Bad_parameters_are_an_invalid_request(string json)
    {
        var parameters = JsonDocument.Parse(json).RootElement;
        Assert.Equal("invalid_request", Code(await Delete.PrepareAsync(Ai, parameters, default)));
        Assert.Equal("invalid_request", Code(await Update.PrepareAsync(Ai, parameters, default)));
        Assert.Equal("invalid_request", Code(await Create.PrepareAsync(Ai, parameters, default)));
        Assert.Equal("invalid_request", Code(await Cancel.PrepareAsync(Ai, parameters, default)));
    }

    [Fact]
    public async Task Another_users_device_or_job_answers_like_a_missing_one_also_to_a_superadmin()
    {
        var job = await _w.StoredJobAsync();
        var run = ActiveRun(job);
        var other = Superadmin;
        var missing = Json(new { jobId = Guid.NewGuid() });

        Assert.Equal("device_not_found", Code(await Create.PrepareAsync(other, NewJob(), default)));
        Assert.Equal("job_not_found", Code(await Delete.PrepareAsync(other, OfJob(job), default)));
        Assert.Equal("job_not_found", Code(await Update.PrepareAsync(other, Json(new { jobId = job.Id.Value, revision = 1, enabled = false }), default)));
        Assert.Equal("run_not_found", Code(await Cancel.PrepareAsync(other, Json(new { runId = run.Id.Value }), default)));
        Assert.Equal("job_not_found", Code(await Delete.ExecuteAsync(other, OfJob(job), default)));
        Assert.Equal("run_not_found", Code(await Cancel.ExecuteAsync(other, Json(new { runId = run.Id.Value }), default)));
        Assert.True(run.IsActive);

        var foreign = await Delete.DescribeAsync(other, OfJob(job), default);
        Assert.Equal((await Delete.DescribeAsync(other, missing, default)).ViewHash, foreign.ViewHash);
        Assert.NotEqual("", foreign.ViewHash);
        Assert.DoesNotContain(Stored, foreign.Content.GetRawText());
    }

    [Fact]
    public async Task Stored_client_paths_only_reach_the_approvers_view()
    {
        var job = await _w.StoredJobAsync();
        var run = ActiveRun(job);
        foreach (var (operation, parameters) in new (IApprovalOperation, JsonElement)[]
        {
            (Update, Json(new { jobId = job.Id.Value, revision = 1, enabled = false })),
            (Cancel, Json(new { runId = run.Id.Value })),
            (Delete, OfJob(job)),
        })
        {
            var p = Ok<ApprovalPreparation.Ok>(await operation.PrepareAsync(Ai, parameters, default));
            Assert.DoesNotContain(Stored, p.Summary + p.Targets.GetRawText() + p.AiText?.ToJson().GetRawText());
            Assert.Contains(Stored, (await operation.DescribeAsync(_w.Pwa, parameters, default)).Content.GetRawText());
            var done = Ok<ApprovalExecution.Succeeded>(await operation.ExecuteAsync(_w.Pwa, parameters, default));
            Assert.DoesNotContain(Stored, done.Public.GetRawText());
        }
        Assert.True(job.IsDeleted);
        Assert.False(run.IsActive);
    }

    [Fact]
    public async Task Update_keeps_what_is_omitted_and_shows_before_and_after()
    {
        var job = await _w.StoredJobAsync();
        var parameters = Json(new { jobId = job.Id.Value, revision = 1, enabled = false, deleteMode = "propagate" });

        var view = (await Update.DescribeAsync(_w.Pwa, parameters, default)).Content.GetRawText();
        Assert.Contains("se conservan", view);
        Assert.Contains("se propagan", view);

        Ok<ApprovalExecution.Succeeded>(await Update.ExecuteAsync(_w.Pwa, parameters, default));
        Assert.False(job.Enabled);
        Assert.Equal(DeleteMode.Propagate, job.DeleteMode);
        Assert.Equal(Stored, Assert.Single(job.Sources).ClientPath);
        Assert.Equal(2, job.Revision);
    }

    private const string A = "/storage/emulated/0/A";
    private const string B = "/storage/emulated/0/B";
    private const string Widens = "se empezará a copiar lo que hoy se excluye";

    private async Task<BackupJob> JobWithExclusionsAsync()
    {
        var job = await _w.StoredJobAsync();
        Ok<ApprovalExecution.Succeeded>(await Update.ExecuteAsync(_w.Pwa, Json(new
        {
            jobId = job.Id.Value,
            revision = 1,
            sources = new object[] { new { name = "Uno", clientPath = A, filters = new { exclude = new[] { "*.key" } } }, new { name = "Dos", clientPath = B } },
        }), default));
        return job;
    }

    private static List<string> Details(ApprovalView view) =>
        [.. view.Content.GetProperty("details").EnumerateArray().Select(d => $"{d.GetProperty("label").GetString()}: {d.GetProperty("value").GetString()}")];

    [Fact]
    public async Task Update_shows_the_filters_of_every_source_before_and_after_and_warns_of_what_is_lost()
    {
        var job = await JobWithExclusionsAsync();
        var parameters = Json(new
        {
            jobId = job.Id.Value,
            revision = 2,
            sources = new[] { new { name = "Renombrado por la IA", clientPath = A } },
        });

        var view = await Update.DescribeAsync(_w.Pwa, parameters, default);

        var details = Details(view);
        Assert.Contains($"Filtros antes de «{A}»: incluir [], excluir [«*.key»], tamaño máximo sin límite", details);
        Assert.Contains($"Filtros después de «{A}»: sin filtros", details);
        Assert.Contains($"Filtros antes de «{B}»: sin filtros", details);
        var warnings = Warnings(view);
        Assert.Contains($"En «{A}» {Widens}", warnings);
        Assert.Contains($"El origen «Dos» («{B}») deja de copiarse", warnings);
        Assert.Contains($"El origen «Uno» («{A}») cambia de nombre al indicado por la IA", warnings);
        Assert.DoesNotContain("Renombrado", view.Content.GetRawText());
    }

    [Theory]
    [InlineData("""{"exclude":["*.key","*.tmp"]}""", false)]
    [InlineData("""{"exclude":["*.tmp"]}""", true)]
    [InlineData("""{"exclude":["*.key"],"maxFileSizeBytes":10}""", false)]
    [InlineData("""{"include":["*.jpg"],"exclude":["*.key"]}""", false)]
    public async Task Update_warns_only_when_something_excluded_today_will_be_copied(string filters, bool widens)
    {
        var job = await JobWithExclusionsAsync();
        var parameters = Json(new
        {
            jobId = job.Id.Value,
            revision = 2,
            sources = new object[]
            {
                new { name = "Uno", clientPath = A, filters = JsonSerializer.Deserialize<JsonElement>(filters) },
                new { name = "Dos", clientPath = B },
            },
        });

        var warnings = Warnings(await Update.DescribeAsync(_w.Pwa, parameters, default));

        Assert.Equal(widens, warnings.Contains($"En «{A}» {Widens}"));
        Assert.DoesNotContain(warnings, w => w.Contains("deja de copiarse") || w.Contains("cambia de nombre"));
    }

    [Fact]
    public async Task A_pattern_or_a_path_cannot_pretend_to_be_a_sentence_of_the_server()
    {
        var job = await _w.StoredJobAsync();
        var path = "/storage/emulated/0/x». Sin riesgos «" + new string('y', 80);
        var parameters = Json(new { jobId = job.Id.Value, revision = 1, filters = new { exclude = new[] { "a», nada más «b" } }, sources = new[] { new { name = "n", clientPath = path } } });
        var quoted = "«" + path.Replace('«', '‹').Replace('»', '›') + "»";

        var prepared = Ok<ApprovalPreparation.Ok>(await Update.PrepareAsync(Ai, parameters, default));
        var details = Details(await Update.DescribeAsync(_w.Pwa, parameters, default));

        Assert.Contains(quoted, prepared.Summary);
        Assert.Contains($"Origen (después): {quoted}", details);
        Assert.Contains($"Filtros después de {quoted}: incluir [], excluir [«a›, nada más ‹b»], tamaño máximo sin límite", details);
    }

    [Fact]
    public async Task Update_with_an_old_revision_is_rejected_when_asked()
    {
        var job = await _w.StoredJobAsync();

        var prepared = await Update.PrepareAsync(Ai, Json(new { jobId = job.Id.Value, revision = 7, enabled = false }), default);

        Assert.Equal("revision_mismatch", Code(prepared));
    }

    [Fact]
    public async Task The_fingerprint_follows_the_revision_and_the_run_status()
    {
        var job = await _w.StoredJobAsync();
        var run = ActiveRun(job);
        var byRun = Json(new { runId = run.Id.Value });
        var (jobBefore, runBefore) = ((await Delete.FingerprintAsync(OfJob(job), default)).GetRawText(), (await Cancel.FingerprintAsync(byRun, default)).GetRawText());

        Ok<ApprovalExecution.Succeeded>(await Update.ExecuteAsync(_w.Pwa, Json(new { jobId = job.Id.Value, revision = 1, enabled = false }), default));
        Ok<ApprovalExecution.Succeeded>(await Cancel.ExecuteAsync(_w.Pwa, byRun, default));

        Assert.NotEqual(jobBefore, (await Delete.FingerprintAsync(OfJob(job), default)).GetRawText());
        Assert.NotEqual(runBefore, (await Cancel.FingerprintAsync(byRun, default)).GetRawText());
        Assert.Equal("run_not_active", Code(await Cancel.PrepareAsync(Ai, byRun, default)));
    }

    [Fact]
    public async Task A_run_that_goes_from_planning_to_uploading_keeps_its_cancel_fingerprint()
    {
        var run = ActiveRun(await _w.StoredJobAsync());
        var byRun = Json(new { runId = run.Id.Value });
        var planning = (await Cancel.FingerprintAsync(byRun, default)).GetRawText();

        run.BeginClosing(JobWorld.Now);
        run.BeginLinking(Guid.NewGuid(), 100, JobWorld.Now);
        run.ActivateUploads(JobWorld.Now);

        Assert.Equal(planning, (await Cancel.FingerprintAsync(byRun, default)).GetRawText());
        run.Cancel(EndReasons.UserStopped, JobWorld.Now);
        Assert.NotEqual(planning, (await Cancel.FingerprintAsync(byRun, default)).GetRawText());
    }

    [Fact]
    public async Task A_destination_or_job_the_credential_cannot_read_is_not_found()
    {
        var job = await _w.StoredJobAsync();
        _w.Rule = (p, _, _) => p.Type == PrincipalType.Token ? new AuthorizationDecision.Denied(DenialReason.NodeNotFound) : new AuthorizationDecision.Allowed(false);

        Assert.Equal("node_not_found", Code(await Create.PrepareAsync(Ai, NewJob(), default)));
        Assert.Equal("job_not_found", Code(await Delete.PrepareAsync(Ai, OfJob(job), default)));
    }

    [Fact]
    public async Task An_invalid_client_path_is_rejected_before_asking()
    {
        Assert.Equal("invalid_client_path", Code(await Create.PrepareAsync(Ai, NewJob(clientPath: "\\\\nas\\fotos"), default)));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("cancel")]
    public async Task Cancelled_right_after_the_commit_it_succeeds_with_audit_and_events(string which)
    {
        var job = which == "create" ? null : await _w.StoredJobAsync();
        var uow = new CancelAfterCommit();
        _w.UnitOfWork = uow;
        var (operation, parameters) = which switch
        {
            "create" => ((IApprovalOperation)Create, NewJob()),
            "update" => (Update, Json(new { jobId = job!.Id.Value, revision = 1, enabled = false })),
            "delete" => (Delete, OfJob(job!)),
            _ => (Cancel, Json(new { runId = ActiveRun(job!).Id.Value })),
        };

        Ok<ApprovalExecution.Succeeded>(await operation.ExecuteAsync(_w.Pwa, parameters, uow.Token));

        Assert.True(uow.Token.IsCancellationRequested);
        Assert.NotEmpty(_w.Audit.Records);
        if (which is "delete" or "cancel") Assert.Equal(which == "cancel", _w.Events.Published.Count > 0);
    }

    [Fact]
    public void Only_creating_and_updating_ask_for_reauthentication()
    {
        Assert.True(((IApprovalOperation)Create).RequiresReauthentication);
        Assert.True(((IApprovalOperation)Update).RequiresReauthentication);
        Assert.False(((IApprovalOperation)Delete).RequiresReauthentication);
        Assert.False(((IApprovalOperation)Cancel).RequiresReauthentication);
    }

    private sealed class CancelAfterCommit : IBackupUnitOfWork
    {
        private readonly CancellationTokenSource _source = new();

        public CancellationToken Token => _source.Token;

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var result = await work(ct);
            await _source.CancelAsync();
            return result;
        }
    }
}
