using Lamour.Application.Abstractions;
using Lamour.Application.Features.Products.Repositories;
using Lamour.Application.Features.Sales;
using Lamour.Application.Features.Sales.Dtos;
using Lamour.Application.Features.Sales.Repositories;
using Lamour.Application.Features.Warehouse.Repositories;
using Lamour.Application.Features.Warehouses.Repositories;
using Lamour.Domain.Entities;
using Lamour.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace Lamour.Application.Features.Sales.UseCases;

public class UpdateSalesOrderUseCase : IUpdateSalesOrderUseCase
{
    private readonly ISalesOrderRepository _repo;
    private readonly IProductRepository    _productRepo;
    private readonly IWarehouseRepository  _warehouseRepo;
    private readonly IProductWarehouseStockRepository _stockRepo;
    private readonly IUnitOfWork           _uow;
    private readonly ILogger<UpdateSalesOrderUseCase> _logger;

    public UpdateSalesOrderUseCase(
        ISalesOrderRepository repo,
        IProductRepository productRepo,
        IWarehouseRepository warehouseRepo,
        IProductWarehouseStockRepository stockRepo,
        IUnitOfWork uow,
        ILogger<UpdateSalesOrderUseCase> logger)
    {
        _repo          = repo;
        _productRepo   = productRepo;
        _warehouseRepo = warehouseRepo;
        _stockRepo     = stockRepo;
        _uow           = uow;
        _logger        = logger;
    }

