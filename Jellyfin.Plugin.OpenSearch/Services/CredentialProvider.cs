using Jellyfin.Plugin.OpenSearch.Configuration;

namespace Jellyfin.Plugin.OpenSearch.Services;

/// <summary>
/// Thread-safe credential provider that resolves OpenSearch credentials from:
/// 1) Explicit per-request ephemeral override (e.g. test connection),
/// 2) In-memory runtime store (never written to disk), or
/// 3) Environment variables.
/// </summary>
public sealed class CredentialProvider : ICredentialProvider
{
    private readonly Func<string, string?> _envReader;
    private readonly Lock _lock = new();
    private string? _runtimeUsername;
    private string? _runtimePassword;
    private string? _runtimeToken;

    public CredentialProvider()
        : this(Environment.GetEnvironmentVariable)
    {
    }

    internal CredentialProvider(Func<string, string?> envReader)
    {
        _envReader = envReader;
    }

    public void SetRuntimeCredentials(string? username, string? password, string? token)
    {
        lock (_lock)
        {
            _runtimeUsername = string.IsNullOrWhiteSpace(username) ? null : username;
            _runtimePassword = string.IsNullOrEmpty(password) ? null : password;
            _runtimeToken = string.IsNullOrWhiteSpace(token) ? null : token;
        }
    }

    public void ClearRuntimeCredentials()
    {
        lock (_lock)
        {
            _runtimeUsername = null;
            _runtimePassword = null;
            _runtimeToken = null;
        }
    }

    public ResolvedCredentials Resolve(
        PluginConfiguration config,
        OpenSearchAuthMode? overrideMode = null,
        string? overrideUsername = null,
        string? overridePassword = null,
        string? overrideToken = null)
    {
        var mode = overrideMode ?? config.AuthMode;
        if (mode == OpenSearchAuthMode.None)
        {
            return new ResolvedCredentials(OpenSearchAuthMode.None, null, null, null, "None");
        }

        if (mode == OpenSearchAuthMode.Basic)
        {
            if (!string.IsNullOrWhiteSpace(overrideUsername) || !string.IsNullOrEmpty(overridePassword))
            {
                return new ResolvedCredentials(mode, overrideUsername, overridePassword, null, "EphemeralRequest");
            }

            string? rtUser;
            string? rtPass;
            lock (_lock)
            {
                rtUser = _runtimeUsername;
                rtPass = _runtimePassword;
            }

            if (!string.IsNullOrWhiteSpace(rtUser) || !string.IsNullOrEmpty(rtPass))
            {
                return new ResolvedCredentials(mode, rtUser, rtPass, null, "RuntimeMemory");
            }

            var envUser = ReadEnv(config.UsernameEnvVar);
            var envPass = ReadEnv(config.PasswordEnvVar);
            if (!string.IsNullOrWhiteSpace(envUser) || !string.IsNullOrEmpty(envPass))
            {
                return new ResolvedCredentials(mode, envUser, envPass, null, "EnvironmentVariable");
            }

            return new ResolvedCredentials(mode, null, null, null, "Missing");
        }

        // ApiKey or Bearer
        if (!string.IsNullOrWhiteSpace(overrideToken))
        {
            return new ResolvedCredentials(mode, null, null, overrideToken, "EphemeralRequest");
        }

        string? rtToken;
        lock (_lock)
        {
            rtToken = _runtimeToken;
        }

        if (!string.IsNullOrWhiteSpace(rtToken))
        {
            return new ResolvedCredentials(mode, null, null, rtToken, "RuntimeMemory");
        }

        var envToken = ReadEnv(config.TokenEnvVar);
        if (!string.IsNullOrWhiteSpace(envToken))
        {
            return new ResolvedCredentials(mode, null, null, envToken, "EnvironmentVariable");
        }

        return new ResolvedCredentials(mode, null, null, null, "Missing");
    }

    private string? ReadEnv(string? varName)
    {
        if (string.IsNullOrWhiteSpace(varName))
        {
            return null;
        }

        var value = _envReader(varName.Trim());
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
