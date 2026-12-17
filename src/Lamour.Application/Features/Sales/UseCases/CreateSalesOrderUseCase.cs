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

public class CreateSalesOrderUseCase : ICreateSalesOrderUseCase
{
    private readonly ISalesOrderRepository _repo;
    private readonly IProductRepository    _productRepo;
    private readonly IWarehouseRepository  _warehouseRepo;
    private readonly IProductWarehouseStockRepository _stockRepo;
    private readonly IUnitOfWork           _uow;
    private readonly ILogger<CreateSalesOrderUseCase> _logger;

    public CreateSalesOrderUseCase(
        ISalesOrderRepository repo,
        IProductRepository productRepo,
        IWarehouseRepository warehouseRepo,
        IProductWarehouseStockRepository stockRepo,
        IUnitOfWork uow,
        ILogger<CreateSalesOrderUseCase> logger)
    {
        _repo          = repo;
        _productRepo   = productRepo;
        _warehouseRepo = warehouseRepo;
        _stockRepo     = stockRepo;
        _uow           = uow;
        _logger        = logger;
    }

    public async Task<SalesOrderResponseDto> ExecuteAsync(
        CreateSalesOrderRequestDto request, CancellationToken ct = default)
    {
        // "Ít nhất 1 dòng" không còn bắt buộc ở BE (2026-08-25): chứng từ có thể chỉ dùng để trừ
        // cọc (Lines[] rỗng, gọi CreateDepositDeductionUseCase riêng ngay sau khi đơn được tạo) —
        // xem SalesOrderViewModel.SaveAsync, vốn vẫn chặn phía client nếu không có SP thật lẫn
        // dòng Trừ cọc nào.

        // Validate products, stock, and build lines
        var stockErrors = new List<string>();
        var lines = new List<SalesOrderLine>();
        // 2026-09-11: dòng nào thật sự cần trừ kho (không phải khuyến mại/trừ cọc) được gom lại đây
        // để trừ kho THẬT ở pass 2 (sau khi toàn bộ dòng đã qua validate đủ tồn) — mirror two-pass
        // pattern của ConfirmSalesOrderUseCase (vẫn giữ), tránh trừ dở dang nếu 1 dòng sau đó lỗi.
        var stockLines = new List<(int ProductId, int WarehouseId, int Quantity, Product Product)>();
        // Cộng dồn theo (hàng, kho): 1 mã có thể vừa bán vừa tặng trong cùng đơn, kiểm từng dòng sẽ lọt.
        var requested = new Dictionary<(int ProductId, int WarehouseId), int>();
        foreach (var dto in request.Lines)
        {
            // Tracked — Cất giờ trừ tồn kho ngay (xem stockLines/pass 2 bên dưới), cần entity
            // tracked để EF ghi nhận thay đổi StockQuantity.
            var product = await _productRepo.GetByIdTrackedAsync(dto.ProductId, ct);
            if (product is null)
                throw new DomainException($"Sản phẩm với id {dto.ProductId} không tồn tại.");
            if (!product.IsActive)
                throw new DomainException($"Hàng hóa '{product.Name}' đã ngưng kinh doanh.");
            // Hàng khuyến mại xuất kho thật như hàng bán, chỉ khác giá = 0.
            if (!product.IsDepositProduct)
            {
                // Validate Kho tồn tại — thiếu bước này khiến "warehouse_id" (FK thật tới bảng
                // warehouses) nhận giá trị không hợp lệ từ client rơi thẳng xuống DbUpdateException
                // FK vi phạm (500 chung chung) thay vì 1 lỗi 400 dễ hiểu (đã gặp ở SalesReturn).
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
            // Sản phẩm cọc (Đặt cọc / Trừ cọc) là dòng "chỉ có Thành tiền" — Trừ cọc lưu số ÂM để
            // tự trừ vào tổng đơn; hàng thường vẫn không được âm.
            if (isAmountManual && dto.Amount < 0 && !product.IsDepositProduct)
                throw new DomainException($"Thành tiền dòng '{product.Name}' không được âm.");
            var amount = dto.IsPromotion
                ? 0m
                : isAmountManual ? dto.Amount : dto.Quantity * unitPrice * (1 - discountRate / 100m);
            var taxRate      = dto.IsPromotion ? 0m : SalesOrderTaxCalculator.ToPercent(product.VatRate);
            lines.Add(new SalesOrderLine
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

        // 2026-11-16: thiếu tồn KHÔNG còn throw — đơn vẫn được lưu nhưng ở trạng thái Treo, không đụng
        // kho (kể cả dòng đủ tồn), kèm StockWarning (giống MISA). Lỗi khác (SP không tồn tại/ngưng KD,
        // thiếu Kho, thành tiền âm) vẫn throw ở vòng lặp trên.
        var insufficientStock = stockErrors.Count > 0;
        var stockWarning      = insufficientStock ? SalesOrderStockWarning.Build(stockErrors) : null;

        // Số xuất kho (XK) hiện ở màn Kho: đơn tạo từ Kho đã mang số XK thì dùng luôn; đơn BH được cấp thêm 1 số XK kế tiếp.
        var exportNumber = request.DocumentNumber.StartsWith("XK", StringComparison.OrdinalIgnoreCase)
            ? request.DocumentNumber
            : $"XK{await _repo.GetNextCodeNumberAsync("XK", ct):D5}";

        var order = new SalesOrder
        {
            DocumentNumber = request.DocumentNumber,
            ExportNumber   = exportNumber,
            AccountingDate = DateTime.SpecifyKind(request.AccountingDate, DateTimeKind.Utc),
            DocumentDate   = DateTime.SpecifyKind(request.DocumentDate,   DateTimeKind.Utc),
            CustomerId     = request.CustomerId,
            CustomerNameOverride = string.IsNullOrWhiteSpace(request.CustomerNameOverride) ? null : request.CustomerNameOverride.Trim(),
            CustomerAddressOverride = string.IsNullOrWhiteSpace(request.CustomerAddressOverride) ? null : request.CustomerAddressOverride.Trim(),
            EmployeeId     = request.EmployeeId,
            Description    = request.Description,
            Reference      = request.Reference,
            PaymentTerms   = request.PaymentTerms,
            PaymentDueDays = request.PaymentDueDays,
            PaymentDueDate = request.PaymentDueDate.HasValue
                ? DateTime.SpecifyKind(request.PaymentDueDate.Value, DateTimeKind.Utc)
                : null,
            Notes          = request.Notes,
            DeliveryMethod = request.DeliveryMethod,
            PaymentMethod  = request.PaymentMethod,
            TotalAmount    = lines.Sum(l => l.Amount),
            TotalTaxAmount = lines.Sum(l => l.TaxAmount),
            GrandTotal     = lines.Sum(l => l.Amount + l.TaxAmount),
            CreatedAt      = DateTime.UtcNow,
            // 2026-09-11: "Cất" = "Ghi sổ" ngay — đảo ngược quyết định 2026-09-10 ("Cất luôn ra
            // Treo"). Chứng từ mới luôn ở Normal, trừ tồn kho ngay (pass 2 bên dưới, trong transaction).
            // Thiếu tồn kho (2026-11-16) → Held, không trừ kho.
            Status         = insufficientStock ? SalesOrderStatus.Held : SalesOrderStatus.Normal,
            Lines          = lines,
        };

        await _uow.BeginAsync(ct);
        try
        {
            var saved = await _repo.AddAsync(order, ct);

            // Pass 2 — trừ tồn kho thật cho các dòng đã qua validate đủ tồn ở trên (mirror
            // ConfirmSalesOrderUseCase, vẫn giữ nguyên dùng cho luồng "Ghi sổ" thẳng từ Nháp).
            // Đơn thiếu tồn (Held) bỏ qua hẳn pass 2: stockLines chỉ chứa dòng ĐỦ tồn, nhưng toàn đơn
            // không được đụng kho.
            if (!insufficientStock)
            foreach (var (productId, warehouseId, quantity, product) in stockLines)
            {
                product.StockQuantity -= quantity;
                await _productRepo.UpdateAsync(product, ct);
                await _stockRepo.AdjustQuantityAsync(productId, warehouseId, -quantity, ct);
            }

            await _uow.CommitAsync(ct);

            _logger.LogInformation("Created SalesOrder {DocumentNumber} for customer {CustomerId}",
                saved.DocumentNumber, saved.CustomerId);
            if (insufficientStock)
                _logger.LogWarning("SalesOrder {DocumentNumber} saved as Held (no stock deducted) — insufficient stock: {StockWarning}",
                    saved.DocumentNumber, stockWarning);

            var result = GetSalesOrdersUseCase.MapToDto(saved);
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