    public async Task<SalesOrderResponseDto> ExecuteAsync(
        int id, UpdateSalesOrderRequestDto request, CancellationToken ct = default)
    {
        var order = await _repo.GetByIdTrackedAsync(id, ct)
            ?? throw new DomainException($"Sales order with id {id} not found.");

        // "Ít nhất 1 dòng" không còn bắt buộc ở BE (2026-08-25) — xem CreateSalesOrderUseCase.

        // 2026-09-10: "Cất" (Update) LUÔN đưa đơn về Held — chỉ hoàn tác tồn kho dòng cũ nếu đơn
        // ĐANG Normal (đã từng trừ kho thật lúc Confirm trước đó). Đơn đang Held (chưa từng trừ kho)
        // hoặc Draft (Bỏ ghi đã tự hoàn tồn kho rồi) thì KHÔNG hoàn tác lần nữa (double-revert).
        var stockNotCurrentlyDeducted = order.Status is SalesOrderStatus.Held or SalesOrderStatus.Draft;

        await _uow.BeginAsync(ct);
        try
        {
            // Restore stock from old lines — chỉ khi đơn cũ đã Normal (đã từng trừ kho thật).
            if (!stockNotCurrentlyDeducted)
            {
                foreach (var oldLine in order.Lines)
                {
                    var product = await _productRepo.GetByIdTrackedAsync(oldLine.ProductId, ct);
                    if (product is not null && product.IsDepositProduct)
                        continue; // "Đặt cọc" không phải hàng tồn kho thật

                    if (product is not null)
                    {
                        product.StockQuantity += oldLine.Quantity;
                        await _productRepo.UpdateAsync(product, ct);
                    }
                    await _stockRepo.AdjustQuantityAsync(oldLine.ProductId, oldLine.WarehouseId!.Value, oldLine.Quantity, ct);
                }
            }

            // Build new lines — validate stock against restored quantities
            var stockErrors = new List<string>();
            var newLines = new List<SalesOrderLine>();
            // 2026-09-11: dòng nào thật sự cần trừ kho được gom lại đây để trừ kho THẬT ở pass 2 sau
            // khi toàn bộ dòng đã qua validate đủ tồn — mirror CreateSalesOrderUseCase cùng ngày.
            var stockLines = new List<(int ProductId, int WarehouseId, int Quantity, Product Product)>();
            // Cộng dồn theo (hàng, kho) — xem CreateSalesOrderUseCase.
            var requested = new Dictionary<(int ProductId, int WarehouseId), int>();
            foreach (var dto in request.Lines)
            {
                // Tracked — Cất (Update) giờ trừ tồn kho ngay (xem stockLines/pass 2 bên dưới).
                var product = await _productRepo.GetByIdTrackedAsync(dto.ProductId, ct);
                if (product is null)
                    throw new DomainException($"Sản phẩm với id {dto.ProductId} không tồn tại.");
                if (!product.IsDepositProduct)
                {
                    // Validate Kho tồn tại — cùng lý do CreateSalesOrderUseCase (tránh FK vi phạm
                    // rơi xuống DbUpdateException 500 chung chung).
                    var warehouse = await _warehouseRepo.GetByIdAsync(dto.WarehouseId, ct);
                    if (warehouse is null)
                        throw new DomainException($"Vui lòng chọn Kho cho hàng hóa '{product.Name}'.");

                    var availableQty = await _stockRepo.GetQuantityAsync(dto.ProductId, dto.WarehouseId, ct);
                    var key = (dto.ProductId, dto.WarehouseId);
                    var totalQty = requested.GetValueOrDefault(key) + dto.Quantity;
                    requested[key] = totalQty;
                    if (availableQty < totalQty)
                        stockErrors.Add($"• {product.Name}: kho có {availableQty}, cần {totalQty}");
                    else
                        stockLines.Add((dto.ProductId, dto.WarehouseId, dto.Quantity, product));
                }

                // Hàng khuyến mại: giá/CK/thuế luôn = 0, bất kể client gửi gì lên.
                var unitPrice      = dto.IsPromotion ? 0m : dto.UnitPrice;
                var discountRate   = dto.IsPromotion ? 0m : Math.Max(0, Math.Min(100, dto.DiscountRate));
                var isAmountManual = !dto.IsPromotion && dto.IsAmountManual;
                // Sản phẩm cọc (Đặt cọc / Trừ cọc) là dòng "chỉ có Thành tiền" — Trừ cọc lưu số ÂM.
                if (isAmountManual && dto.Amount < 0 && !product.IsDepositProduct)
                    throw new DomainException($"Thành tiền dòng '{product.Name}' không được âm.");
                var amount = dto.IsPromotion
                    ? 0m
                    : isAmountManual ? dto.Amount : dto.Quantity * unitPrice * (1 - discountRate / 100m);
                var taxRate      = dto.IsPromotion ? 0m : SalesOrderTaxCalculator.ToPercent(product.VatRate);
                newLines.Add(new SalesOrderLine
                {
                    ProductId         = dto.ProductId,
                    WarehouseId       = product.IsDepositProduct ? null : dto.WarehouseId,
                    ProductCode       = product.Code,
                    ProductName       = product.Name,
                    IsPromotion       = dto.IsPromotion,
                    IsDepositProduct  = product.IsDepositProduct,
                    Unit              = string.IsNullOrWhiteSpace(dto.Unit) ? product.Unit : dto.Unit,
                    Quantity          = dto.Quantity,
                    UnitPrice         = unitPrice,
                    DiscountRate      = discountRate,
                    Amount            = amount,
                    IsAmountManual    = isAmountManual,
                    TaxRate           = taxRate,
                    TaxAmount         = amount * taxRate / 100m,
                    ReceivableAccount = string.IsNullOrWhiteSpace(dto.ReceivableAccount) ? "131" : dto.ReceivableAccount,
                    RevenueAccount    = string.IsNullOrWhiteSpace(dto.RevenueAccount) ? "511" : dto.RevenueAccount,
                });
            }

            // 2026-11-16: thiếu tồn KHÔNG còn throw — đơn vẫn được cập nhật nhưng ở trạng thái Treo, không
            // trừ kho dòng mới (kể cả dòng đủ tồn), kèm StockWarning. Khối hoàn kho dòng CŨ ở trên đã
            // chạy (nếu đơn cũ Normal) nên kết quả nhất quán: đơn Held, kho đã hoàn.
            var insufficientStock = stockErrors.Count > 0;
            var stockWarning      = insufficientStock ? SalesOrderStockWarning.Build(stockErrors) : null;

            order.DocumentNumber = request.DocumentNumber;
            order.AccountingDate = DateTime.SpecifyKind(request.AccountingDate, DateTimeKind.Utc);
            order.DocumentDate   = DateTime.SpecifyKind(request.DocumentDate,   DateTimeKind.Utc);
            order.CustomerId     = request.CustomerId;
            order.CustomerNameOverride = string.IsNullOrWhiteSpace(request.CustomerNameOverride) ? null : request.CustomerNameOverride.Trim();
            order.CustomerAddressOverride = string.IsNullOrWhiteSpace(request.CustomerAddressOverride) ? null : request.CustomerAddressOverride.Trim();
            order.EmployeeId     = request.EmployeeId;
            order.Description    = request.Description;
            order.Reference      = request.Reference;
            order.PaymentTerms   = request.PaymentTerms;
            order.PaymentDueDays = request.PaymentDueDays;
            order.PaymentDueDate = request.PaymentDueDate.HasValue
                ? DateTime.SpecifyKind(request.PaymentDueDate.Value, DateTimeKind.Utc)
                : null;
            order.Notes          = request.Notes;
            order.DeliveryMethod = request.DeliveryMethod;
            order.PaymentMethod  = request.PaymentMethod;
            // 2026-09-11: "Cất" (Update) = "Ghi sổ" ngay — đảo ngược quyết định 2026-09-10 ("Cất
            // luôn ra Held"). Luôn đưa đơn về Normal, trừ tồn kho dòng mới ngay ở pass 2 bên dưới —
            // block hoàn tác dòng cũ ở trên giữ nguyên, vẫn cần hoàn tác nếu đơn cũ đang Normal.
            order.Status         = insufficientStock ? SalesOrderStatus.Held : SalesOrderStatus.Normal;
            order.TotalAmount    = newLines.Sum(l => l.Amount);
            order.TotalTaxAmount = newLines.Sum(l => l.TaxAmount);
            order.GrandTotal     = newLines.Sum(l => l.Amount + l.TaxAmount);
            order.Lines          = newLines;

            await _repo.UpdateAsync(order, ct);

            // Pass 2 — trừ tồn kho thật cho các dòng đã qua validate đủ tồn ở trên (mirror
            // ConfirmSalesOrderUseCase/CreateSalesOrderUseCase cùng ngày). Đơn thiếu tồn (Held) bỏ qua
            // hẳn pass 2 — không dòng nào bị trừ kho.
            if (!insufficientStock)
            foreach (var (productId, warehouseId, quantity, product) in stockLines)
            {
                product.StockQuantity -= quantity;
                await _productRepo.UpdateAsync(product, ct);
                await _stockRepo.AdjustQuantityAsync(productId, warehouseId, -quantity, ct);
            }

            await _uow.CommitAsync(ct);

            _logger.LogInformation("Updated SalesOrder {Id}", id);
            if (insufficientStock)
                _logger.LogWarning("SalesOrder {Id} saved as Held (no stock deducted) — insufficient stock: {StockWarning}",
                    id, stockWarning);

            var updated = await _repo.GetByIdAsync(id, ct);
            var result = GetSalesOrdersUseCase.MapToDto(updated!);
            result.StockWarning = stockWarning;
            return result;
        }
        catch
        {
            await _uow.RollbackAsync(ct);
            throw;
        }
    }
}
