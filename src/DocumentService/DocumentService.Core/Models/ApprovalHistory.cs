namespace DocumentService.Core.Models;

public class ApprovalHistory
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string Actor { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public DateTime CreatedAt { get; set; }

    public Document? Document { get; set; }
}