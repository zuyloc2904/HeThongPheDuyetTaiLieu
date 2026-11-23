using Microsoft.EntityFrameworkCore;
using NotificationService.Api.Consumers;
using NotificationService.Api.Data;
using NotificationService.Api.Hubs;

var builder = WebApplication.CreateBuilder(args);

// 1. Đăng ký DbContext
builder.Services.AddDbContext<NotificationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// 2. Đăng ký SignalR & CORS (để Web Client ở tuần 5 kết nối được)
builder.Services.AddSignalR();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowClient", policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

// 3. Đăng ký RabbitMQ Consumer chạy ngầm
builder.Services.AddHostedService<DocumentEventConsumer>();

var app = builder.Build();

app.UseCors("AllowClient");

// Endpoint kiểm tra sức khỏe service
app.MapGet("/health", () => Results.Ok(new { Service = "NotificationService", Status = "Healthy" }));

// Lấy danh sách thông báo theo người nhận
app.MapGet("/notifications", async (string recipient, NotificationDbContext db) =>
{
    var items = await db.Notifications
        .Where(n => n.Recipient == recipient)
        .OrderByDescending(n => n.CreatedAt)
        .Take(50)
        .ToListAsync();

    return Results.Ok(items);
});

// Đánh dấu đã đọc thông báo
app.MapPost("/notifications/{id:guid}/read", async (Guid id, NotificationDbContext db) =>
{
    var notif = await db.Notifications.FindAsync(id);
    if (notif is null) return Results.NotFound();

    notif.IsRead = true;
    await db.SaveChangesAsync();
    return Results.Ok(notif);
});

// Map SignalR Hub
app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();