using Jellyfin.Plugin.OpenSearch.Configuration;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Resolved ephemeral credentials used for a single OpenSearch HTTP request.
/// </summary>
public sealed record ResolvedCredentials(
    OpenSearchAuthMode Mode,
    string? Username,
    string? Password,
    string? Token,
    string Source);

/// <summary>
/// Resolves OpenSearch credentials without persisting secrets to disk.
/// </summary>
public interface ICredentialProvider
{
    /// <summary>
    /// Stores credentials in process memory only (lost on Jellyfin restart).
    /// </summary>
    void SetRuntimeCredentials(string? username, string? password, string? token);

    /// <summary>
    /// Clears any in-memory runtime credentials.
    /// </summary>
    void ClearRuntimeCredentials();

    /// <summary>
    /// Resolves effective credentials for the given configuration, optionally overridden by ephemeral request credentials.
    /// </summary>
    ResolvedCredentials Resolve(
        PluginConfiguration config,
        OpenSearchAuthMode? overrideMode = null,
        string? overrideUsername = null,
        string? overridePassword = null,
        string? overrideToken = null);
}
