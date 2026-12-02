using BuildCharts.Tool.Chart;

namespace BuildCharts.Tests.Chart;

[TestClass]
public class ChartVersionConstraintTests : TestBase
{
    [TestMethod]
    [DataRow("8.0.1+two", "8.0.1+one", false)]
    [DataRow("8.0.1+two", "8.0.1+two", true)]
    [DataRow("8.0.1-rc.1", "8.0.1-RC.1", false)]
    [DataRow("v8.0.1", "8.0.1", false)]
    [DataRow("8.0.*", "8.0.1+two", true)]
    public void MatchesLockedVersion_ShouldPreserveExactTagIdentity(string constraint, string version, bool expected)
    {
        var result = ChartVersionConstraint.Parse(constraint).MatchesLockedVersion(version);

        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    [DataRow("~8.1.0", "8.1.0", true)]
    [DataRow("~8.1.0", "8.1.9", true)]
    [DataRow("~8.1.0", "8.0.9", false)]
    [DataRow("~8.1.0", "8.2.0", false)]
    [DataRow(">8.0.0", "8.0.0", false)]
    [DataRow(">8.0.0", "8.0.10", true)]
    [DataRow("8.0.*", "8.0.10", true)]
    [DataRow("8.0.*", "8.1.0", false)]
    [DataRow("8.0.*", "8.0.11-rc.1", false)]
    [DataRow(">=8.0.0-0 <9.0.0", "8.1.0-rc.1", true)]
    [DataRow(">=8.0.0 <9.0.0", "8.1.0-rc.1", false)]
    [DataRow(">=8.0.0-0 <9.0.0 || 10.*", "10.1.0-rc.1", false)]
    [DataRow("~8.1.0-0", "8.1.1-rc.2", true)]
    [DataRow("8.0.1-rc.1", "8.0.1-rc.1", true)]
    [DataRow("8.0.1-rc.1", "8.0.1", false)]
    [DataRow("8.0.1", "8.0.1", true)]
    [DataRow("8.0.1", "8.0.2", false)]
    [DataRow("8.0.1+build.2", "8.0.1+build.2", true)]
    [DataRow("v8.0.1", "v8.0.1", true)]
    [DataRow("^0.2.3", "0.2.9", true)]
    [DataRow("^0.2.3", "0.3.0", false)]
    [DataRow("^0.0.3", "0.0.4", false)]
    [DataRow("^0.0", "0.0.4", true)]
    [DataRow("^0", "0.2.4", true)]
    [DataRow("~>8.1", "8.1.4", true)]
    [DataRow("8.0.0 - 8.1.0", "8.1.0", true)]
    [DataRow("8.0.0 - 8.1.0", "8.1.1", false)]
    [DataRow(">=8.0.0, <9.0.0, !=8.1.*", "8.1.9", false)]
    [DataRow(">=8.0.0, <9.0.0, !=8.1.*", "8.2.0", true)]
    [DataRow("8", "8.9.9", true)]
    [DataRow("8.1", "8.1.9", true)]
    [DataRow(">8.1", "8.1.9", false)]
    [DataRow("<=8.1", "8.1.9", true)]
    [DataRow("*", "8.1.9", true)]
    [DataRow("*", "latest", false)]
    [DataRow("*", "8.1.9-01", false)]
    [DataRow(">=1.2.3-0 !=1.2.x", "1.2.3-alpha", true)]
    [DataRow("!=1.2.x-rc.1", "1.2.3", true)]
    [DataRow("!=1.2.x-rc.1", "1.2.3-rc.2", true)]
    [DataRow("!=1.2.x-rc.1", "1.2.3-rc.1", false)]
    [DataRow(">*", "0.0.0", false)]
    [DataRow(">*", "0.0.1", true)]
    [DataRow("!=*", "0.0.0", false)]
    [DataRow("!=*", "0.0.1", true)]
    [DataRow("^*", "0.0.0", true)]
    [DataRow("^*", "0.0.1", false)]
    [DataRow("^x.x.x", "0.0.0", true)]
    [DataRow("^x.x.x", "0.0.1", false)]
    [DataRow("<=*", "0.0.3", true)]
    [DataRow("<=*", "0.1.0", false)]
    [DataRow("<=x.x.x", "0.0.3", true)]
    [DataRow("<=x.x.x", "0.1.0", false)]
    public void Matches_ShouldApplyHelmSemantics(string constraint, string version, bool expected)
    {
        var result = ChartVersionConstraint.Parse(constraint).Matches(version);

        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("latest")]
    [DataRow("~bad")]
    [DataRow(">=8.0.0 ||")]
    [DataRow("8.0.0.1")]
    [DataRow("8.*.1")]
    [DataRow("8.0.1-01")]
    [DataRow("8.0.0,")]
    [DataRow("8.0.0>7.0.0")]
    public void Parse_ShouldRejectInvalidConstraints(string constraint)
    {
        var result = Assert.Throws<ArgumentException>(() => ChartVersionConstraint.Parse(constraint));

        StringAssert.Contains(result.Message, constraint);
    }

    [TestMethod]
    [DataRow("8.0.1")]
    [DataRow("8.0.1+build.2")]
    [DataRow("8.0.1-rc.1")]
    [DataRow("v8.0.1")]
    public void Parse_ShouldRetainExactVersions(string version)
    {
        var result = ChartVersionConstraint.Parse(version);

        Assert.AreEqual(version, result.ExactVersion);
    }

    [TestMethod]
    [DataRow("8.0.*", "8.0.10")]
    [DataRow(">8.0.0", "9.0.0")]
    [DataRow("~8.1.0", "8.1.1+build.2")]
    [DataRow("~8.0.0-0", "8.0.11-rc.10")]
    public void SelectHighest_ShouldOrderSemanticVersions(string constraint, string expected)
    {
        var result = ChartVersionConstraint.Parse(constraint).SelectHighest(
            [null, "", "latest", "v99.0.0", "09.0.0", "8.0.9", "8.0.10", "8.0.11-rc.2", "8.0.11-rc.10", "8.1.0", "8.1.1_build.2", "9.0.0"], constraint);

        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    public void SelectHighest_ShouldReportNoMatches()
    {
        var result = Assert.Throws<InvalidOperationException>(() => ChartVersionConstraint.Parse("8.0.*").SelectHighest(["latest", "9.0.0"], "8.0.*"));

        StringAssert.Contains(result.Message, "8.0.*");
    }

    [TestMethod]
    public void ToRegistryTag_ShouldMapBuildMetadata()
    {
        var result = ChartVersionConstraint.ToRegistryTag("8.0.1+build.2");

        Assert.AreEqual("8.0.1_build.2", result);
        Assert.AreEqual("8.0.1+build.2", ChartVersionConstraint.FromRegistryTag(result));
    }

    [TestMethod]
    [DataRow(">=8.0.0")]
    [DataRow("<=8.0.0")]
    [DataRow("!=8.0.0")]
    public void TryParse_ShouldRetainConstraintWithoutOciPrefix(string constraint)
    {
        var result = ChartReference.TryParse($"registry.example.com/charts/example:{constraint}", out var reference);

        Assert.IsTrue(result);
        Assert.IsNull(reference.Alias);
        Assert.AreEqual("registry.example.com", reference.Registry);
        Assert.AreEqual(constraint, reference.Tag);
    }
}
