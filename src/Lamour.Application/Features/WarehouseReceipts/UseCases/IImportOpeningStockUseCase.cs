using Lamour.Application.Features.WarehouseReceipts.Dtos;

namespace Lamour.Application.Features.WarehouseReceipts.UseCases;

public interface IImportOpeningStockUseCase
{
    // apply = false: chỉ xem trước, không ghi gì.
    Task<OpeningStockImportResultDto> ExecuteAsync(
        Stream excelStream, DateOnly cutoffDate, bool apply, CancellationToken ct = default);
}
