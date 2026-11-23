using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using NotificationService.Api.Data;
using NotificationService.Api.Events;
using NotificationService.Api.Hubs;
using NotificationService.Api.Models;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Api.Consumers;

public class DocumentEventConsumer(
    IServiceScopeFactory scopeFactory,
    IHubContext<NotificationHub> hubContext,
    IConfiguration configuration,
    ILogger<DocumentEventConsumer> logger) : BackgroundService
{
    private IConnection? _connection;
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = configuration["RabbitMQ:HostName"] ?? "localhost",
            Port = int.Parse(configuration["RabbitMQ:Port"] ?? "5672"),
            UserName = configuration["RabbitMQ:UserName"] ?? "admin",
            Password = configuration["RabbitMQ:Password"] ?? "RabbitStrong@123"
        };

        var exchangeName = configuration["RabbitMQ:ExchangeName"] ?? "document.events";
        var queueName = configuration["RabbitMQ:QueueName"] ?? "notification.document.queue";

        // Vòng lặp retry kết nối nếu RabbitMQ chưa khởi động xong trong Docker
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _connection = await factory.CreateConnectionAsync(stoppingToken);
                _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await _channel.ExchangeDeclareAsync(exchangeName, ExchangeType.Fanout, durable: true, cancellationToken: stoppingToken);
                await _channel.QueueDeclareAsync(queueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
                await _channel.QueueBindAsync(queueName, exchangeName, routingKey: string.Empty, cancellationToken: stoppingToken);

                logger.LogInformation("[NotificationService] Đã kết nối RabbitMQ và lắng nghe tại queue '{QueueName}'", queueName);
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[NotificationService] Chưa kết nối được RabbitMQ, thử lại sau 5 giây...");
                await Task.Delay(5000, stoppingToken);
            }
        }

        if (_channel is null) return;

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            try
            {
                var json = Encoding.UTF8.GetString(ea.Body.ToArray());
                logger.LogInformation("[NotificationService] Nhận sự kiện từ RabbitMQ: {Payload}", json);

                var evt = JsonSerializer.Deserialize<DocumentStatusChangedEvent>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (evt is not null)
                {
                    await ProcessEventAsync(evt, stoppingToken);
                }

                // Xác nhận đã xử lý xong message để RabbitMQ xóa khỏi hàng đợi
                await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[NotificationService] Lỗi khi xử lý message từ RabbitMQ");
                // Đẩy lại vào queue để thử lại thay vì làm mất tin nhắn
                await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
            }
        };

        await _channel.BasicConsumeAsync(queueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task ProcessEventAsync(DocumentStatusChangedEvent evt, CancellationToken ct)
    {
        // Xác định người nhận và nội dung thông báo theo trạng thái
        var (recipient, message) = evt.Status switch
        {
            "Submitted" => (evt.Approver ?? "admin", $"Tài liệu '{evt.Title}' đã được {evt.CreatedBy} gửi chờ bạn phê duyệt."),
            "Approved"  => (evt.CreatedBy, $"Tài liệu '{evt.Title}' của bạn đã được {evt.Approver} phê duyệt."),
            "Rejected"  => (evt.CreatedBy, $"Tài liệu '{evt.Title}' bị {evt.Approver} từ chối. Lý do: {evt.Comment ?? "Không có"}"),
            _           => (evt.CreatedBy, $"Tài liệu '{evt.Title}' chuyển sang trạng thái {evt.Status}.")
        };

        var notification = new Notification
        {
            DocumentId = evt.DocumentId,
            Recipient = recipient,
            Message = message,
            EventType = $"Document{evt.Status}",
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        };

        // 1. Lưu lịch sử thông báo xuống Database
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        db.Notifications.Add(notification);
        await db.SaveChangesAsync(ct);

        // 2. Đẩy thông báo real-time tới Client qua SignalR
        await hubContext.Clients
            .Group(recipient.Trim().ToLowerInvariant())
            .SendAsync("ReceiveNotification", notification, ct);

        logger.LogInformation("[NotificationService] Đã lưu DB & gửi SignalR tới '{Recipient}': {Message}", recipient, message);
    }

    public override void Dispose()
    {
        _channel?.Dispose();
        _connection?.Dispose();
        base.Dispose();
    }
}