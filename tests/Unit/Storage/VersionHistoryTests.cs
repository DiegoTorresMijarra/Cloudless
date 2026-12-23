using CsCheck;
using DeviceCloud.Storage.Domain;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

public class VersionHistoryTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly NodeId File = NodeId.New();
    private static readonly PrincipalRef Pablo = PrincipalRef.ForUser(new UserId(Guid.NewGuid()));
    private static readonly PrincipalRef Lucia = PrincipalRef.ForUser(new UserId(Guid.NewGuid()));
    private static readonly DeviceId Pc = new(Guid.NewGuid());
    private static readonly DeviceId Mobile = new(Guid.NewGuid());

    internal static BlobHash Hash(int n) => new(n.ToString("x").PadLeft(64, '0'));

    internal static FileVersion Version(int blob, DateTimeOffset sourceMTime, DateTimeOffset? uploadedAt = null, DeviceId? device = null,
        PrincipalRef? by = null, long size = 10, bool current = false, DateTimeOffset? supersededAt = null) =>
        new(FileVersionId.New(), File, Hash(blob), size, sourceMTime, uploadedAt ?? sourceMTime.AddMinutes(1), by ?? Pablo, device,
            current, supersededAt);

    private static List<FileVersion> Apply(List<FileVersion> history, VersionAdmission result)
    {
        var next = history.Where(v => v.Id != result.Replaced?.Id && result.Demoted.All(d => d.Id != v.Id)).ToList();
        next.AddRange(result.Demoted);
        if (result.Stored is not null) next.Add(result.Stored);
        return next;
    }

    private static List<FileVersion> Admit(List<FileVersion> history, FileVersion incoming, bool enabled = true, DateTimeOffset? now = null) =>
        Apply(history, VersionHistory.Admit(history, incoming, enabled, now ?? Day.AddDays(10)));

    // Escenario: la Versión actual es la de mayor SourceMTime aunque llegue antes
    [Fact]
    public void A_late_older_Version_from_another_device_does_not_displace_the_current_one()
    {
        var pc = Version(1, Day.AddHours(10), device: Pc);
        var history = Admit([], pc);
        var mobile = Version(2, Day.AddHours(9), uploadedAt: Day.AddHours(12), device: Mobile);

        var result = VersionHistory.Admit(history, mobile, true, Day.AddHours(12));

        Assert.Equal(VersionOutcome.Created, result.Outcome);
        Assert.False(result.Stored!.IsCurrent);
        Assert.Equal(mobile.UploadedAt, result.Stored.SupersededAt);
        Assert.Empty(result.Demoted);
        Assert.Null(result.Replaced);
        var all = Apply(history, result);
        Assert.Equal(2, all.Count);
        Assert.Equal(pc.Id, all.Single(v => v.IsCurrent).Id);
    }

    [Fact]
    public void The_first_Version_is_current_and_a_newer_one_demotes_it_with_SupersededAt_now()
    {
        var first = Admit([], Version(1, Day.AddHours(10)));
        Assert.True(first.Single().IsCurrent);
        Assert.Null(first.Single().SupersededAt);

        var now = Day.AddHours(13);
        var result = VersionHistory.Admit(first, Version(2, Day.AddHours(11)), true, now);

        Assert.True(result.Stored!.IsCurrent);
        var demoted = Assert.Single(result.Demoted);
        Assert.Equal(first.Single().Id, demoted.Id);
        Assert.False(demoted.IsCurrent);
        Assert.Equal(now, demoted.SupersededAt);
    }

    // Escenario: empate de SourceMTime
    [Fact]
    public void On_a_SourceMTime_tie_the_greater_UploadedAt_is_current()
    {
        var older = Version(1, Day.AddHours(10), uploadedAt: Day.AddHours(11));
        var newer = Version(2, Day.AddHours(10), uploadedAt: Day.AddHours(12));

        var forward = Admit(Admit([], older), newer);
        var backward = Admit(Admit([], newer), older);

        Assert.Equal(newer.BlobHash, forward.Single(v => v.IsCurrent).BlobHash);
        Assert.Equal(newer.BlobHash, backward.Single(v => v.IsCurrent).BlobHash);
    }

    [Fact]
    public void On_a_full_tie_the_greater_Id_is_current()
    {
        var a = Version(1, Day.AddHours(10), uploadedAt: Day.AddHours(11));
        var b = a with { Id = FileVersionId.New(), BlobHash = Hash(2) };
        var expected = FileVersion.CompareByKey(a, b) > 0 ? a : b;

        Assert.Equal(expected.Id, Admit(Admit([], a), b).Single(v => v.IsCurrent).Id);
        Assert.Equal(expected.Id, Admit(Admit([], b), a).Single(v => v.IsCurrent).Id);
    }

    // Escenario: mismo contenido que la actual
    [Fact]
    public void The_same_Blob_as_the_current_Version_is_Unchanged_whatever_its_SourceMTime()
    {
        var history = Admit([], Version(7, Day.AddHours(10)));

        var result = VersionHistory.Admit(history, Version(7, Day.AddHours(15)), true, Day);

        Assert.Equal(VersionOutcome.Unchanged, result.Outcome);
        Assert.Null(result.Stored);
        Assert.Empty(result.Demoted);
        Assert.Null(result.Replaced);
    }

    // Escenario: reintento de la misma Versión no actual
    [Fact]
    public void A_retry_of_a_non_current_Version_is_Unchanged()
    {
        var history = Admit(Admit([], Version(1, Day.AddHours(10))), Version(2, Day.AddHours(9)));
        Assert.Equal(2, history.Count);

        var result = VersionHistory.Admit(history, Version(2, Day.AddHours(9), uploadedAt: Day.AddHours(20)), true, Day);

        Assert.Equal(VersionOutcome.Unchanged, result.Outcome);
        Assert.Null(result.Stored);
    }

    [Fact]
    public void An_old_Blob_with_a_different_SourceMTime_is_a_new_Version()
    {
        var history = Admit(Admit([], Version(1, Day.AddHours(10))), Version(2, Day.AddHours(9)));

        var result = VersionHistory.Admit(history, Version(2, Day.AddHours(8)), true, Day);

        Assert.Equal(VersionOutcome.Created, result.Outcome);
    }

    // Escenario: versionado desactivado
    [Fact]
    public void With_versioning_off_a_newer_Version_replaces_the_current_and_an_older_one_is_discarded()
    {
        var v10 = Admit([], Version(1, Day.AddHours(10)), enabled: false);
        var current = v10.Single();

        var up = VersionHistory.Admit(v10, Version(2, Day.AddHours(11)), false, Day.AddHours(12));

        Assert.Equal(VersionOutcome.Created, up.Outcome);
        Assert.Equal(current.Id, up.Replaced!.Id);
        Assert.True(up.Stored!.IsCurrent);
        Assert.Empty(up.Demoted);
        var after = Apply(v10, up);
        Assert.Single(after);

        var down = VersionHistory.Admit(after, Version(3, Day.AddHours(8)), false, Day.AddHours(13));

        Assert.Equal(VersionOutcome.Superseded, down.Outcome);
        Assert.Null(down.Stored);
        Assert.Null(down.Replaced);
        Assert.Empty(down.Demoted);
    }

    // Restauración
    [Fact]
    public void Restoring_creates_a_new_current_Version_with_the_same_Blob_and_SourceMTime_now()
    {
        var old = Version(1, Day.AddHours(8), size: 5);
        var history = Admit(Admit([], old), Version(2, Day.AddHours(10)));
        var now = Day.AddDays(2);
        var oldStored = history.Single(v => v.BlobHash == old.BlobHash);

        var result = VersionHistory.Restore(history, oldStored.Id, FileVersionId.New(), Lucia, Mobile, true, now);

        Assert.Equal(VersionOutcome.Created, result.Outcome);
        Assert.Equal(oldStored.BlobHash, result.Stored!.BlobHash);
        Assert.Equal(now, result.Stored.SourceMTime);
        Assert.Equal(oldStored.Id, result.Stored.RestoredFromVersionId);
        Assert.Equal(oldStored.Size, result.Stored.Size);
        Assert.True(result.Stored.IsCurrent);
        Assert.Equal(Lucia, result.Stored.UploadedBy);
    }

    [Fact]
    public void Restoring_the_current_Blob_fails_with_version_already_current_and_an_unknown_Version_with_version_not_found()
    {
        var history = Admit(Admit([], Version(1, Day.AddHours(8))), Version(2, Day.AddHours(10)));
        var current = history.Single(v => v.IsCurrent);
        // A non-current Version with the same Blob as the current one also counts as "already current".
        var sameBlobOld = history.Single(v => !v.IsCurrent) with { BlobHash = current.BlobHash };

        Assert.Equal("version_already_current", Assert.Throws<StorageDomainException>(() =>
            VersionHistory.Restore(history, current.Id, FileVersionId.New(), Pablo, null, true, Day)).Code);
        Assert.Equal("version_already_current", Assert.Throws<StorageDomainException>(() =>
            VersionHistory.Restore([current, sameBlobOld], sameBlobOld.Id, FileVersionId.New(), Pablo, null, true, Day)).Code);
        Assert.Equal("version_not_found", Assert.Throws<StorageDomainException>(() =>
            VersionHistory.Restore(history, FileVersionId.New(), FileVersionId.New(), Pablo, null, true, Day)).Code);
    }

    // Propiedad: la Versión actual no depende del orden de llegada
    [Fact]
    public void The_current_Version_does_not_depend_on_arrival_order()
    {
        var versionGen = Gen.Select(Gen.Int[0, 5000], Gen.Int[0, 5000], (m, u) => (m, u));
        Gen.Select(versionGen.List[1, 8], Gen.Int[0, int.MaxValue])
            .Sample((pairs, seed) =>
            {
                var versions = pairs.Select((p, i) => Version(i + 1, Day.AddMinutes(p.m), Day.AddMinutes(p.u))).ToList();
                var shuffled = versions.ToList();
                new Random(seed).Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(shuffled));

                var a = versions.Aggregate(new List<FileVersion>(), (h, v) => Admit(h, v));
                var b = shuffled.Aggregate(new List<FileVersion>(), (h, v) => Admit(h, v));
                var expected = versions.OrderBy(v => v, Comparer<FileVersion>.Create(FileVersion.CompareByKey)).Last();

                return a.Count(v => v.IsCurrent) == 1 && b.Count(v => v.IsCurrent) == 1
                    && a.Single(v => v.IsCurrent).BlobHash == expected.BlobHash
                    && b.Single(v => v.IsCurrent).BlobHash == expected.BlobHash
                    && a.Count == versions.Count && b.Count == versions.Count
                    && a.Where(v => !v.IsCurrent).All(v => v.SupersededAt is not null);
            }, iter: 300);
    }

    // Escenario: MakeCurrent deja como actual un contenido más antiguo (0145)
    [Fact]
    public void MakeCurrent_makes_an_older_content_current_with_SourceMTime_now_and_demotes_the_current_one()
    {
        var history = Admit([], Version(1, Day.AddHours(10)));
        var now = Day.AddDays(3);

        var result = VersionHistory.Admit(history, Version(2, Day.AddYears(-3)), true, now, makeCurrent: true);

        Assert.Equal(VersionOutcome.Created, result.Outcome);
        Assert.True(result.Stored!.IsCurrent);
        Assert.Equal(now, result.Stored.SourceMTime);
        Assert.Equal(now, Assert.Single(result.Demoted).SupersededAt);
    }

    [Fact]
    public void MakeCurrent_over_a_future_current_Version_takes_its_SourceMTime_plus_one_microsecond()
    {
        var future = Day.AddYears(1);
        var history = Admit([], Version(1, future));

        var result = VersionHistory.Admit(history, Version(2, Day), true, Day.AddDays(3), makeCurrent: true);

        Assert.True(result.Stored!.IsCurrent);
        Assert.Equal(future.AddMicroseconds(1), result.Stored.SourceMTime);
    }

    [Fact]
    public void MakeCurrent_keeps_an_incoming_SourceMTime_that_already_sorts_after_the_current_one()
    {
        var history = Admit([], Version(1, Day));

        var result = VersionHistory.Admit(history, Version(2, Day.AddHours(1)), true, Day.AddDays(3), makeCurrent: true);

        Assert.Equal(Day.AddHours(1), result.Stored!.SourceMTime);
        Assert.True(result.Stored.IsCurrent);
    }

    [Fact]
    public void MakeCurrent_with_the_Blob_of_a_non_current_Version_creates_a_new_current_one_and_only_the_current_Blob_is_Unchanged()
    {
        var old = Version(1, Day);
        var history = Admit(Admit([], old), Version(2, Day.AddHours(1)));

        var again = VersionHistory.Admit(history, Version(1, old.SourceMTime), true, Day.AddDays(3), makeCurrent: true);
        var current = VersionHistory.Admit(history, Version(2, Day.AddHours(5)), true, Day.AddDays(3), makeCurrent: true);

        Assert.Equal(VersionOutcome.Created, again.Outcome);
        Assert.True(again.Stored!.IsCurrent);
        Assert.Equal(Hash(1), again.Stored.BlobHash);
        Assert.Equal(VersionOutcome.Unchanged, current.Outcome);
    }

    [Fact]
    public void MakeCurrent_with_versioning_off_replaces_the_current_one_and_never_answers_Superseded()
    {
        var history = Admit([], Version(1, Day), enabled: false);

        var result = VersionHistory.Admit(history, Version(2, Day.AddYears(-1)), false, Day.AddDays(3), makeCurrent: true);

        Assert.Equal(VersionOutcome.Created, result.Outcome);
        Assert.True(result.Stored!.IsCurrent);
        Assert.Equal(history.Single().Id, result.Replaced!.Id);
    }

    // Propiedad: la actual es la de clave mayor; si la última alta llevaba MakeCurrent y no fue Unchanged, es esa (0145)
    [Fact]
    public void With_and_without_MakeCurrent_the_current_Version_is_the_greatest_and_a_MakeCurrent_one_wins()
    {
        var step = Gen.Select(Gen.Int[1, 4], Gen.Int[0, 5000], Gen.Bool, (blob, m, make) => (blob, m, make));
        step.List[1, 8].Sample(steps =>
        {
            var history = new List<FileVersion>();
            var ok = true;
            foreach (var (blob, m, make) in steps)
            {
                var result = VersionHistory.Admit(history, Version(blob, Day.AddMinutes(m)), true, Day.AddMinutes(2500), make);
                history = Apply(history, result);
                var current = history.Single(v => v.IsCurrent);
                var greatest = history.OrderBy(v => v, Comparer<FileVersion>.Create(FileVersion.CompareByKey)).Last();
                ok &= current.Id == greatest.Id;
                if (make && result.Outcome != VersionOutcome.Unchanged) ok &= result.Stored!.Id == current.Id;
                if (make && result.Outcome == VersionOutcome.Unchanged) ok &= current.BlobHash == Hash(blob);
            }
            return ok;
        }, iter: 500);
    }
}
