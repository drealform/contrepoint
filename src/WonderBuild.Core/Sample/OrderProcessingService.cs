using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Core.Sample;

public sealed class OrderProcessingService
{
    private readonly List<string> _processedOrderIds = new();
    private int _consecutiveFailures;

    public IReadOnlyList<string> ProcessedOrderIds => _processedOrderIds;

    public async Task<bool> ExecuteOrderBatchAsync(IEnumerable<string> orderIds, CancellationToken ct)
    {
        foreach (var orderId in orderIds)
        {
            if (string.IsNullOrWhiteSpace(orderId))
            {
                continue;
            }

            // Hazard: Unprotected shared state mutation across concurrent invocations
            _processedOrderIds.Add(orderId);

            try
            {
                await DispatchToPaymentGatewayAsync(orderId, ct);
                _consecutiveFailures = 0;
            }
            catch (Exception)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= 3)
                {
                    // Hazard: Silent exit without cleaning state or rethrowing
                    return false;
                }
            }
        }

        return true;
    }

    private static async Task DispatchToPaymentGatewayAsync(string orderId, CancellationToken ct)
    {
        await Task.Delay(100, ct);
    }
}