using System.Text;
using System.Text.Json;
using DocumentService.Api.DTOs;
using DocumentService.Core.Models;
using DocumentService.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);

// Kết nối SQL Server
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection")
    )
);

// Đăng ký RabbitMQ Publisher
builder.Services.AddSingleton<DocumentEventPublisher>();

// Bật CORS cho Web Client tuần 5
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowClient", policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddOpenApi();

var app = builder.Build();

// Swagger UI
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Trang chủ
app.MapGet("/", () =>
{
    return Results.Ok(new
    {
        system = "Document Approval System",
        service = "Document API",
        status = "Running",
        version = "1.0"
    });
});

// Health check API
app.MapGet("/health", () =>
{
    return Results.Ok(new
    {
        status = "Healthy",
        service = "Document API",
        time = DateTime.UtcNow
    });
});

// Kiểm tra kết nối database
app.MapGet("/health/db", async (AppDbContext db) =>
{
    var connected = await db.Database.CanConnectAsync();

    if (connected)
    {
        return Results.Ok(new
        {
            status = "Connected",
            database = "DocumentApprovalDB"
        });
    }

    return Results.Problem("Cannot connect to SQL Server");
});

// CREATE DOCUMENT
app.MapPost("/documents", async (
    CreateDocumentRequest request,
    AppDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(request.Title))
    {
        return Results.BadRequest(new { message = "Title is required" });
    }

    if (request.Title.Trim().Length > 200)
    {
        return Results.BadRequest(new { message = "Title cannot exceed 200 characters" });
    }

    if (string.IsNullOrWhiteSpace(request.CreatedBy))
    {
        return Results.BadRequest(new { message = "CreatedBy is required" });
    }

    if (request.CreatedBy.Trim().Length > 100)
    {
        return Results.BadRequest(new { message = "CreatedBy cannot exceed 100 characters" });
    }

    var document = new Document
    {
        Id = Guid.NewGuid(),
        Title = request.Title.Trim(),
        Content = request.Content,
        CreatedBy = request.CreatedBy.Trim(),
        Approver = request.Approver?.Trim(),
        Status = "Draft",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    db.Documents.Add(document);
    await db.SaveChangesAsync();

    return Results.Created($"/documents/{document.Id}", document);
});

// READ ALL DOCUMENTS
app.MapGet("/documents", async (AppDbContext db) =>
{
    var documents = await db.Documents
        .AsNoTracking()
        .OrderByDescending(x => x.CreatedAt)
        .ToListAsync();

    return Results.Ok(documents);
});

// READ DOCUMENT BY ID
app.MapGet("/documents/{id:guid}", async (
    Guid id,
    AppDbContext db) =>
{
    var document = await db.Documents
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    return Results.Ok(document);
});

// UPDATE DOCUMENT
app.MapPut("/documents/{id:guid}", async (
    Guid id,
    UpdateDocumentRequest request,
    AppDbContext db) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    if (document.Status != "Draft")
    {
        return Results.Conflict(new { message = "Only Draft documents can be updated" });
    }

    if (string.IsNullOrWhiteSpace(request.Title))
    {
        return Results.BadRequest(new { message = "Title is required" });
    }

    if (request.Title.Trim().Length > 200)
    {
        return Results.BadRequest(new { message = "Title cannot exceed 200 characters" });
    }

    document.Title = request.Title.Trim();
    document.Content = request.Content;
    document.Approver = request.Approver?.Trim();
    document.UpdatedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(document);
});

// DELETE DOCUMENT
app.MapDelete("/documents/{id:guid}", async (
    Guid id,
    AppDbContext db) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    if (document.Status != "Draft")
    {
        return Results.Conflict(new { message = "Only Draft documents can be deleted" });
    }

    var hasHistory = await db.ApprovalHistories.AnyAsync(x => x.DocumentId == id);
    var hasNotifications = await db.Notifications.AnyAsync(x => x.DocumentId == id);

    if (hasHistory || hasNotifications)
    {
        return Results.Conflict(new { message = "Document has related records and cannot be deleted" });
    }

    db.Documents.Remove(document);
    await db.SaveChangesAsync();

    return Results.NoContent();
});

