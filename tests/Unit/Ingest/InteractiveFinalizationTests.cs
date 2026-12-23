using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Ingest;

/// <summary>Finalization of an interactive upload (ingest.md 12.5, issue 0147).</summary>
public partial class UploadFinalizerTests
{
    private static World Interactive(InteractiveNamePolicy policy = InteractiveNamePolicy.AddVersion, bool clientHash = true, string? declaredHash = null) =>
        new(interactive: policy, clientHash: clientHash, declaredHash: declaredHash);

    [Theory]
    [InlineData(InteractiveNamePolicy.AddVersion, NamePolicy.AddVersion)]
    [InlineData(InteractiveNamePolicy.FailIfExists, NamePolicy.FailIfExists)]
    [InlineData(InteractiveNamePolicy.CreateWithSuffix, NamePolicy.CreateWithSuffix)]
    public async Task An_interactive_upload_commits_as_the_Pwa_user_and_makes_the_Version_current(InteractiveNamePolicy policy, NamePolicy expected)
    {
        var w = Interactive(policy);
        w.DeviceStatus = null; // there is no Device to check

        var outcome = await w.RunAsync();

        Assert.Null(outcome.Failure);
        var (principal, request) = Assert.Single(w.Commits);
        var user = w.Upload.UserId.Value;
        Assert.Equal((PrincipalType.User, user, user, SessionKind.Pwa), (principal.Type, principal.PrincipalId, principal.UserId, principal.SessionKind!.Value));
        Assert.Equal(new CommitVersionRequest(w.FolderId, "c.jpg", w.Hash, w.Payload.Length, T0, null, null, 0, expected, true, w.Upload.Id.Value), request);
        var folder = Assert.Single(w.Folders);
        Assert.Equal((w.Upload.BaseNodeId.Value, "DCIM/2026", PrincipalType.User), (folder.Base, folder.Path, folder.Principal.Type));
        Assert.Equal((UploadState.Committed, "c.jpg", true), (w.Upload.State, w.Upload.FinalName, w.Upload.IsCurrent!.Value));
        var committed = Assert.IsType<UploadCommitted>(Assert.Single(w.Published.Published));
        Assert.Equal((IngestUploadKind.Interactive, "g1", "created"), (committed.Kind, committed.GrantKey, committed.Result));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_recalculated_hash_is_kept_with_and_without_a_client_hash(bool clientHash)
    {
        var w = Interactive(clientHash: clientHash);

        var outcome = await w.RunAsync();

        Assert.Null(outcome.Failure);
        Assert.Equal(w.Hash, Assert.Single(w.Commits).Request.Sha256);
        Assert.Equal(w.Hash, w.Upload.ComputedSha256);
        Assert.Equal(clientHash ? w.Hash : null, w.Upload.Sha256);
    }

    [Fact]
    public async Task The_final_name_given_by_Storage_is_kept()
    {
        var w = Interactive(InteractiveNamePolicy.CreateWithSuffix);
        w.Commit = () => new CommitVersionResult.Created(Guid.NewGuid(), Guid.NewGuid(), true, "c (1).jpg");

        await w.RunAsync();

        Assert.Equal("c (1).jpg", w.Upload.FinalName);
    }

    [Theory]
    [InlineData("unchanged", "Committed", null, true)]
    [InlineData("superseded", "Committed", null, false)]
    [InlineData("name_conflict", "Failed", "name_conflict", null)]
    [InlineData("quota", "Failed", "quota_exceeded", null)]
    [InlineData("trash", "Failed", "node_in_trash", null)]
    [InlineData("denied", "Failed", "denied", null)]
    [InlineData("invalid", "Failed", "invalid_name", null)]
    [InlineData("unavailable", "PendingRetry", "blob_unavailable", null)]
    [InlineData("busy", "PendingRetry", "storage_busy", null)]
    public async Task Every_commit_result_of_an_interactive_upload(string result, string state, string? code, bool? isCurrent)
    {
        var w = Interactive();
        w.Commit = () => result switch
        {
            "unchanged" => new CommitVersionResult.Unchanged(),
            "superseded" => new CommitVersionResult.Superseded(),
            "name_conflict" => new CommitVersionResult.NameConflict("folder"),
            "quota" => new CommitVersionResult.QuotaExceeded("user"),
            "trash" => new CommitVersionResult.NodeInTrash(),
            "denied" => new CommitVersionResult.Denied(),
            "invalid" => new CommitVersionResult.Invalid("invalid_name"),
            "unavailable" => new CommitVersionResult.BlobUnavailable(),
            _ => new CommitVersionResult.Busy(),
        };

        await w.RunAsync();

        Assert.Equal((state, code, isCurrent), (w.Upload.State.ToString(), w.Upload.FailureCode, w.Upload.IsCurrent));
        Assert.True(Assert.Single(w.Commits).Request.MakeCurrent);
    }

    [Fact]
    public async Task A_client_hash_that_differs_is_a_hash_mismatch_without_a_Version()
    {
        var w = Interactive(declaredHash: new string('a', 64));

        var outcome = await w.RunAsync();

        AssertFailure(outcome, "hash_mismatch", 460);
        Assert.Equal(UploadState.HashMismatch, w.Upload.State);
        Assert.False(w.StagingExists);
        Assert.Empty(w.Commits);
        Assert.Equal(IngestUploadKind.Interactive, Assert.IsType<UploadFailed>(Assert.Single(w.Published.Published)).Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_interactive_upload_belongs_only_to_the_Pwa_session_of_its_user(bool otherUser)
    {
        var w = Interactive();
        var caller = otherUser ? new TusCaller(null, Guid.NewGuid(), null) : new TusCaller(Guid.NewGuid(), w.Upload.UserId.Value, null);

        var outcome = await w.Finalizer().FinalizeAsync(w.Upload.Id.Value, caller, CancellationToken.None);

        AssertFailure(outcome, "upload_not_found", 404);
        Assert.Empty(w.Commits);
    }
}
