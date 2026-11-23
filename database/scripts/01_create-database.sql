IF DB_ID(N'DocumentApprovalDB') IS NULL
BEGIN
    CREATE DATABASE DocumentApprovalDB;
END
GO

USE DocumentApprovalDB;
GO

IF OBJECT_ID(N'dbo.Documents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Documents
    (
        Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Documents PRIMARY KEY DEFAULT NEWID(),
        Title NVARCHAR(200) NOT NULL,
        Content NVARCHAR(MAX) NULL,
        CreatedBy NVARCHAR(100) NOT NULL,
        Approver NVARCHAR(100) NULL,
        Status NVARCHAR(30) NOT NULL CONSTRAINT DF_Documents_Status DEFAULT N'Draft',
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Documents_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_Documents_UpdatedAt DEFAULT SYSUTCDATETIME()
    );
END
GO

IF OBJECT_ID(N'dbo.ApprovalHistories', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ApprovalHistories
    (
        Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ApprovalHistories PRIMARY KEY DEFAULT NEWID(),
        DocumentId UNIQUEIDENTIFIER NOT NULL,
        Action NVARCHAR(50) NOT NULL,
        Actor NVARCHAR(100) NOT NULL,
        Comment NVARCHAR(1000) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_ApprovalHistories_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ApprovalHistories_Documents
            FOREIGN KEY (DocumentId) REFERENCES dbo.Documents(Id) ON DELETE NO ACTION
    );
END
GO

IF OBJECT_ID(N'dbo.Notifications', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Notifications
    (
        Id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Notifications PRIMARY KEY DEFAULT NEWID(),
        DocumentId UNIQUEIDENTIFIER NOT NULL,
        Recipient NVARCHAR(100) NOT NULL,
        Message NVARCHAR(500) NOT NULL,
        EventType NVARCHAR(100) NOT NULL,
        IsRead BIT NOT NULL CONSTRAINT DF_Notifications_IsRead DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Notifications_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Notifications_Documents
            FOREIGN KEY (DocumentId) REFERENCES dbo.Documents(Id) ON DELETE CASCADE
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Documents_Status' AND object_id = OBJECT_ID(N'dbo.Documents'))
    CREATE INDEX IX_Documents_Status ON dbo.Documents(Status);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ApprovalHistories_DocumentId' AND object_id = OBJECT_ID(N'dbo.ApprovalHistories'))
    CREATE INDEX IX_ApprovalHistories_DocumentId ON dbo.ApprovalHistories(DocumentId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Notifications_DocumentId' AND object_id = OBJECT_ID(N'dbo.Notifications'))
    CREATE INDEX IX_Notifications_DocumentId ON dbo.Notifications(DocumentId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Notifications_Recipient_IsRead' AND object_id = OBJECT_ID(N'dbo.Notifications'))
    CREATE INDEX IX_Notifications_Recipient_IsRead ON dbo.Notifications(Recipient, IsRead);
GO