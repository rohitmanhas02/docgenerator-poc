using WebUI_Client.Models.DTOs;

namespace WebUI_Client.Service
{
    public interface IWorkProxyService
    {
        Task<IEnumerable<WorkItemDto>> GetAllAsync(CancellationToken cancellationToken = default);
        Task<WorkItemDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
        Task<IEnumerable<WorkItemDto>> GetHighPriorityAsync(CancellationToken cancellationToken = default);
        Task<WorkItemDto?> CreateAsync(WorkItemDto dto, CancellationToken cancellationToken = default);
    }
}