// SUBMIT DOCUMENT FOR APPROVAL
app.MapPost("/documents/{id:guid}/submit", async (
    Guid id,
    AppDbContext db,
    DocumentEventPublisher publisher) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    if (document.Status != "Draft")
    {
        return Results.Conflict(new { message = "Only Draft documents can be submitted" });
    }

    if (string.IsNullOrWhiteSpace(document.Approver))
    {
        return Results.BadRequest(new { message = "Approver is required before submission" });
    }

    document.Status = "Submitted";
    document.UpdatedAt = DateTime.UtcNow;

    db.ApprovalHistories.Add(new ApprovalHistory
    {
        Id = Guid.NewGuid(),
        DocumentId = document.Id,
        Action = "Submitted",
        Actor = document.CreatedBy,
        Comment = "Document submitted for approval",
        CreatedAt = DateTime.UtcNow
    });

    await db.SaveChangesAsync();

    // Bắn sự kiện sang RabbitMQ cho NotificationService
    await publisher.PublishAsync(new
    {
        EventType = "DocumentSubmitted",
        DocumentId = document.Id,
        Title = document.Title,
        CreatedBy = document.CreatedBy,
        Approver = document.Approver,
        Actor = document.CreatedBy,
        Recipient = document.Approver,
        Status = document.Status,
        Comment = "Document submitted for approval",
        OccurredAt = DateTime.UtcNow
    });

    return Results.Ok(new
    {
        message = "Document submitted successfully",
        documentId = document.Id,
        status = document.Status,
        approver = document.Approver
    });
});

// APPROVE DOCUMENT
app.MapPost("/documents/{id:guid}/approve", async (
    Guid id,
    ApprovalActionRequest request,
    AppDbContext db,
    DocumentEventPublisher publisher) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    if (document.Status != "Submitted")
    {
        return Results.Conflict(new { message = "Only Submitted documents can be approved" });
    }

    if (string.IsNullOrWhiteSpace(request.Actor))
    {
        return Results.BadRequest(new { message = "Actor is required" });
    }

    if (!string.Equals(
        document.Approver?.Trim(),
        request.Actor.Trim(),
        StringComparison.OrdinalIgnoreCase))
    {
        return Results.Json(
            new { message = "You are not the assigned approver" },
            statusCode: StatusCodes.Status403Forbidden
        );
    }

    if (request.Comment?.Length > 1000)
    {
        return Results.BadRequest(new { message = "Comment cannot exceed 1000 characters" });
    }

    document.Status = "Approved";
    document.UpdatedAt = DateTime.UtcNow;

    db.ApprovalHistories.Add(new ApprovalHistory
    {
        Id = Guid.NewGuid(),
        DocumentId = document.Id,
        Action = "Approved",
        Actor = request.Actor.Trim(),
        Comment = request.Comment?.Trim(),
        CreatedAt = DateTime.UtcNow
    });

    await db.SaveChangesAsync();

    // Bắn sự kiện sang RabbitMQ cho NotificationService
    await publisher.PublishAsync(new
    {
        EventType = "DocumentApproved",
        DocumentId = document.Id,
        Title = document.Title,
        CreatedBy = document.CreatedBy,
        Approver = document.Approver,
        Actor = request.Actor.Trim(),
        Recipient = document.CreatedBy,
        Status = document.Status,
        Comment = request.Comment?.Trim(),
        OccurredAt = DateTime.UtcNow
    });

    return Results.Ok(new
    {
        message = "Document approved successfully",
        documentId = document.Id,
        status = document.Status,
        approvedBy = request.Actor
    });
});

