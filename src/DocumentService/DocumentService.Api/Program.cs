using System.Text;
using System.Text.Json;
using DocumentService.Api.DTOs;
using DocumentService.Core.Models;
using DocumentService.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Kết nối SQL Server
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection")
    )
);

// Đăng ký RabbitMQ Publisher
builder.Services.AddSingleton<DocumentEventPublisher>();

// Bật CORS cho Web Client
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

// Cấu hình JWT Authentication
var jwtSection = builder.Configuration.GetSection("Jwt");
var jwtKey = jwtSection["Key"]!;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSection["Issuer"],
            ValidAudience = jwtSection["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
        };
    });

// Cấu hình Authorization Policies theo từng quyền (permission)
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("doc.create",  p => p.RequireClaim("permission", "doc.create"));
    options.AddPolicy("doc.submit",  p => p.RequireClaim("permission", "doc.submit"));
    options.AddPolicy("doc.approve", p => p.RequireClaim("permission", "doc.approve"));
    options.AddPolicy("doc.reject",  p => p.RequireClaim("permission", "doc.reject"));
    options.AddPolicy("doc.delete",  p => p.RequireClaim("permission", "doc.delete"));
});

var app = builder.Build();

// Middleware (Phải đúng thứ tự: CORS -> Authentication -> Authorization)
app.UseCors("AllowClient");
app.UseAuthentication();
app.UseAuthorization();

// Swagger UI
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Danh sách tài khoản mẫu và quyền riêng biệt
// admin: xem tất cả, duyệt, từ chối, xóa
// quanly01: xem tài liệu được giao, duyệt, từ chối
// nhanvien01: xem tài liệu của mình, tạo, trình duyệt
var users = new List<(string Username, string Password, string Role, string[] Permissions)>
{
    ("admin", "123456", "Admin", new[] {
        "doc.view_all", "doc.approve", "doc.reject", "doc.delete"
    }),
    ("nhanvien01", "123456", "Employee", new[] {
        "doc.view_own", "doc.create", "doc.submit"
    }),
    ("quanly01", "123456", "Manager", new[] {
        "doc.view_assigned", "doc.approve", "doc.reject"
    })
};

// LOGIN (JWT)
app.MapPost("/auth/login", (LoginRequest req, IConfiguration config) =>
{
    var user = users.FirstOrDefault(u =>
        u.Username.Equals(req.Username, StringComparison.OrdinalIgnoreCase) &&
        u.Password == req.Password);

    if (user.Username is null)
        return Results.Json(new { message = "Sai tài khoản hoặc mật khẩu!" }, statusCode: 401);

    var claims = new List<Claim>
    {
        new(ClaimTypes.Name, user.Username),
        new(ClaimTypes.Role, user.Role)
    };
    foreach (var perm in user.Permissions)
    {
        claims.Add(new Claim("permission", perm));
    }

    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Key"]!));
    var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

    var token = new JwtSecurityToken(
        issuer: config["Jwt:Issuer"],
        audience: config["Jwt:Audience"],
        claims: claims,
        expires: DateTime.UtcNow.AddHours(2),
        signingCredentials: creds
    );

    return Results.Ok(new
    {
        accessToken = new JwtSecurityTokenHandler().WriteToken(token),
        username = user.Username,
        role = user.Role,
        permissions = user.Permissions
    });
});

// LẤY DANH SÁCH NGƯỜI DUYỆT (CHỈ MANAGER)
app.MapGet("/users/approvers", () =>
{
    var approvers = users
        .Where(u => u.Role == "Manager")
        .Select(u => new { username = u.Username, role = u.Role })
        .ToList();

    return Results.Ok(approvers);
}).RequireAuthorization();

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

// CREATE DOCUMENT (Chỉ tài khoản có quyền doc.create - nhanvien01)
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

    if (string.IsNullOrWhiteSpace(request.Approver))
    {
        return Results.BadRequest(new { message = "Vui lòng chọn người phê duyệt (Quản lý)!" });
    }

    var isManager = users.Any(u =>
        u.Role == "Manager" &&
        u.Username.Equals(request.Approver.Trim(), StringComparison.OrdinalIgnoreCase));

    if (!isManager)
    {
        return Results.BadRequest(new { message = "Người phê duyệt bắt buộc phải là tài khoản Quản lý (Manager)!" });
    }

    var document = new Document
    {
        Id = Guid.NewGuid(),
        Title = request.Title.Trim(),
        Content = request.Content,
        CreatedBy = request.CreatedBy.Trim(),
        Approver = request.Approver.Trim(),
        Status = "Draft",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    db.Documents.Add(document);
    await db.SaveChangesAsync();

    return Results.Created($"/documents/{document.Id}", document);
}).RequireAuthorization("doc.create");

