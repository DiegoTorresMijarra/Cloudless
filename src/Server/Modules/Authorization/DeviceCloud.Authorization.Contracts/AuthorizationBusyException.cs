namespace DeviceCloud.Authorization.Contracts;

/// <summary>
/// The decision could not be made: the unit of work gave up after its attempts or the ancestors of the Node kept changing (authorization.md 5.4).
/// It is retryable and it is not a denial: the API answers <c>503 authorization_busy</c> with <c>Retry-After</c>; the <c>IStorageIngestion</c> facades answer <c>Busy</c>.
/// </summary>
public sealed class AuthorizationBusyException(string message, Exception? inner = null, TimeSpan? retryAfter = null) : Exception(message, inner)
{
    public const string Code = "authorization_busy";

    public TimeSpan RetryAfter { get; } = retryAfter ?? TimeSpan.FromSeconds(1);
}
