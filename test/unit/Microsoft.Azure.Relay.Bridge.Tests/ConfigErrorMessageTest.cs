namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System;
    using System.IO;
    using McMaster.Extensions.CommandLineUtils;
    using Microsoft.Azure.Relay.Bridge.Configuration;
    using Xunit;

    public class ConfigErrorMessageTest
    {
        const string Marker = "MARKER7f3a";

        static Exception LoadCommandLine(params string[] args)
        {
            return Record.Exception(() =>
                CommandLineSettings.Run(args, (settings) =>
                {
                    Config.LoadConfig(settings);
                    return 0;
                }));
        }

        static ConfigException LoadConfigFile(string content)
        {
            string fileName = Path.GetTempFileName();
            try
            {
                File.WriteAllText(fileName, content);
                return Assert.Throws<ConfigException>(() => Config.LoadConfigFile(fileName));
            }
            finally
            {
                File.Delete(fileName);
            }
        }

        [Theory]
        [InlineData("-x", "Endpoint=sb://ns.example/;" + Marker)]
        [InlineData("-x", "Endpoint=sb://ns.example/;" + Marker + "=1")]
        [InlineData("-k", Marker + "!!")]
        [InlineData("-K", Marker + "+/=")]
        [InlineData("-e", "Endpoint=sb://ns.example/;SharedAccessKey=" + Marker + "=")]
        public void CommandLineValueIsNotInMessage(string option, string value)
        {
            var ex = Assert.IsType<ArgumentOutOfRangeException>(LoadCommandLine(option, value));
            Assert.Contains(option, ex.Message);
            Assert.DoesNotContain(Marker, ex.Message);
        }

        [Fact]
        public void OptionOverrideValueIsNotInMessage()
        {
            var ex = Assert.IsType<ConfigException>(LoadCommandLine("-o", "ConnectionAttempts:" + Marker));
            Assert.DoesNotContain(Marker, ex.Message);
        }

        [Theory]
        [InlineData("-k", "AAAA", "-k", Marker)]
        [InlineData("-s", "AAAA", "-s", Marker)]
        [InlineData("-x", "AAAA", "-x", Marker)]
        [InlineData("-x", "AAAA", Marker)]
        [InlineData("-k=AAAA", "-k=" + Marker)]
        [InlineData("-k:AAAA", "-k:" + Marker)]
        [InlineData("-k" + Marker + "abc=")]
        [InlineData("-k" + Marker + "abcd")]
        [InlineData("-k" + Marker + "=abc")]
        [InlineData("-k", "AAAA", "-k" + Marker + "=")]
        [InlineData("-s" + Marker)]
        [InlineData("--shared-access-key" + Marker + "abc=")]
        [InlineData("--shared-access-key" + Marker + "abcd")]
        [InlineData("-K", "AAAA", "-K", "--" + Marker)]
        public void CommandLineParseErrorDoesNotQuoteValue(params string[] args)
        {
            var ex = Assert.IsType<CommandParsingException>(LoadCommandLine(args));
            Assert.DoesNotContain(Marker, ex.Message);
        }

        [Fact]
        public void CommandLineParseErrorStillNamesOptionWithMissingValue()
        {
            var ex = Assert.IsAssignableFrom<CommandParsingException>(LoadCommandLine("--shared-access-key"));
            Assert.Contains("shared-access-key", ex.Message);
        }

        [Theory]
        [InlineData("AzureRelayConnectionString: Endpoint=sb://ns.example/;" + Marker + "\n", "AzureRelayConnectionString")]
        [InlineData("AzureRelaySharedAccessKey: " + Marker + "!!\n", "AzureRelaySharedAccessKey")]
        [InlineData("RemoteForward:\n  - RelayName: r\n    HostPort: 1\n    ConnectionString: Endpoint=sb://ns.example/;" + Marker + "\n", "ConnectionString")]
        [InlineData("LocalForward:\n  - RelayName: r\n    BindPort: 1\n    ConnectionString: Endpoint=sb://ns.example/;" + Marker + "\n", "ConnectionString")]
        [InlineData("AzureRelaySharedAccessKey: \"" + Marker + "\n", "AzureRelaySharedAccessKey")]
        [InlineData("ConnectionAttempts: " + Marker + "\n", "ConnectionAttempts")]
        [InlineData("AzureRelayEndpoint: Endpoint=sb://ns.example/;SharedAccessKey=" + Marker + "=\n", "AzureRelayEndpoint")]
        public void ConfigFileValueIsNotInMessage(string content, string setting)
        {
            var ex = LoadConfigFile(content);
            Assert.Contains(setting, ex.Message);
            Assert.DoesNotContain(Marker, ex.Message);
        }
    }
}
