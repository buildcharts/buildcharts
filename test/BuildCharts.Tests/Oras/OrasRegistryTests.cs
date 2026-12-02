using AutoFixture;
using BuildCharts.Tool.Chart;
using BuildCharts.Tool.Oras;
using System.Net;
using System.Text;

namespace BuildCharts.Tests.Oras;

[TestClass]
public class OrasRegistryTests : TestBase
{
    private List<Uri> _requests;
    private Func<HttpRequestMessage, HttpResponseMessage> _respond;
    private OrasClient Sut => Fixture.Freeze<OrasClient>();

    [TestInitialize]
    public void TestInitialize()
    {
        _requests = [];
        _respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"schemaVersion\":2,\"mediaType\":\"application/vnd.oci.image.manifest.v1+json\",\"config\":{\"mediaType\":\"application/vnd.cncf.helm.config.v1+json\",\"digest\":\"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"size\":0},\"layers\":[]}", Encoding.UTF8, "application/vnd.oci.image.manifest.v1+json"),
        };
        Fixture.Inject(new HttpClient(new RegistryHandler(request =>
        {
            _requests.Add(request.RequestUri);
            var response = _respond(request);
            response.RequestMessage = request;
            return response;
        })));
    }

    [TestMethod]
    public async Task GetManifestDigestAsync_ShouldMapBuildMetadata()
    {
        ChartReference.TryParse("oci://registry.example.com/charts/example:8.1.0+build.2", out var reference);

        var result = await Sut.GetManifestDigestAsync(reference);

        StringAssert.StartsWith(result, "sha256:");
        Assert.AreEqual("/v2/charts/example/manifests/8.1.0_build.2", _requests.Single().AbsolutePath);
    }

    [TestMethod]
    public async Task ListTagsAsync_ShouldFollowRegistryPagination()
    {
        _respond = request =>
        {
            var secondPage = request.RequestUri.Query.Contains("last=8.0.9");
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(secondPage
                    ? "{\"name\":\"charts/example\",\"tags\":[\"8.0.10_build.2\",\"8.1.0-rc.1\"]}"
                    : "{\"name\":\"charts/example\",\"tags\":[\"latest\",\"8.0.9\"]}"),
            };
            if (!secondPage)
            {
                response.Headers.TryAddWithoutValidation("Link", "</v2/charts/example/tags/list?last=8.0.9&n=2>; rel=\"next\"");
            }

            return response;
        };
        ChartReference.TryParse("oci://registry.example.com/charts/example:8.0.*", out var reference);

        var tags = await Sut.ListTagsAsync(reference);
        var result = ChartVersionConstraint.Parse("8.0.*").SelectHighest(tags, "8.0.*");

        Assert.AreEqual("8.0.10+build.2", result);
        Assert.HasCount(2, _requests);
        Assert.AreEqual("/v2/charts/example/tags/list", _requests[0].AbsolutePath);
        Assert.AreEqual("?last=8.0.9&n=2", _requests[1].Query);
    }

    [TestMethod]
    public async Task ListTagsAsync_ShouldHandleEmptyRepository()
    {
        _respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"name\":\"charts/example\",\"tags\":null}") };
        ChartReference.TryParse("oci://registry.example.com/charts/example:*", out var reference);

        var result = await Sut.ListTagsAsync(reference);

        Assert.IsEmpty(result);
        Assert.HasCount(1, _requests);
    }

    private sealed class RegistryHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
