using System;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using TeamInfluxDbShared.Contracts;
using TeamInfluxDbShared.Exceptions;
using TeamRabbitMQShared.Configuration;
using TeamRabbitMQShared.Models;
using TelemetryPersistenceWorker.Configuration;

namespace TelemetryPersistenceWorker.Services;

/// <summary>
/// Standalone background worker that consumes <c>sim.telemetry.#</c> messages from the durable
/// <c>q.sim.telemetry.influxdb</c> queue with manual acknowledgement and persists them to InfluxDB.
/// </summary>
public sealed class TelemetryPersistenceService : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IInfluxDbPersistence _persistence;
    private readonly PersistenceWorkerOptions _options;
    private readonly RabbitMqConfiguration _rabbitConfig;
    private readonly ILogger<TelemetryPersistenceService> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly SemaphoreSlim _processingLock = new(1, 1);

    private long _ackedCount;
    private long _invalidNackedCount;
    private long _failedRequeuedCount;

    public long AckedCount => Interlocked.Read(ref _ackedCount);
    public long InvalidNackedCount => Interlocked.Read(ref _invalidNackedCount);
    public long FailedRequeuedCount => Interlocked.Read(ref _failedRequeuedCount);

    [ActivatorUtilitiesConstructor]
    public TelemetryPersistenceService(
        IInfluxDbPersistence persistence,
        PersistenceWorkerOptions options,
        RabbitMqConfiguration rabbitConfig,
        ILogger<TelemetryPersistenceService> logger)
        : this(persistence, options, rabbitConfig, logger, null)
    {
    }

    public TelemetryPersistenceService(
        IInfluxDbPersistence persistence,
        PersistenceWorkerOptions options,
        RabbitMqConfiguration rabbitConfig,
        ILogger<TelemetryPersistenceService> logger,
        Func<TimeSpan, CancellationToken, Task>? delayAsync)
    {
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _rabbitConfig = rabbitConfig ?? throw new ArgumentNullException(nameof(rabbitConfig));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, ct));
    }

    public async Task<MessageProcessResult> ProcessDeliveryAsync(
        ulong deliveryTag,
        ReadOnlyMemory<byte> body,
        string routingKey,
        IMessageAcknowledger acknowledger,
        CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(acknowledger);

        if (stoppingToken.IsCancellationRequested)
        {
            await TryNackSafelyAsync(acknowledger, deliveryTag, requeue: true);
            return MessageProcessResult.Cancelled;
        }

        if (body.IsEmpty)
        {
            _logger.LogError(
                "Received empty telemetry payload (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}). Nacking without requeue.",
                deliveryTag,
                routingKey);
            await acknowledger.NackAsync(deliveryTag, requeue: false, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Increment(ref _invalidNackedCount);
            return MessageProcessResult.InvalidNacked;
        }

        DeviceTelemetryMessage? telemetry;
        try
        {
            var json = Encoding.UTF8.GetString(body.Span);
            telemetry = JsonSerializer.Deserialize<DeviceTelemetryMessage>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogError(
                ex,
                "Failed to deserialize telemetry JSON (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}). Nacking without requeue.",
                deliveryTag,
                routingKey);
            await acknowledger.NackAsync(deliveryTag, requeue: false, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Increment(ref _invalidNackedCount);
            return MessageProcessResult.InvalidNacked;
        }

        if (telemetry is null)
        {
            _logger.LogError(
                "Telemetry JSON deserialized to null (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}). Nacking without requeue.",
                deliveryTag,
                routingKey);
            await acknowledger.NackAsync(deliveryTag, requeue: false, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Increment(ref _invalidNackedCount);
            return MessageProcessResult.InvalidNacked;
        }

        try
        {
            using var drainCts = new CancellationTokenSource(_options.InFlightDrainTimeout);
            await _persistence.WriteTelemetryAsync(telemetry, _options.RunId, drainCts.Token).ConfigureAwait(false);
            await acknowledger.AckAsync(deliveryTag, CancellationToken.None).ConfigureAwait(false);

            var totalAcked = Interlocked.Increment(ref _ackedCount);
            _logger.LogDebug(
                "Persisted telemetry (DeviceId={DeviceId}, VirtualTime={VirtualTime}, Seq={Sequence}, Quality={Quality}, RunId={RunId}, TotalAcked={TotalAcked}).",
                telemetry.DeviceId,
                telemetry.VirtualTime,
                telemetry.SequenceNumber,
                telemetry.QualityStatus,
                _options.RunId,
                totalAcked);

            return MessageProcessResult.Acked;
        }
        catch (InvalidTelemetryException ex)
        {
            _logger.LogError(
                ex,
                "Invalid telemetry rejected by persistence validation (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}, DeviceId={DeviceId}, VirtualTime={VirtualTime}, RunId={RunId}). Nacking without requeue.",
                deliveryTag,
                routingKey,
                telemetry.DeviceId,
                telemetry.VirtualTime,
                _options.RunId);
            await acknowledger.NackAsync(deliveryTag, requeue: false, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Increment(ref _invalidNackedCount);
            return MessageProcessResult.InvalidNacked;
        }
        catch (ArgumentException ex)
        {
            _logger.LogError(
                ex,
                "Invalid telemetry argument rejected (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}, DeviceId={DeviceId}, VirtualTime={VirtualTime}, RunId={RunId}). Nacking without requeue.",
                deliveryTag,
                routingKey,
                telemetry.DeviceId,
                telemetry.VirtualTime,
                _options.RunId);
            await acknowledger.NackAsync(deliveryTag, requeue: false, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Increment(ref _invalidNackedCount);
            return MessageProcessResult.InvalidNacked;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "InfluxDB persistence failed after internal retries (DeliveryTag={DeliveryTag}, RoutingKey={RoutingKey}, DeviceId={DeviceId}, VirtualTime={VirtualTime}, RunId={RunId}). Nacking with requeue and cooling down for {CooldownSeconds}s.",
                deliveryTag,
                routingKey,
                telemetry.DeviceId,
                telemetry.VirtualTime,
                _options.RunId,
                _options.WriteFailureCooldown.TotalSeconds);

            await TryNackSafelyAsync(acknowledger, deliveryTag, requeue: true).ConfigureAwait(false);
            Interlocked.Increment(ref _failedRequeuedCount);

            if (!stoppingToken.IsCancellationRequested && _options.WriteFailureCooldown > TimeSpan.Zero)
            {
                try
                {
                    await _delayAsync(_options.WriteFailureCooldown, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                }
            }

            return MessageProcessResult.FailedRequeued;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Starting TelemetryPersistenceService: RunId={RunId} (source={RunIdSource}), RabbitMQ={Host}:{Port}, Exchange={Exchange}, Queue={Queue}, Topic={Topic}, MaxLength={MaxLength}, Overflow={Overflow}, Prefetch={Prefetch}.",
            _options.RunId,
            _options.RunIdSource,
            _rabbitConfig.HostName,
            _rabbitConfig.Port,
            _rabbitConfig.ExchangeName,
            _options.QueueName,
            _options.TelemetryTopicPattern,
            _options.QueueMaxLength,
            _options.QueueOverflowBehavior,
            _options.PrefetchCount);

        try
        {
            var healthy = await _persistence.CheckHealthAsync(stoppingToken).ConfigureAwait(false);
            if (healthy)
            {
                _logger.LogInformation("Initial InfluxDB health check passed.");
            }
            else
            {
                _logger.LogWarning("Initial InfluxDB health check reported unreachable; worker will still consume and requeue on write failures.");
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Initial InfluxDB health check threw an exception; continuing startup.");
        }

        var factory = new ConnectionFactory
        {
            HostName = _rabbitConfig.HostName,
            Port = _rabbitConfig.Port,
            UserName = _rabbitConfig.UserName,
            Password = _rabbitConfig.Password,
            VirtualHost = _rabbitConfig.VirtualHost,
            AutomaticRecoveryEnabled = false,
            ConsumerDispatchConcurrency = 1
        };

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;
            string? consumerTag = null;

            try
            {
                connection = await factory.CreateConnectionAsync(stoppingToken).ConfigureAwait(false);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken).ConfigureAwait(false);

                await channel.ExchangeDeclareAsync(
                    exchange: _rabbitConfig.ExchangeName,
                    type: _rabbitConfig.ExchangeType,
                    durable: true,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                await channel.QueueDeclareAsync(
                    queue: _options.QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: _options.BuildQueueArguments(),
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                await channel.QueueBindAsync(
                    queue: _options.QueueName,
                    exchange: _rabbitConfig.ExchangeName,
                    routingKey: _options.TelemetryTopicPattern,
                    arguments: null,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                await channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: _options.PrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                var disconnectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, _) =>
                {
                    disconnectedTcs.TrySetResult();
                    return Task.CompletedTask;
                };
                channel.ChannelShutdownAsync += (_, _) =>
                {
                    disconnectedTcs.TrySetResult();
                    return Task.CompletedTask;
                };

                var acknowledger = new RabbitMqChannelAcknowledger(channel);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    var bodyCopy = ea.Body.ToArray();
                    await _processingLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try
                    {
                        await ProcessDeliveryAsync(ea.DeliveryTag, bodyCopy, ea.RoutingKey, acknowledger, stoppingToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(
                            ex,
                            "Unhandled error while processing delivery {DeliveryTag} on {RoutingKey}.",
                            ea.DeliveryTag,
                            ea.RoutingKey);
                    }
                    finally
                    {
                        _processingLock.Release();
                    }
                };

                consumerTag = await channel.BasicConsumeAsync(
                    queue: _options.QueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "Subscribed to queue '{Queue}' (exchange '{Exchange}', topic '{Topic}', prefetch={Prefetch}, autoAck=false). Waiting for telemetry...",
                    _options.QueueName,
                    _rabbitConfig.ExchangeName,
                    _options.TelemetryTopicPattern,
                    _options.PrefetchCount);

                await Task.WhenAny(disconnectedTcs.Task, Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken))
                    .ConfigureAwait(false);

                if (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning("RabbitMQ connection or channel closed unexpectedly. Reconnecting...");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "RabbitMQ consumer error (Host={Host}:{Port}). Retrying in {DelaySeconds}s...",
                    _rabbitConfig.HostName,
                    _rabbitConfig.Port,
                    _options.BrokerReconnectDelay.TotalSeconds);
            }
            finally
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogInformation("Shutdown signal received (Ctrl+C / SIGTERM). Cancelling RabbitMQ consumer and draining in-flight message...");
                }

                await CleanupChannelAndConnectionAsync(channel, connection, consumerTag).ConfigureAwait(false);
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _delayAsync(_options.BrokerReconnectDelay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        _logger.LogInformation(
            "TelemetryPersistenceService stopped cleanly. RunId={RunId}, Acked={Acked}, InvalidNacked={InvalidNacked}, FailedRequeued={FailedRequeued}.",
            _options.RunId,
            AckedCount,
            InvalidNackedCount,
            FailedRequeuedCount);
    }

    private async Task CleanupChannelAndConnectionAsync(IChannel? channel, IConnection? connection, string? consumerTag)
    {
        if (channel is not null && !string.IsNullOrWhiteSpace(consumerTag) && channel.IsOpen)
        {
            try
            {
                await channel.BasicCancelAsync(consumerTag, noWait: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var acquired = false;
        try
        {
            acquired = await _processingLock.WaitAsync(_options.InFlightDrainTimeout).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            if (acquired)
            {
                _processingLock.Release();
            }
        }

        if (channel is not null)
        {
            try
            {
                await channel.CloseAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            try
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (connection is not null)
        {
            try
            {
                await connection.CloseAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            try
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task TryNackSafelyAsync(IMessageAcknowledger acknowledger, ulong deliveryTag, bool requeue)
    {
        try
        {
            await acknowledger.NackAsync(deliveryTag, requeue, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}

