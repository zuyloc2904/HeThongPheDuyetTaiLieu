using Microsoft.AspNetCore.SignalR;

namespace NotificationService.Api.Hubs;

public class NotificationHub : Hub
{
    // Client gọi hàm này ngay khi kết nối để tham gia kênh nhận thông báo của riêng mình
    public async Task JoinUserChannel(string username)
    {
        if (!string.IsNullOrWhiteSpace(username))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, username.Trim().ToLowerInvariant());
        }
    }
}