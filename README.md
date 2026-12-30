# Hệ Thống Phê Duyệt Tài Liệu (Microservices)

Hệ thống quản lý và phê duyệt tài liệu theo kiến trúc Microservices sử dụng **.NET 10**, **SQL Server**, **RabbitMQ**, **SignalR**, và **YARP API Gateway**, đóng gói hoàn chỉnh bằng **Docker Compose**.

## 1. Kiến trúc hệ thống
- **API Gateway (`localhost:5000`)**: Sử dụng YARP định tuyến tập trung cho REST API và WebSocket (SignalR).
- **Document Service (`localhost:5001`)**: Quản lý tài liệu (Draft, Submitted, Approved, Rejected), xác thực JWT và phát sự kiện lên RabbitMQ.
- **Notification Service (`localhost:5002`)**: Lắng nghe sự kiện từ RabbitMQ (Exchange `document.events`), lưu DB và đẩy thông báo real-time qua SignalR.
- **RabbitMQ Management (`localhost:15672`)**: Tài khoản `admin` / `RabbitStrong@123`.
- **SQL Server (`localhost:1433`)**: Lưu trữ dữ liệu tài liệu và thông báo.
- **Web Client**: Giao diện HTML/JS tương tác qua cổng Gateway `5000`.

## 2. Cách khởi chạy nhanh (Docker Compose)
```bash
docker-compose up -d --build