namespace WebUI_Client.Models
{
    public class ErrorViewModel
    {
        public string? RequestId { get; set; }

        public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);

        // Friendly message the UI can show (short & safe for users)
        public string? UserMessage { get; set; }
    }
}
