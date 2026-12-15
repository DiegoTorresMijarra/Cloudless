using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Quota;

/// <summary>Reserve, extend, release and list quota reservations (storage.md 2.7 and 3.3).</summary>
internal sealed class QuotaReservationUseCases(
    ISpaceRepository spaces,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IQuotaReservationRepository reservations,
    IStorageUnitOfWork unitOfWork,
    TimeProvider time)
{
    private readonly object[] dependencies = [spaces, counters, userQuotas, reservations, unitOfWork, time]; // skeleton (red)

    public Task<QuotaReservationResult> ReserveAsync(QuotaReservationRequest request, CancellationToken ct) =>
        Task.FromResult<QuotaReservationResult>(new QuotaReservationResult.Busy());

    public Task ExtendAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct) => Task.CompletedTask;

    public Task<long> ReleaseAsync(string holderKind, Guid holderId, string reason, CancellationToken ct) => Task.FromResult(0L);

    public async IAsyncEnumerable<QuotaReservationInfo> ListActiveAsync(string holderKind, DateTimeOffset createdBefore,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }
}
