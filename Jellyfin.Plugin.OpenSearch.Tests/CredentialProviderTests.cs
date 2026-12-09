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
            ["JELLYFIN_OPENSEARCH_USERNAME"] = "fake-env-user",
            ["JELLYFIN_OPENSEARCH_PASSWORD"] = "FAKE-ENV-PASSWORD-NOT-REAL",
            ["JELLYFIN_OPENSEARCH_API_KEY"] = "FAKE-ENV-APIKEY-NOT-REAL"
        };
        var provider = new CredentialProvider(k => env.GetValueOrDefault(k));
        var config = new PluginConfiguration { AuthMode = OpenSearchAuthMode.Basic };

        // 1. Falls back to environment variables
        var fromEnv = provider.Resolve(config);
        Assert.Equal("EnvironmentVariable", fromEnv.Source);
        Assert.Equal("fake-env-user", fromEnv.Username);
        Assert.Equal("FAKE-ENV-PASSWORD-NOT-REAL", fromEnv.Password);

        // 2. Runtime memory takes priority over environment
        provider.SetRuntimeCredentials("fake-runtime-user", "FAKE-RUNTIME-PASSWORD-NOT-REAL", null);
        var fromRuntime = provider.Resolve(config);
        Assert.Equal("RuntimeMemory", fromRuntime.Source);
        Assert.Equal("fake-runtime-user", fromRuntime.Username);
        Assert.Equal("FAKE-RUNTIME-PASSWORD-NOT-REAL", fromRuntime.Password);

        // 3. Ephemeral request override takes highest priority
        var fromEphemeral = provider.Resolve(config, overrideUsername: "fake-ephemeral-user", overridePassword: "FAKE-EPHEMERAL-PASSWORD-NOT-REAL");
        Assert.Equal("EphemeralRequest", fromEphemeral.Source);
        Assert.Equal("fake-ephemeral-user", fromEphemeral.Username);
        Assert.Equal("FAKE-EPHEMERAL-PASSWORD-NOT-REAL", fromEphemeral.Password);

        // 4. Clearing runtime credentials reverts to environment
        provider.ClearRuntimeCredentials();
        var afterClear = provider.Resolve(config);
        Assert.Equal("EnvironmentVariable", afterClear.Source);
        Assert.Equal("fake-env-user", afterClear.Username);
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
