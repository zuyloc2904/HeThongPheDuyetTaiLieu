namespace NotificationService.Api.Events;

public record DocumentStatusChangedEvent(
    Guid DocumentId,
    string Title,
    string Status,      // Submitted, Approved, Rejected
    string CreatedBy,
    string? Approver,
    string? Comment,
    DateTime OccurredAt
);