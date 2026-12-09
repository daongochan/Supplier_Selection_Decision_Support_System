using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.AI;

public interface IAiCopilotTransport
{
    Task<AiTransportResponse> GenerateStructuredJsonAsync(
        AiTransportRequest request,
        CancellationToken cancellationToken = default);

    string DescribeConfiguredMode();
}
