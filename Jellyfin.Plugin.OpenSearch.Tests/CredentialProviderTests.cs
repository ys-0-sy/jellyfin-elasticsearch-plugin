using System.Xml.Serialization;
using Jellyfin.Plugin.OpenSearch.Configuration;
using Jellyfin.Plugin.OpenSearch.Services;
using Xunit;

namespace Jellyfin.Plugin.OpenSearch.Tests;

public class CredentialProviderTests
{
    [Fact]
    public void PluginConfiguration_DoesNotContainAnySecretPropertiesWhenSerializedToXml()
    {
        var config = new PluginConfiguration
        {
            AuthMode = OpenSearchAuthMode.Basic,
            OpenSearchUrl = "https://opensearch.local:9200"
        };

        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var writer = new StringWriter();
        serializer.Serialize(writer, config);
        var xml = writer.ToString();

        Assert.DoesNotContain("<Password>", xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<ApiKey>", xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<Token>", xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<Username>", xml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Resolve_PrefersEphemeralOverRuntimeOverEnvironment()
    {
        var env = new Dictionary<string, string?>
        {
            ["JELLYFIN_OPENSEARCH_USERNAME"] = "env-user",
            ["JELLYFIN_OPENSEARCH_PASSWORD"] = "env-pass",
            ["JELLYFIN_OPENSEARCH_API_KEY"] = "env-token"
        };
        var provider = new CredentialProvider(k => env.GetValueOrDefault(k));
        var config = new PluginConfiguration { AuthMode = OpenSearchAuthMode.Basic };

        // 1. Falls back to environment variables
        var fromEnv = provider.Resolve(config);
        Assert.Equal("EnvironmentVariable", fromEnv.Source);
        Assert.Equal("env-user", fromEnv.Username);
        Assert.Equal("env-pass", fromEnv.Password);

        // 2. Runtime memory takes priority over environment
        provider.SetRuntimeCredentials("rt-user", "rt-pass", null);
        var fromRuntime = provider.Resolve(config);
        Assert.Equal("RuntimeMemory", fromRuntime.Source);
        Assert.Equal("rt-user", fromRuntime.Username);
        Assert.Equal("rt-pass", fromRuntime.Password);

        // 3. Ephemeral request override takes highest priority
        var fromEphemeral = provider.Resolve(config, overrideUsername: "tmp-user", overridePassword: "tmp-pass");
        Assert.Equal("EphemeralRequest", fromEphemeral.Source);
        Assert.Equal("tmp-user", fromEphemeral.Username);
        Assert.Equal("tmp-pass", fromEphemeral.Password);

        // 4. Clearing runtime credentials reverts to environment
        provider.ClearRuntimeCredentials();
        var afterClear = provider.Resolve(config);
        Assert.Equal("EnvironmentVariable", afterClear.Source);
        Assert.Equal("env-user", afterClear.Username);
    }

    [Fact]
    public void Resolve_ReturnsMissingWhenRequiredCredentialsAbsent()
    {
        var provider = new CredentialProvider(_ => null);
        var config = new PluginConfiguration { AuthMode = OpenSearchAuthMode.ApiKey };

        var resolved = provider.Resolve(config);

        Assert.Equal("Missing", resolved.Source);
        Assert.Null(resolved.Token);
    }
}
