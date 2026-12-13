using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InfluxDB.Client;
using InfluxDB.Client.Writes;
using TeamInfluxDbShared.Configuration;

namespace TeamInfluxDbShared.Services;

/// <summary>
/// Default <see cref="IInfluxWriteTransport"/> backed by <see cref="InfluxDBClient"/>.
/// </summary>
public sealed class InfluxDbWriteTransport : IInfluxWriteTransport
{
    private readonly InfluxDBClient _client;

    public InfluxDbWriteTransport(InfluxDbOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var clientOptions = new InfluxDBClientOptions(options.Url)
        {
            Token = options.Token,
            Org = options.Organization,
            Bucket = options.Bucket,
            Timeout = TimeSpan.FromMilliseconds(options.WriteTimeoutMs)
        };

        _client = new InfluxDBClient(clientOptions);
    }

    public async Task WritePointsAsync(
        IReadOnlyList<PointData> points,
        string bucket,
        string organization,
        CancellationToken cancellationToken = default)
    {
        var writeApi = _client.GetWriteApiAsync();
        await writeApi.WritePointsAsync(points.ToList(), bucket, organization, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        return await _client.PingAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}
