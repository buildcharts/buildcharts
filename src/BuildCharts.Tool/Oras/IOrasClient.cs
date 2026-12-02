using BuildCharts.Tool.Chart;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BuildCharts.Tool.Oras;

public interface IOrasClient
{
    Task<IReadOnlyList<string>> ListTagsAsync(ChartReference chartReference, CancellationToken ct = default);
    Task<string> Pull(string reference, bool untar, string untarDir, string outputDir, CancellationToken ct = default);
    Task<string> GetManifestDigestAsync(ChartReference chartReference, CancellationToken ct = default);
}