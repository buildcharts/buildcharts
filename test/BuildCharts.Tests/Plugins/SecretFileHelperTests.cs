using BuildCharts.Tool.Plugins.Helpers;
using System.Text;

namespace BuildCharts.Tests.Plugins;

[TestClass]
public sealed class SecretFileHelperTests : TestBase
{
    private string _directory;

    [TestInitialize]
    public void TestInitialize()
    {
        _directory = Path.Combine(Path.GetTempPath(), "buildcharts-secret-helper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void TestCleanup()
    {
        Directory.Delete(_directory, true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Copy_ShouldLeaveDestinationUnchangedOnSourceFailure(bool existing)
    {
        var destination = Path.Combine(_directory, "secret");
        if (existing)
        {
            File.WriteAllText(destination, "complete previous secret");
        }

        var result = Assert.Throws<FileNotFoundException>(() => SecretFileHelper.Copy(Path.Combine(_directory, "missing"), destination));

        Assert.IsNotNull(result);
        Assert.AreEqual(existing, File.Exists(destination));
        if (existing)
        {
            Assert.AreEqual("complete previous secret", File.ReadAllText(destination));
        }
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }

    [TestMethod]
    public void WriteAllText_ShouldCleanUpOnPublishFailure()
    {
        var destination = Path.Combine(_directory, "directory");
        Directory.CreateDirectory(destination);

        var result = OperatingSystem.IsWindows()
            ? (Exception)Assert.Throws<UnauthorizedAccessException>(() => SecretFileHelper.WriteAllText(destination, "synthetic secret"))
            : Assert.Throws<IOException>(() => SecretFileHelper.WriteAllText(destination, "synthetic secret"));

        Assert.IsNotNull(result);
        Assert.IsTrue(Directory.Exists(destination));
        Assert.AreEqual(0, Directory.GetFiles(_directory).Length);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("synthetic secret\r\n\u00e5\n")]
    public void WriteAllText_ShouldPreserveUtf8BytesWithoutBom(string value)
    {
        var destination = Path.Combine(_directory, "secret");

        SecretFileHelper.WriteAllText(destination, value);
        var result = File.ReadAllBytes(destination);

        CollectionAssert.AreEqual(new UTF8Encoding(false).GetBytes(value ?? ""), result);
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination));
        }
    }

    [TestMethod]
    public void WriteAllText_ShouldRejectSymbolicLinkDestinations()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Creating symbolic links on Windows requires developer mode or elevation.");
        }
        var target = Path.Combine(_directory, "target");
        var destination = Path.Combine(_directory, "secret");
        File.WriteAllText(target, "original bytes");
        File.CreateSymbolicLink(destination, target);

        var result = Assert.Throws<IOException>(() => SecretFileHelper.WriteAllText(destination, "synthetic secret"));

        StringAssert.Contains(result.Message, "symbolic link");
        Assert.AreEqual("original bytes", File.ReadAllText(target));
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.tmp").Length);
    }
}
