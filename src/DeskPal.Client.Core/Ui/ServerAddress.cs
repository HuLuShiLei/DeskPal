namespace DeskPal.Client.Core.Ui;

/// <summary>
/// The server address typed on the login page and kept in settings.json. Only http and https; a port and a path prefix
/// are allowed. Shown without https:// on the login page and in Settings.
/// </summary>
public static class ServerAddress
{
    /// <summary>The official server, used until the user signs in to another one.</summary>
    public const string Default = "https://deskpal.hafuhafu.cn:36443";

    /// <summary>
    /// Trims spaces and the trailing /, adds https:// when no scheme is written, and accepts only http and https.
    /// Returns null for an empty or otherwise unusable address.
    /// </summary>
    public static string? Normalize(string? input)
    {
        var text = input?.Trim() ?? "";
        if (text.Length == 0)
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            return null;
        }

        return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}";
    }

    /// <summary>How the login page and Settings show an address: https:// left out, http:// and a path prefix kept.</summary>
    public static string Shown(string? url)
    {
        var normalized = Normalize(url) ?? url?.Trim() ?? "";
        return normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? normalized["https://".Length..] : normalized;
    }
}
