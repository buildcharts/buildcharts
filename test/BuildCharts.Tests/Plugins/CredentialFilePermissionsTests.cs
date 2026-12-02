using AutoFixture;
using BuildCharts.Tool.Configuration.Models;
using BuildCharts.Tool.Plugins;
using BuildCharts.Tool.Plugins.MavenAuthenticate_v1;
using BuildCharts.Tool.Plugins.NpmAuthenticate_v1;
using BuildCharts.Tool.Plugins.NuGetAuthenticate_v1;
using System.Text;

namespace BuildCharts.Tests.Plugins;

[TestClass]
[DoNotParallelize]
public sealed class CredentialFilePermissionsTests : TestBase
{
    private const UnixFileMode SECRET_MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PUBLIC_MODE = SECRET_MODE | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private string _directory;
    private string _originalDirectory;
    private Dictionary<string, string> _environment;
    private IBuildChartsPlugin Sut(string plugin) => plugin switch
    {
        "Maven" => Fixture.Freeze<MavenAuthenticatePlugin>(),
        "Npm" => Fixture.Freeze<NpmAuthenticatePlugin>(),
        "NuGet" => Fixture.Freeze<NuGetAuthenticatePlugin>(),
        _ => throw new ArgumentOutOfRangeException(nameof(plugin)),
    };

    [TestInitialize]
    public void TestInitialize()
    {
        Fixture.Customize<MavenAuthenticatePlugin>(composer => composer.OmitAutoProperties());
        Fixture.Customize<NpmAuthenticatePlugin>(composer => composer.OmitAutoProperties());
        Fixture.Customize<NuGetAuthenticatePlugin>(composer => composer.OmitAutoProperties());
        _originalDirectory = Directory.GetCurrentDirectory();
        _directory = Path.Combine(Path.GetTempPath(), "buildcharts-secret-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        Directory.SetCurrentDirectory(_directory);
        _environment = new[]
        {
            "ARTIFACTS_CREDENTIALPROVIDER_ACCESSTOKEN", "VSS_NUGET_ACCESSTOKEN", "SYSTEM_ACCESSTOKEN", "AZURE_ARTIFACTS_ENV_ACCESS_TOKEN",
            "ARTIFACTS_CREDENTIALPROVIDER_EXTERNAL_FEED_ENDPOINTS", "VSS_NUGET_EXTERNAL_FEED_ENDPOINTS",
            "MAVEN_AUTHENTICATE_WORKING_FILE", "MAVEN_AUTHENTICATE_POM_FILE", "NPM_AUTHENTICATE_WORKING_FILE",
        }.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        foreach (var name in _environment.Keys)
        {
            Environment.SetEnvironmentVariable(name, null);
        }
        Environment.SetEnvironmentVariable("SYSTEM_ACCESSTOKEN", "synthetic-secret-token");
        File.WriteAllText(".npmrc", "registry=https://pkgs.dev.azure.com/example/_packaging/feed/npm/registry/\n");
        File.WriteAllText("pom.xml", """
            <project><repositories><repository><id>feed</id><url>https://pkgs.dev.azure.com/example/_packaging/feed/maven/v1</url></repository></repositories></project>
            """);
        File.WriteAllText("NuGet.Config", """
            <configuration><packageSources><clear /><add key="feed" value="https://pkgs.dev.azure.com/example/_packaging/feed/nuget/v3/index.json" /></packageSources></configuration>
            """);
    }

    [TestCleanup]
    public void TestCleanup()
    {
        Directory.SetCurrentDirectory(_originalDirectory);
        foreach (var entry in _environment)
        {
            Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        }
        Directory.Delete(_directory, true);
    }

    [TestMethod]
    [DataRow("Maven", ".mvn/settings.xml", "settings.xml")]
    [DataRow("Npm", ".npmrc", "npmrc")]
    public async Task OnAfterGenerateAsync_ShouldCopyReadableWorkingFilesPrivately(string plugin, string source, string secret)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(source)));
        File.WriteAllText(source, "synthetic fallback\r\n", new UTF8Encoding(true));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(source, PUBLIC_MODE);
        }
        var original = File.ReadAllBytes(source);
        var hcl = new StringBuilder("target \"_common\" {}\n");

        await Sut(plugin).OnAfterGenerateAsync(new BuildConfig(), new ChartConfig(), hcl, default);
        var result = File.ReadAllBytes(Path.Combine(".buildcharts", "secrets", secret));

        CollectionAssert.AreEqual(original, result);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        AssertPrivate(secret);
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(PUBLIC_MODE, File.GetUnixFileMode(source));
        }
        StringAssert.Contains(hcl.ToString(), $"id={secret},src=.buildcharts/secrets/{secret}");
    }

    [TestMethod]
    [DataRow("Maven", "settings.xml")]
    [DataRow("Npm", "npmrc")]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_ACCESSTOKEN")]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_EXTERNAL_FEED_ENDPOINTS")]
    public async Task OnAfterGenerateAsync_ShouldRestrictExistingSecrets(string plugin, string secret)
    {
        PrepareExistingSecret(secret);
        var hcl = new StringBuilder("target \"_common\" {}\n");

        await Sut(plugin).OnAfterGenerateAsync(new BuildConfig(), new ChartConfig(), hcl, default);
        var result = File.ReadAllText(Path.Combine(".buildcharts", "secrets", secret));

        Assert.AreEqual("old synthetic secret", result);
        AssertPrivate(secret);
        StringAssert.Contains(hcl.ToString(), $"id={secret},src=.buildcharts/secrets/{secret}");
    }

    [TestMethod]
    [DataRow("Maven", "settings.xml", false)]
    [DataRow("Maven", "settings.xml", true)]
    [DataRow("Npm", "npmrc", false)]
    [DataRow("Npm", "npmrc", true)]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_ACCESSTOKEN", false)]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_ACCESSTOKEN", true)]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_EXTERNAL_FEED_ENDPOINTS", false)]
    [DataRow("NuGet", "ARTIFACTS_CREDENTIALPROVIDER_EXTERNAL_FEED_ENDPOINTS", true)]
    public async Task OnBeforeGenerateAsync_ShouldWritePrivateSecrets(string plugin, string secret, bool existing)
    {
        if (existing)
        {
            PrepareExistingSecret(secret);
        }

        await Sut(plugin).OnBeforeGenerateAsync(new BuildConfig(), default);
        var result = File.ReadAllText(Path.Combine(".buildcharts", "secrets", secret));

        AssertPrivate(secret);
        Assert.IsFalse(result.Contains("old synthetic secret", StringComparison.Ordinal));
        StringAssert.Contains(result, plugin == "Npm" ? Convert.ToBase64String(Encoding.UTF8.GetBytes("synthetic-secret-token")) : "synthetic-secret-token");
        Assert.AreEqual(0, Directory.GetFiles(".buildcharts/secrets", "*.tmp").Length);
    }

    private static void AssertPrivate(string secret)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(SECRET_MODE, File.GetUnixFileMode(Path.Combine(".buildcharts", "secrets", secret)));
        }
    }

    private static void PrepareExistingSecret(string secret)
    {
        Directory.CreateDirectory(".buildcharts/secrets");
        var path = Path.Combine(".buildcharts", "secrets", secret);
        File.WriteAllText(path, "old synthetic secret");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, PUBLIC_MODE);
        }
    }
}
