using AutoFixture;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Plugins.NuGetAuthenticate_v1;
using System.Text;

namespace BuildCharts.Tests.Plugins;

[TestClass]
[DoNotParallelize]
public sealed class NuGetAuthenticatePluginTests : TestBase
{
    private const string Token = "ARTIFACTS_CREDENTIALPROVIDER_ACCESSTOKEN";
    private const string Endpoints = "ARTIFACTS_CREDENTIALPROVIDER_EXTERNAL_FEED_ENDPOINTS";
    private NuGetAuthenticatePlugin Sut => Fixture.Freeze<NuGetAuthenticatePlugin>();
    private string _directory;
    private string _previousDirectory;
    private string _previousToken;
    private string _previousEndpoints;

    [TestInitialize]
    public void TestInitialize()
    {
        Fixture.Customize<NuGetAuthenticatePlugin>(composer => composer.OmitAutoProperties());
        _previousDirectory = Directory.GetCurrentDirectory();
        _previousToken = Environment.GetEnvironmentVariable(Token);
        _previousEndpoints = Environment.GetEnvironmentVariable(Endpoints);
        _directory = Directory.CreateTempSubdirectory("buildcharts-nuget-").FullName;
        Directory.SetCurrentDirectory(_directory);
        Environment.SetEnvironmentVariable(Token, "test-token");
        Environment.SetEnvironmentVariable(Endpoints, """{"endpointCredentials":[]}""");
        File.WriteAllText("NuGet.Config", """<configuration><packageSources><add key="feed" value="https://pkgs.dev.azure.com/example/_packaging/feed/nuget/v3/index.json" /></packageSources></configuration>""");
    }

    [TestCleanup]
    public void TestCleanup()
    {
        Environment.SetEnvironmentVariable(Token, _previousToken);
        Environment.SetEnvironmentVariable(Endpoints, _previousEndpoints);
        Directory.SetCurrentDirectory(_previousDirectory);
        Directory.Delete(_directory, recursive: true);
    }

    [TestMethod]
    [DataRow(Token, false)]
    [DataRow(Token, true)]
    [DataRow(Endpoints, false)]
    [DataRow(Endpoints, true)]
    public async Task OnBeforeGenerateAsync_ShouldWritePrivateSecret(string key, bool existing)
    {
        var path = Path.Combine(".buildcharts", "secrets", key);
        if (existing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "old");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            }
        }

        await Sut.OnBeforeGenerateAsync(new BuildConfig(), default);
        var result = File.ReadAllBytes(path);

        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(Environment.GetEnvironmentVariable(key)), result);
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}
