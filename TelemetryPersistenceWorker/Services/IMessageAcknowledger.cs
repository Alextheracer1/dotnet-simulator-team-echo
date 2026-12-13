using System.Threading;
using System.Threading.Tasks;
using RabbitMQ.Client;

namespace TelemetryPersistenceWorker.Services;

/// <summary>
/// Abstraction over RabbitMQ delivery acknowledgement so message-processing logic
/// can be verified deterministically without a live broker.
/// </summary>
public interface IMessageAcknowledger
{
    ValueTask AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default);
    ValueTask NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default);
}

public sealed class RabbitMqChannelAcknowledger(IChannel channel) : IMessageAcknowledger
{
    public ValueTask AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default)
        => channel.BasicAckAsync(deliveryTag: deliveryTag, multiple: false, cancellationToken: cancellationToken);

    public ValueTask NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        => channel.BasicNackAsync(deliveryTag: deliveryTag, multiple: false, requeue: requeue, cancellationToken: cancellationToken);
}

public enum MessageProcessResult
{
    Acked,
    InvalidNacked,
    FailedRequeued,
    Cancelled
}

