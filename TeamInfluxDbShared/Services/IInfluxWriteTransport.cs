using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using InfluxDB.Client.Writes;

namespace TeamInfluxDbShared.Services;

/// <summary>
/// Abstraction over the InfluxDB write/ping transport to enable deterministic unit testing.
/// </summary>
public interface IInfluxWriteTransport : IDisposable
{
    Task WritePointsAsync(
        IReadOnlyList<PointData> points,
        string bucket,
        string organization,
        CancellationToken cancellationToken = default);

    Task<bool> PingAsync(CancellationToken cancellationToken = default);
}
