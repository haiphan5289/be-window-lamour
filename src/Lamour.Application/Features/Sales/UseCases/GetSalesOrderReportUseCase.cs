using Lamour.Application.Features.Sales.Dtos;
using Lamour.Application.Features.Sales.Repositories;
using Lamour.Application.Features.SalesReturn.Repositories;
using Microsoft.Extensions.Logging;

namespace Lamour.Application.Features.Sales.UseCases;

public interface IGetSalesOrderReportUseCase
{
    Task<IEnumerable<SalesOrderReportLineDto>> ExecuteAsync(
        IEnumerable<int>? productIds, int? employeeId, int? customerId,
        string? unit, string? category,
        DateTime? fromDate, DateTime? toDate, CancellationToken ct = default);
}

public class GetSalesOrderReportUseCase : IGetSalesOrderReportUseCase
{
    private readonly ISalesOrderRepository _repo;
    private readonly ISalesReturnRepository _returnRepo;
    private readonly ILogger<GetSalesOrderReportUseCase> _logger;

    public GetSalesOrderReportUseCase(
        ISalesOrderRepository repo,
        ISalesReturnRepository returnRepo,
        ILogger<GetSalesOrderReportUseCase> logger)
    {
        _repo       = repo;
        _returnRepo = returnRepo;
        _logger     = logger;
    }

    public async Task<IEnumerable<SalesOrderReportLineDto>> ExecuteAsync(
        IEnumerable<int>? productIds, int? employeeId, int? customerId,
        string? unit, string? category,
        DateTime? fromDate, DateTime? toDate, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Fetching sales order report (employeeId={EmployeeId}, customerId={CustomerId}, unit={Unit}, category={Category}, from={From}, to={To})",
            employeeId, customerId, unit, category, fromDate, toDate);

        var lines       = await _repo.GetReportLinesAsync(productIds, employeeId, customerId, unit, category, fromDate, toDate, ct);
        var returnLines = await _returnRepo.GetReportLinesAsync(productIds, employeeId, customerId, unit, category, fromDate, toDate, ct);

        var salesRows = lines.Select(l =>
        {
            // Cùng công thức với GetSalesOrderSummaryReportUseCase (xem chú thích trên DTO).
            var salesAmount    = l.IsAmountManual ? l.Amount : l.Quantity * l.UnitPrice;
            var discountAmount = l.IsAmountManual ? 0m : l.Quantity * l.UnitPrice * l.DiscountRate / 100m;

            return new SalesOrderReportLineDto
            {
                OrderId        = l.SalesOrderId,
                DocumentNumber = l.SalesOrder.DocumentNumber,
                AccountingDate = l.SalesOrder.AccountingDate,
                DocumentDate   = l.SalesOrder.DocumentDate,
                Description    = l.SalesOrder.Description,
                CustomerId     = l.SalesOrder.CustomerId,
                CustomerCode   = l.SalesOrder.Customer?.Code ?? "",
                CustomerName   = l.SalesOrder.Customer?.Name ?? "",
                EmployeeId     = l.SalesOrder.EmployeeId,
                EmployeeName   = l.SalesOrder.Employee?.Name,
                ProductId      = l.ProductId,
                ProductCode    = l.ProductCode,
                ProductName    = l.ProductName,
                Unit           = l.Unit,
                Category       = l.Product?.Category?.Name,
                Quantity       = l.Quantity,
                UnitPrice      = l.UnitPrice,
                DiscountRate   = l.DiscountRate,
                Amount         = l.Amount,
                TaxRate        = l.TaxRate,
                TaxAmount      = l.TaxAmount,
                SalesAmount    = salesAmount,
                DiscountAmount = discountAmount,
            };
        });

        // Dòng hàng bán bị trả lại: thêm thành hàng riêng (cột bán = 0) để sổ chi tiết khớp
        // "Doanh thu thuần" của báo cáo tổng hợp.
        var returnRows = returnLines.Select(l => new SalesOrderReportLineDto
        {
            OrderId        = l.SalesReturnId,
            DocumentNumber = l.SalesReturn.DocumentNumber,
            AccountingDate = l.SalesReturn.AccountingDate,
            DocumentDate   = l.SalesReturn.DocumentDate,
            Description    = l.SalesReturn.Description,
            CustomerId     = l.SalesReturn.CustomerId,
            CustomerCode   = l.SalesReturn.Customer?.Code ?? "",
            CustomerName   = l.SalesReturn.Customer?.Name ?? "",
            EmployeeId     = l.SalesReturn.EmployeeId,
            EmployeeName   = l.SalesReturn.Employee?.Name,
            ProductId      = l.ProductId,
            ProductCode    = l.ProductCode,
            ProductName    = l.ProductName,
            Unit           = l.Unit,
            Category       = l.Product?.Category?.Name,
            Quantity       = 0,
            UnitPrice      = l.UnitPrice,
            DiscountRate   = l.DiscountRate,
            IsReturn       = true,
            ReturnQuantity = l.Quantity,
            ReturnValue    = l.Amount,
            DiscountAmount = -l.DiscountAmount,
        });

        // OrderByDescending ổn định: cùng ngày hạch toán thì dòng bán đứng trước dòng trả lại.
        return salesRows.Concat(returnRows).OrderByDescending(r => r.AccountingDate).ToList();
    }
}
