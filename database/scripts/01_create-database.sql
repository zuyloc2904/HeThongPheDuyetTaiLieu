IF DB_ID('DocumentApprovalDB') IS NULL
BEGIN
    CREATE DATABASE DocumentApprovalDB;
END
GO

USE DocumentApprovalDB;
GO

-- Bảng tài liệu
IF OBJECT_ID('dbo.Documents', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Documents
    (
        Id UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
        Title NVARCHAR(200) NOT NULL,
        Content NVARCHAR(MAX) NULL,
        CreatedBy NVARCHAR(100) NOT NULL,
        Approver NVARCHAR(100) NULL,
        Status NVARCHAR(30) NOT NULL DEFAULT 'Draft',
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSDATETIME(),
        UpdatedAt DATETIME2 NOT NULL DEFAULT SYSDATETIME()
    );
END
GO

-- Bảng lịch sử phê duyệt
IF OBJECT_ID('dbo.ApprovalHistories', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ApprovalHistories
    (
        Id UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
        DocumentId UNIQUEIDENTIFIER NOT NULL,
        Action NVARCHAR(30) NOT NULL,
        Actor NVARCHAR(100) NOT NULL,
        Comment NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSDATETIME(),

        CONSTRAINT FK_ApprovalHistories_Documents
            FOREIGN KEY (DocumentId)
            REFERENCES dbo.Documents(Id)
    );
END
GO

-- Bảng thông báo
IF OBJECT_ID('dbo.Notifications', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Notifications
    (
        Id UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
        DocumentId UNIQUEIDENTIFIER NOT NULL,
        Recipient NVARCHAR(100) NOT NULL,
        Message NVARCHAR(500) NOT NULL,
        EventType NVARCHAR(100) NOT NULL,
        IsRead BIT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSDATETIME(),

        CONSTRAINT FK_Notifications_Documents
            FOREIGN KEY (DocumentId)
            REFERENCES dbo.Documents(Id)
    );
END
GO

-- Index
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Documents_Status'
      AND object_id = OBJECT_ID('dbo.Documents')
)
BEGIN
    CREATE INDEX IX_Documents_Status
    ON dbo.Documents(Status);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_ApprovalHistories_DocumentId'
      AND object_id = OBJECT_ID('dbo.ApprovalHistories')
)
BEGIN
    CREATE INDEX IX_ApprovalHistories_DocumentId
    ON dbo.ApprovalHistories(DocumentId);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_Notifications_Recipient_IsRead'
      AND object_id = OBJECT_ID('dbo.Notifications')
)
BEGIN
    CREATE INDEX IX_Notifications_Recipient_IsRead
    ON dbo.Notifications(Recipient, IsRead);
END
GO