// READ DOCUMENTS (Lọc theo quyền của user đăng nhập)
app.MapGet("/documents", async (ClaimsPrincipal user, AppDbContext db) =>
{
    var username = user.Identity?.Name ?? "";
    var hasViewAll = user.HasClaim("permission", "doc.view_all");
    var hasViewAssigned = user.HasClaim("permission", "doc.view_assigned");

    var query = db.Documents.AsNoTracking().AsQueryable();

    if (hasViewAssigned && !hasViewAll)
    {
        // quanly01 chỉ xem tài liệu được giao duyệt
        query = query.Where(d => d.Approver == username);
    }
    else if (!hasViewAll)
    {
        // nhanvien01 chỉ xem tài liệu do mình tạo
        query = query.Where(d => d.CreatedBy == username);
    }

    var documents = await query
        .OrderByDescending(x => x.CreatedAt)
        .ToListAsync();

    return Results.Ok(documents);
}).RequireAuthorization();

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
}).RequireAuthorization();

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

    if (string.IsNullOrWhiteSpace(request.Approver))
    {
        return Results.BadRequest(new { message = "Vui lòng chọn người phê duyệt (Quản lý)!" });
    }

    var isManager = users.Any(u =>
        u.Role == "Manager" &&
        u.Username.Equals(request.Approver.Trim(), StringComparison.OrdinalIgnoreCase));

    if (!isManager)
    {
        return Results.BadRequest(new { message = "Người phê duyệt bắt buộc phải là tài khoản Quản lý (Manager)!" });
    }

    document.Title = request.Title.Trim();
    document.Content = request.Content;
    document.Approver = request.Approver.Trim();
    document.UpdatedAt = DateTime.UtcNow;

    await db.SaveChangesAsync();

    return Results.Ok(document);
}).RequireAuthorization("doc.create");

// DELETE DOCUMENT (Admin xóa được ở mọi trạng thái)
app.MapDelete("/documents/{id:guid}", async (
    Guid id,
    AppDbContext db) =>
{
    var document = await db.Documents.FirstOrDefaultAsync(x => x.Id == id);

    if (document == null)
    {
        return Results.NotFound(new { message = "Document not found" });
    }

    // Xóa các bản ghi liên quan trước để tránh lỗi khóa ngoại (Foreign Key)
    var histories = await db.ApprovalHistories
        .Where(x => x.DocumentId == id)
        .ToListAsync();
    if (histories.Count > 0)
    {
        db.ApprovalHistories.RemoveRange(histories);
    }

    var notifications = await db.Notifications
        .Where(x => x.DocumentId == id)
        .ToListAsync();
    if (notifications.Count > 0)
    {
        db.Notifications.RemoveRange(notifications);
    }

    db.Documents.Remove(document);
    await db.SaveChangesAsync();

    return Results.NoContent();
}).RequireAuthorization("doc.delete");

// SUBMIT DOCUMENT FOR APPROVAL (Chỉ tài khoản có quyền doc.submit - nhanvien01)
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
}).RequireAuthorization("doc.submit");

// APPROVE DOCUMENT (Admin hoặc Manager được giao duyệt)
app.MapPost("/documents/{id:guid}/approve", async (
    Guid id,
    ApprovalActionRequest request,
    HttpContext context,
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

    var isAdmin = context.User.IsInRole("Admin");
    if (!isAdmin && !string.Equals(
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
}).RequireAuthorization("doc.approve");

// REJECT DOCUMENT (Admin hoặc Manager được giao duyệt)
app.MapPost("/documents/{id:guid}/reject", async (
    Guid id,
    ApprovalActionRequest request,
    HttpContext context,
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

    var isAdmin = context.User.IsInRole("Admin");
    if (!isAdmin && !string.Equals(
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
}).RequireAuthorization("doc.reject");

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
}).RequireAuthorization();

app.Run();

// DTO đăng nhập
public record LoginRequest(string Username, string Password);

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