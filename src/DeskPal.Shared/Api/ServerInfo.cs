namespace DeskPal.Shared.Api;

/// <summary>
/// Answer of the anonymous <c>GET /api/server-info</c>. The login page checks <paramref name="Product"/> before saving
/// an address the user typed, so an address of some other website is not kept.
/// </summary>
/// <param name="Product">Always <see cref="ProductName"/>.</param>
/// <param name="RequireSignupInvite">Same as the server's Auth:RequireSignupInvite: registering needs a signup invite.</param>
public sealed record ServerInfoDto(string Product, bool RequireSignupInvite)
{
    public const string ProductName = "DeskPal";
    public const string Path = "/api/server-info";
}
