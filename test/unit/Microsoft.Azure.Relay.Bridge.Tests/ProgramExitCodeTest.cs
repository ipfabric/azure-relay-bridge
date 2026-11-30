namespace Microsoft.Azure.Relay.Bridge.Test
{
    using System.IO;
    using System.Reflection;
    using Microsoft.Azure.Relay.Bridge.Configuration;
    using Xunit;

    public class ProgramExitCodeTest
    {
        static int RunMain(params string[] args)
        {
            MethodInfo main = Assembly.Load("azbridge").EntryPoint;
            return (int)main.Invoke(null, new object[] { args });
        }

        [Fact]
        public void UnknownOptionExitsWithOne()
        {
            Assert.Equal(1, RunMain("--no-such-option"));
        }

        [Fact]
        public void MissingConfigFileExitsWithThree()
        {
            string missing = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Assert.Equal(3, RunMain("-f", missing));
        }

        [Theory]
        [InlineData("-h")]
        [InlineData("--help")]
        [InlineData("-?")]
        public void HelpExitsWithZeroWithoutRunning(string option)
        {
            Assert.Equal(0, RunMain(option));
            Assert.Equal(0, CommandLineSettings.Run(new[] { option }, (settings) => 7));
        }

        [Fact]
        public void RunReturnsTheCallbackResult()
        {
            Assert.Equal(7, CommandLineSettings.Run(new string[0], (settings) => 7));
        }
    }
}
