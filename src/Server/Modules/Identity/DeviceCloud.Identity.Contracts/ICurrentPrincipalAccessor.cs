namespace DeviceCloud.Identity.Contracts;

/// <summary>The authenticated principal of the current request, built from the claims of the access token (identity.md 3.4).</summary>
public interface ICurrentPrincipalAccessor
{
    /// <summary>
    /// <c>null</c> when the request is anonymous or the claims are not valid (for example an unknown <c>dc_kind</c>): the
    /// caller must answer 401 in both cases.
    /// </summary>
    CurrentPrincipal? Current { get; }
}
