using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0017: repositories, constraints and atomic operations against PostgreSQL (Testcontainers).</summary>
public sealed class IdentityPersistenceTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    // Escenario: guardar y recuperar un usuario
    [Fact]
    public async Task Saves_and_retrieves_a_user_with_its_credential()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var user = Samples.NewUser("Diego", now, GlobalRole.Admin);
        var credential = Samples.NewCredential(user, now);

        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, credential, Ct);

        await using var read = db.Scope();
        var users = read.ServiceProvider.GetRequiredService<IUserRepository>();
        var loaded = await users.FindByUserNameAsync(NormalizedUserName.From("diego"), Ct);

        Assert.NotNull(loaded);
        Assert.NotSame(user, loaded);
        Assert.Equal(user.Id, loaded.Id);
        Assert.Equal(user.UserName, loaded.UserName);
        Assert.Equal(user.NormalizedUserName, loaded.NormalizedUserName);
        Assert.Equal(user.DisplayName, loaded.DisplayName);
        Assert.Equal(GlobalRole.Admin, loaded.Role);
        Assert.Equal(UserStatus.PendingActivation, loaded.Status);
        Assert.Equal(user.SecurityStamp, loaded.SecurityStamp);
        Assert.Equal(now, loaded.CreatedAt);
        Assert.Equal(user.Id, (await users.GetAsync(user.Id, Ct))!.Id);

        var storedCredential = await users.GetPasswordCredentialAsync(user.Id, Ct);
        Assert.NotNull(storedCredential);
        Assert.Equal(Samples.Phc, storedCredential.Secret);
        Assert.Equal(CredentialKind.Password, storedCredential.Kind);
    }

    // Escenario: nombre de usuario duplicado
    [Fact]
    public async Task Duplicate_user_name_is_reported_as_username_taken_and_nothing_is_saved()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(Samples.NewUser("diego", now), Ct);

        await using var second = db.Scope();
        var users = second.ServiceProvider.GetRequiredService<IUserRepository>();
        var other = Samples.NewUser("Diego", now);

        var error = await Assert.ThrowsAsync<IdentityDomainException>(
            () => users.AddAsync(other, Samples.NewCredential(other, now), Ct));

        Assert.Equal(IdentityErrorCodes.UsernameTaken, error.Code);
        await using var read = db.Scope();
        var all = await read.ServiceProvider.GetRequiredService<IUserRepository>().ListAsync(new UserQuery(), Ct);
        Assert.Single(all);
        Assert.Null(await read.ServiceProvider.GetRequiredService<IUserRepository>().GetPasswordCredentialAsync(other.Id, Ct));
    }

    // Escenario: canje concurrente de un Código de vinculación
    [Fact]
    public async Task Concurrent_redeem_of_a_link_code_gives_it_to_exactly_one_caller()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(owner, Ct);

        for (var round = 0; round < 10; round++)
        {
            var hash = Samples.NewHash();
            await using (var scope = db.Scope())
                await scope.ServiceProvider.GetRequiredService<IDeviceLinkCodeRepository>().AddAsync(
                    DeviceLinkCode.Issue(DeviceLinkCodeId.New(), owner.Id, hash, now, TimeSpan.FromMinutes(10)), Ct);

            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                await using var scope = db.Scope();
                return await scope.ServiceProvider.GetRequiredService<IDeviceLinkCodeRepository>()
                    .TryRedeemAsync(hash, now, DeviceId.New(), Ct);
            }));

            Assert.Single(results, r => r is not null);
            var winner = results.Single(r => r is not null)!;
            Assert.NotNull(winner.RedeemedAt);
            Assert.NotNull(winner.RedeemedDeviceId);
        }
    }

    [Fact]
    public async Task Redeem_fails_for_expired_invalidated_or_other_target_codes()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(owner, Ct);
        var codes = scope.ServiceProvider.GetRequiredService<IDeviceLinkCodeRepository>();

        var target = DeviceId.New();
        var relinkHash = Samples.NewHash();
        await codes.AddAsync(DeviceLinkCode.Issue(DeviceLinkCodeId.New(), owner.Id, relinkHash, now, TimeSpan.FromMinutes(10), target), Ct);

        Assert.Null(await codes.TryRedeemAsync(relinkHash, now, DeviceId.New(), Ct)); // another device
        Assert.NotNull(await codes.FindActiveAsync(relinkHash, now, Ct));
        Assert.Null(await codes.FindActiveAsync(relinkHash, now.AddMinutes(11), Ct)); // expired
        Assert.Null(await codes.TryRedeemAsync(relinkHash, now.AddMinutes(11), target, Ct));

        await codes.InvalidateActiveForDeviceAsync(target, now, Ct);
        Assert.Null(await codes.FindActiveAsync(relinkHash, now, Ct));
        Assert.Null(await codes.TryRedeemAsync(relinkHash, now, target, Ct));
    }

    [Fact]
    public async Task A_new_link_code_invalidates_the_previous_one_of_the_same_user()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(owner, Ct);
        var codes = scope.ServiceProvider.GetRequiredService<IDeviceLinkCodeRepository>();

        var first = Samples.NewHash();
        var second = Samples.NewHash();
        await codes.AddAsync(DeviceLinkCode.Issue(DeviceLinkCodeId.New(), owner.Id, first, now, TimeSpan.FromMinutes(10)), Ct);
        await codes.AddAsync(DeviceLinkCode.Issue(DeviceLinkCodeId.New(), owner.Id, second, now.AddSeconds(1), TimeSpan.FromMinutes(10)), Ct);

        Assert.Null(await codes.FindActiveAsync(first, now, Ct));
        Assert.NotNull(await codes.FindActiveAsync(second, now, Ct));
    }

    // Escenario: primer arranque concurrente
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_first_run_completes_once_and_leaves_a_single_superadmin(bool sameUserName)
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async i =>
        {
            await using var scope = db.Scope();
            var admin = User.CreateSuperadmin(UserId.New(), UserName.Create(sameUserName ? "admin" : $"admin{i}"), "Admin", now);
            return await scope.ServiceProvider.GetRequiredService<IInstallationRepository>()
                .TryCompleteAsync(admin, Samples.NewCredential(admin, now), Ct);
        }));

        Assert.Single(results, r => r);
        await using var read = db.Scope();
        Assert.True(await read.ServiceProvider.GetRequiredService<IInstallationRepository>().IsCompletedAsync(Ct));
        var users = read.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Equal(1, await users.CountActiveByRoleAsync(GlobalRole.Superadmin, Ct));
        Assert.Single(await users.ListAsync(new UserQuery(), Ct));
        var context = read.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(1, await context.Installation.CountAsync(Ct));
        Assert.Equal(1, await context.UserCredentials.CountAsync(Ct));
    }

    [Fact]
    public async Task First_run_cannot_complete_twice_in_sequence()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var results = new List<bool>();
        foreach (var name in new[] { "first", "second" })
        {
            await using var scope = db.Scope();
            var admin = User.CreateSuperadmin(UserId.New(), UserName.Create(name), "Admin", now);
            results.Add(await scope.ServiceProvider.GetRequiredService<IInstallationRepository>()
                .TryCompleteAsync(admin, Samples.NewCredential(admin, now), Ct));
        }
        Assert.Equal([true, false], results);
    }

    [Fact]
    public async Task Installation_table_rejects_a_second_row()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var insert = () => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO identity.installation (\"Id\", \"CompletedAt\", \"SuperadminUserId\") VALUES (2, now(), gen_random_uuid())", Ct);

        await Assert.ThrowsAnyAsync<Exception>(insert);
    }

    // Issue 0027: AcceptInvitation (reset) retries the stamp after a failed login that slipped in; UnlockAsync rereads the tracked user.
    [Fact]
    public async Task A_failed_login_between_reading_and_updating_a_user_is_undone_by_UnlockAsync_and_the_retry_saves()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var user = Samples.NewUser("diego", now);
        user.Activate(now);
        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, Ct);

        await using var reset = db.Scope();
        var users = reset.ServiceProvider.GetRequiredService<IUserRepository>();
        var lockout = reset.ServiceProvider.GetRequiredService<IUserLockoutStore>();
        var tracked = (await users.GetAsync(user.Id, Ct))!;
        await lockout.UnlockAsync(user.Id, Ct);
        tracked.AcceptPasswordReset();

        await using (var login = db.Scope())
            Assert.Equal(FailedLoginOutcome.Counted, await login.ServiceProvider.GetRequiredService<IUserLockoutStore>()
                .RegisterFailedLoginAsync(user.Id, now, TimeSpan.FromMinutes(15), Ct));
        await Assert.ThrowsAsync<IdentityConcurrencyException>(() => users.UpdateAsync(tracked, Ct));

        await lockout.UnlockAsync(user.Id, Ct);
        tracked.AcceptPasswordReset();
        await users.UpdateAsync(tracked, Ct);

        await using var read = db.Scope();
        var stored = (await read.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(user.Id, Ct))!;
        Assert.Equal(tracked.SecurityStamp, stored.SecurityStamp);
        Assert.NotEqual(user.SecurityStamp, stored.SecurityStamp);
        Assert.Equal(0, stored.FailedLoginCount);
        Assert.Null(stored.LockoutEndsAt);
    }

    // Escenario: conflicto de concurrencia
    [Fact]
    public async Task Concurrent_updates_of_a_user_fail_for_the_second_writer_without_overwriting()
    {
        await using var db = await fixture.CreateAsync();
        var user = Samples.NewUser("diego", db.Clock.GetUtcNow());
        await using (var scope = db.Scope())
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, Ct);

        await using var scopeA = db.Scope();
        await using var scopeB = db.Scope();
        var repoA = scopeA.ServiceProvider.GetRequiredService<IUserRepository>();
        var repoB = scopeB.ServiceProvider.GetRequiredService<IUserRepository>();
        var copyA = (await repoA.GetAsync(user.Id, Ct))!;
        var copyB = (await repoB.GetAsync(user.Id, Ct))!;

        copyA.UpdateProfile("Written first");
        copyB.UpdateProfile("Written second");
        await repoA.UpdateAsync(copyA, Ct);

        await Assert.ThrowsAsync<IdentityConcurrencyException>(() => repoB.UpdateAsync(copyB, Ct));

        await using var read = db.Scope();
        Assert.Equal("Written first", (await read.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(user.Id, Ct))!.DisplayName);
    }

    [Fact]
    public async Task Updating_a_user_that_was_not_read_through_the_scope_is_rejected()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IUserRepository>().UpdateAsync(Samples.NewUser("ghost", db.Clock.GetUtcNow()), Ct));
    }

    [Fact]
    public async Task Invitations_keep_one_current_per_user_and_purpose_and_are_consumed_once()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var admin = Samples.NewUser("admin", now, GlobalRole.Superadmin);
        var invitee = Samples.NewUser("invitee", now);
        await using (var scope = db.Scope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            await users.AddAsync(admin, Ct);
            await users.AddAsync(invitee, Ct);
        }

        var firstHash = Samples.NewHash();
        var secondHash = Samples.NewHash();
        var first = Invitation.Issue(InvitationId.New(), invitee.Id, InvitationPurpose.Activation, firstHash, admin.Id, now, TimeSpan.FromHours(72));
        var second = Invitation.Issue(InvitationId.New(), invitee.Id, InvitationPurpose.Activation, secondHash, admin.Id, now, TimeSpan.FromHours(72));
        await using var s = db.Scope();
        var invitations = s.ServiceProvider.GetRequiredService<IInvitationRepository>();
        await invitations.AddAsync(first, Ct);
        await invitations.AddAsync(second, Ct);
        // another purpose is independent
        await invitations.AddAsync(Invitation.Issue(InvitationId.New(), invitee.Id, InvitationPurpose.PasswordReset, Samples.NewHash(), admin.Id, now, TimeSpan.FromHours(72)), Ct);

        Assert.Null(await invitations.FindActiveByTokenHashAsync(firstHash, Ct));
        var active = await invitations.FindActiveByTokenHashAsync(secondHash, Ct);
        Assert.Equal(second.Id, active!.Id);

        var consumed = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var scope = db.Scope();
            return await scope.ServiceProvider.GetRequiredService<IInvitationRepository>().TryConsumeAsync(second.Id, now, null, Ct);
        }));
        Assert.Single(consumed, c => c);
        Assert.Null(await invitations.FindActiveByTokenHashAsync(secondHash, Ct));
        Assert.False(await invitations.TryConsumeAsync(first.Id, now, null, Ct)); // invalidated
    }

    // Issue 0151: the notice and the consumption of the Invitation are one transaction.
    [Fact]
    public async Task A_notice_that_cannot_be_stored_leaves_the_invitation_unconsumed()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var admin = Samples.NewUser("admin", now, GlobalRole.Superadmin);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(admin, Ct);
        var invitations = scope.ServiceProvider.GetRequiredService<IInvitationRepository>();
        var hash = Samples.NewHash();
        var invitation = Invitation.Issue(InvitationId.New(), admin.Id, InvitationPurpose.PasswordReset, hash, null, now, TimeSpan.FromHours(1));
        await invitations.AddAsync(invitation, Ct);
        // A notice pointing at an Invitation that does not exist violates its foreign key.
        var orphan = PasswordResetNotice.For(
            Invitation.Issue(InvitationId.New(), admin.Id, InvitationPurpose.PasswordReset, Samples.NewHash(), null, now, TimeSpan.FromHours(1)), now);

        await Assert.ThrowsAsync<DbUpdateException>(() => invitations.TryConsumeAsync(invitation.Id, now, orphan, Ct));

        Assert.NotNull(await invitations.FindActiveByTokenHashAsync(hash, Ct));
    }

    [Fact]
    public async Task Expired_invitations_are_neither_found_nor_consumable()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var admin = Samples.NewUser("admin", now, GlobalRole.Superadmin);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(admin, Ct);
        var invitations = scope.ServiceProvider.GetRequiredService<IInvitationRepository>();
        var hash = Samples.NewHash();
        var invitation = Invitation.Issue(InvitationId.New(), admin.Id, InvitationPurpose.PasswordReset, hash, admin.Id, now, TimeSpan.FromHours(1));
        await invitations.AddAsync(invitation, Ct);

        db.Clock.Advance(TimeSpan.FromHours(2));

        Assert.Null(await invitations.FindActiveByTokenHashAsync(hash, Ct));
        Assert.False(await invitations.TryConsumeAsync(invitation.Id, db.Clock.GetUtcNow(), null, Ct));
    }

    [Fact]
    public async Task Tokens_round_trip_their_scope_and_prefix_is_unique()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        await using var scope = db.Scope();
        await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(owner, Ct);
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenStore>();

        var nodes = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var prefix = Samples.NewPrefix();
        var token = Token.Issue(TokenId.New(), owner.Id, TokenKind.ApiKey, "ci", prefix, Samples.NewHash(),
            TokenScope.Create(nodes, ["read", "history"]), now, now.AddDays(30), TimeSpan.FromDays(365));
        await tokens.AddAsync(token, Ct);

        await using var read = db.Scope();
        var loaded = await read.ServiceProvider.GetRequiredService<ITokenStore>().FindByPrefixAsync(prefix, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(token.Id, loaded.Id);
        Assert.Equal(nodes, loaded.Scope.ScopeNodeIds);
        Assert.Equal([ScopeAction.Read, ScopeAction.History], loaded.Scope.ScopeActions);
        Assert.Equal(token.SecretHash, loaded.SecretHash);
        Assert.Equal(now.AddDays(30), loaded.ExpiresAt);

        var duplicate = Token.Issue(TokenId.New(), owner.Id, TokenKind.Ai, "dup", prefix, Samples.NewHash(),
            TokenScope.Create([], ["read"]), now, now.AddDays(1), TimeSpan.FromDays(365));
        await Assert.ThrowsAsync<DbUpdateException>(() => tokens.AddAsync(duplicate, Ct));
    }

    [Fact]
    public async Task Revoking_all_tokens_of_an_owner_only_touches_that_owner()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        var other = Samples.NewUser("other", now);
        await using var scope = db.Scope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        await users.AddAsync(owner, Ct);
        await users.AddAsync(other, Ct);
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenStore>();
        foreach (var u in new[] { owner, owner, other })
            await tokens.AddAsync(Token.Issue(TokenId.New(), u.Id, TokenKind.ApiKey, "t", Samples.NewPrefix(), Samples.NewHash(),
                TokenScope.Create([], ["read"]), now, now.AddDays(1), TimeSpan.FromDays(365)), Ct);

        await using var work = db.Scope();
        var count = await work.ServiceProvider.GetRequiredService<ITokenStore>().RevokeAllByOwnerAsync(owner.Id, now, other.Id, Ct);

        Assert.Equal(2, count);
        await using var read = db.Scope();
        var store = read.ServiceProvider.GetRequiredService<ITokenStore>();
        Assert.Empty(await store.ListAsync(new TokenQuery(owner.Id), Ct));
        Assert.Equal(2, (await store.ListAsync(new TokenQuery(owner.Id, IncludeRevoked: true), Ct)).Count);
        Assert.Single(await store.ListAsync(new TokenQuery(other.Id), Ct));
    }

    [Fact]
    public async Task Devices_round_trip_and_reject_concurrent_updates()
    {
        await using var db = await fixture.CreateAsync();
        var now = db.Clock.GetUtcNow();
        var owner = Samples.NewUser("owner", now);
        var session = SessionId.New();
        var device = Device.Link(DeviceId.New(), owner.Id, "Laptop", DevicePlatform.Linux, session, now);
        await using (var scope = db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(owner, Ct);
            await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().AddAsync(device, Ct);
        }

        await using var a = db.Scope();
        await using var b = db.Scope();
        var repoA = a.ServiceProvider.GetRequiredService<IDeviceRepository>();
        var repoB = b.ServiceProvider.GetRequiredService<IDeviceRepository>();
        var copyA = (await repoA.GetAsync(device.Id, Ct))!;
        var copyB = (await repoB.GetAsync(device.Id, Ct))!;
        Assert.Equal(session, copyA.CredentialId);
        Assert.Equal(DeviceStatus.Active, copyA.Status);

        copyA.Rename("Renamed");
        copyB.OnRefreshReuseDetected(session);
        await repoA.UpdateAsync(copyA, Ct);
        await Assert.ThrowsAsync<IdentityConcurrencyException>(() => repoB.UpdateAsync(copyB, Ct));

        await using var read = db.Scope();
        var devices = await read.ServiceProvider.GetRequiredService<IDeviceRepository>().ListByUserAsync(owner.Id, false, Ct);
        var stored = Assert.Single(devices);
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(DeviceStatus.Active, stored.Status);
    }

    [Fact]
    public async Task The_model_has_no_pending_changes_with_respect_to_the_migrations()
    {
        await using var db = await fixture.CreateAsync();
        await using var scope = db.Scope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(Ct));
        var tables = await context.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'identity' ORDER BY 1")
            .ToListAsync(Ct);
        Assert.Contains("users", tables);
        Assert.Contains("__ef_migrations_history", tables);
    }
}
