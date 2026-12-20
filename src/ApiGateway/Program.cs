var builder = WebApplication.CreateBuilder(args);

// 1. Bật CORS tập trung tại Gateway (cho phép Web Client gọi từ file:// hoặc localhost)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowClient", policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials());
});

// 2. Nạp cấu hình định tuyến YARP từ appsettings.json
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var app = builder.Build();

// 3. Áp dụng CORS TRƯỚC MapReverseProxy
app.UseCors("AllowClient");

// Endpoint kiểm tra sức khỏe của Gateway
app.MapGet("/health", () => Results.Ok(new
{
    service = "ApiGateway",
    status = "Healthy",
    time = DateTime.UtcNow
}));

// Định tuyến tất cả request còn lại qua YARP
app.MapReverseProxy();

app.Run();