// REJECT DOCUMENT
app.MapPost("/documents/{id:guid}/reject", async (
    Guid id,
    ApprovalActionRequest request,
    AppDbContext db,
    DocumentEventPublisher publisher) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    if (document.Status != "Submitted")
    {
        return Results.Conflict(new { message = "Only Submitted documents can be rejected" });
    }

    if (string.IsNullOrWhiteSpace(request.Actor))
    {
        return Results.BadRequest(new { message = "Actor is required" });
    }

    if (!string.Equals(
        document.Approver?.Trim(),
        request.Actor.Trim(),
        StringComparison.OrdinalIgnoreCase))
    {
        return Results.Json(
            new { message = "You are not the assigned approver" },
            statusCode: StatusCodes.Status403Forbidden
        );
    }

    if (string.IsNullOrWhiteSpace(request.Comment))
    {
        return Results.BadRequest(new { message = "Rejection reason is required" });
    }

    if (request.Comment.Trim().Length > 1000)
    {
        return Results.BadRequest(new { message = "Comment cannot exceed 1000 characters" });
    }

    document.Status = "Rejected";
    document.UpdatedAt = DateTime.UtcNow;

    db.ApprovalHistories.Add(new ApprovalHistory
    {
        Id = Guid.NewGuid(),
        DocumentId = document.Id,
        Action = "Rejected",
        Actor = request.Actor.Trim(),
        Comment = request.Comment.Trim(),
        CreatedAt = DateTime.UtcNow
    });

    await db.SaveChangesAsync();

    // Bắn sự kiện sang RabbitMQ cho NotificationService
    await publisher.PublishAsync(new
    {
        EventType = "DocumentRejected",
        DocumentId = document.Id,
        Title = document.Title,
        CreatedBy = document.CreatedBy,
        Approver = document.Approver,
        Actor = request.Actor.Trim(),
        Recipient = document.CreatedBy,
        Status = document.Status,
        Comment = request.Comment.Trim(),
        OccurredAt = DateTime.UtcNow
    });

    return Results.Ok(new
    {
        message = "Document rejected successfully",
        documentId = document.Id,
        status = document.Status,
        rejectedBy = request.Actor,
        reason = request.Comment
    });
});

// GET APPROVAL HISTORY
app.MapGet("/documents/{id:guid}/history", async (
    Guid id,
    AppDbContext db) =>
{
    var documentExists = await db.Documents.AnyAsync(x => x.Id == id);

    if (!documentExists)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    var histories = await db.ApprovalHistories
        .AsNoTracking()
        .Where(x => x.DocumentId == id)
        .OrderBy(x => x.CreatedAt)
        .Select(x => new
        {
            x.Id,
            x.DocumentId,
            x.Action,
            x.Actor,
            x.Comment,
            x.CreatedAt
        })
        .ToListAsync();

    return Results.Ok(histories);
});

app.Run();

// Class gửi sự kiện sang RabbitMQ
public class DocumentEventPublisher(IConfiguration configuration, ILogger<DocumentEventPublisher> logger)
{
    public async Task PublishAsync<T>(T message)
    {
        try
        {
            var factory = new ConnectionFactory
            {
                HostName = configuration["RabbitMQ:HostName"] ?? "localhost",
                Port = int.Parse(configuration["RabbitMQ:Port"] ?? "5672"),
                UserName = configuration["RabbitMQ:UserName"] ?? "admin",
                Password = configuration["RabbitMQ:Password"] ?? "RabbitStrong@123"
            };

            var exchangeName = configuration["RabbitMQ:ExchangeName"] ?? "document.events";

            await using var connection = await factory.CreateConnectionAsync();
            await using var channel = await connection.CreateChannelAsync();

            await channel.ExchangeDeclareAsync(exchangeName, ExchangeType.Fanout, durable: true);

            var json = JsonSerializer.Serialize(message);
            var body = Encoding.UTF8.GetBytes(json);

            await channel.BasicPublishAsync(
                exchange: exchangeName,
                routingKey: string.Empty,
                body: body);

            logger.LogInformation("[DocumentService] Đã gửi sự kiện lên RabbitMQ: {Message}", json);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[DocumentService] Lỗi khi gửi sự kiện lên RabbitMQ");
        }
    }
}