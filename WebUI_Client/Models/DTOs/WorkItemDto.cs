namespace WebUI_Client.Models.DTOs
{
    public sealed class WorkItemDto
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string Owner { get; set; } = string.Empty;
        public int Priority { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public int? EstimatedHours { get; set; }
        public string[] Tags { get; set; } = Array.Empty<string>();
    }
}
