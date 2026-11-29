namespace DocumentService.Api.DTOs;

public class ApprovalActionRequest
{
    public string Actor { get; set; } = string.Empty;

    public string? Comment { get; set; }
}