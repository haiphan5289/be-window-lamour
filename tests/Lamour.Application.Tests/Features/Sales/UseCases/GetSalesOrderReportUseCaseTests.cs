using Lamour.Application.Features.Sales.Repositories;
using Lamour.Application.Features.Sales.UseCases;
using Lamour.Application.Features.SalesReturn.Repositories;
using Lamour.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Lamour.Application.Tests.Features.Sales.UseCases;

// "Sổ chi tiết bán hàng" (GET /sales-orders/report): từ 2026-12-02 gộp thêm dòng hàng bán bị trả lại
// và có bộ cột doanh số/chiết khấu/trả lại khớp MISA — công thức phải khớp báo cáo tổng hợp.
public class GetSalesOrderReportUseCaseTests
{
    private static SalesOrderLine MakeSalesLine(
        int qty, decimal price, decimal rate, DateTime date,
        bool isAmountManual = false, decimal amount = 0m) => new()
    {
        SalesOrderId   = 10,
        SalesOrder     = new SalesOrder
        {
            Id             = 10,
            DocumentNumber = "BH00001",
            AccountingDate = date,
            DocumentDate   = date,
            CustomerId     = 1,
            Customer       = new Customer { Id = 1, Code = "KH001", Name = "Phạm Thị Phương Thảo" },
            EmployeeId     = 2,
            Employee       = new Employee { Id = 2, Name = "Nguyễn Thanh Thúy Vi" },
        },
        ProductId      = 5,
        ProductCode    = "39",
        ProductName    = "Brightening Fills Ampoule",
        Unit           = "Hộp",
        Quantity       = qty,
        UnitPrice      = price,
        DiscountRate   = rate,
        Amount         = isAmountManual ? amount : qty * price * (1 - rate / 100m),
        IsAmountManual = isAmountManual,
    };

    private static SalesReturnLine MakeReturnLine(int qty, decimal price, decimal rate, DateTime date) => new()
    {
        SalesReturnId  = 20,
        SalesReturn    = new Lamour.Domain.Entities.SalesReturn
        {
            Id             = 20,
            DocumentNumber = "BTL00001",
            AccountingDate = date,
            DocumentDate   = date,
            CustomerId     = 1,
            Customer       = new Customer { Id = 1, Code = "KH001", Name = "Phạm Thị Phương Thảo" },
            EmployeeId     = 2,
            Employee       = new Employee { Id = 2, Name = "Nguyễn Thanh Thúy Vi" },
        },
        ProductId      = 5,
        ProductCode    = "39",
        ProductName    = "Brightening Fills Ampoule",
        Unit           = "Hộp",
        Quantity       = qty,
        UnitPrice      = price,
        DiscountRate   = rate,
        Amount         = qty * price,
        DiscountAmount = qty * price * rate / 100m,
    };

    private static GetSalesOrderReportUseCase MakeUseCase(
        IEnumerable<SalesOrderLine> salesLines, IEnumerable<SalesReturnLine> returnLines)
    {
        var salesRepo = new Mock<ISalesOrderRepository>();
        salesRepo.Setup(r => r.GetReportLinesAsync(
                It.IsAny<IEnumerable<int>?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(salesLines.ToList());

        var returnRepo = new Mock<ISalesReturnRepository>();
        returnRepo.Setup(r => r.GetReportLinesAsync(
                It.IsAny<IEnumerable<int>?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(returnLines.ToList());

        return new GetSalesOrderReportUseCase(
            salesRepo.Object, returnRepo.Object, NullLogger<GetSalesOrderReportUseCase>.Instance);
    }

    private static Task<IEnumerable<Lamour.Application.Features.Sales.Dtos.SalesOrderReportLineDto>> Run(
        GetSalesOrderReportUseCase useCase)
        => useCase.ExecuteAsync(null, null, null, null, null, null, null);

    [Fact]
    public async Task SalesLine_FillsGrossSalesAmountAndDiscountAmount()
    {
        // Ảnh MISA: SL 3 × 1.400.000, CK 40% → Doanh số bán 4.200.000, Chiết khấu 1.680.000.
        var useCase = MakeUseCase(new[] { MakeSalesLine(3, 1_400_000m, 40m, new DateTime(2026, 11, 30)) },
                                  Array.Empty<SalesReturnLine>());

        var rows = (await Run(useCase)).ToList();

        var row = Assert.Single(rows);
        Assert.False(row.IsReturn);
        Assert.Equal(3, row.Quantity);
        Assert.Equal(4_200_000m, row.SalesAmount);
        Assert.Equal(1_680_000m, row.DiscountAmount);
        Assert.Equal(0, row.ReturnQuantity);
        Assert.Equal(0m, row.ReturnValue);
        Assert.Equal("Nguyễn Thanh Thúy Vi", row.EmployeeName);
    }

    [Fact]
    public async Task ReturnLine_IsAddedAsSeparateRow_WithNegativeDiscountAndNoSales()
    {
        var date    = new DateTime(2026, 11, 30);
        var useCase = MakeUseCase(new[] { MakeSalesLine(3, 1_400_000m, 40m, date) },
                                  new[] { MakeReturnLine(1, 1_400_000m, 40m, date) });

        var rows = (await Run(useCase)).ToList();

        Assert.Equal(2, rows.Count);
        var ret = Assert.Single(rows, r => r.IsReturn);
        Assert.Equal(20, ret.OrderId);                  // Id chứng từ trả lại, không phải SalesOrder
        Assert.Equal("BTL00001", ret.DocumentNumber);
        Assert.Equal(0, ret.Quantity);
        Assert.Equal(0m, ret.SalesAmount);
        Assert.Equal(1, ret.ReturnQuantity);
        Assert.Equal(1_400_000m, ret.ReturnValue);      // giá trị gộp, trước chiết khấu
        Assert.Equal(-560_000m, ret.DiscountAmount);    // chiết khấu hoàn lại → âm
    }

    [Fact]
    public async Task Totals_ReconcileWithSummaryReportNetRevenue()
    {
        // Doanh thu thuần (summary) = SalesAmount − DiscountAmount − ReturnValue.
        var date    = new DateTime(2026, 11, 30);
        var useCase = MakeUseCase(new[] { MakeSalesLine(3, 1_400_000m, 40m, date) },
                                  new[] { MakeReturnLine(1, 1_400_000m, 40m, date) });

        var rows = (await Run(useCase)).ToList();

        var net = rows.Sum(r => r.SalesAmount) - rows.Sum(r => r.DiscountAmount) - rows.Sum(r => r.ReturnValue);
        Assert.Equal(1_680_000m, net);   // 4.200.000 − (1.680.000 − 560.000) − 1.400.000
    }

    [Fact]
    public async Task ManualAmountLine_UsesAmountDirectly_AndHasNoDiscount()
    {
        // Dòng Cọc/Trừ cọc: Quantity/UnitPrice = 0, Thành tiền nhập tay (âm với Trừ cọc).
        var useCase = MakeUseCase(
            new[] { MakeSalesLine(0, 0m, 0m, new DateTime(2026, 11, 30), isAmountManual: true, amount: -300_000m) },
            Array.Empty<SalesReturnLine>());

        var row = Assert.Single(await Run(useCase));

        Assert.Equal(-300_000m, row.SalesAmount);
        Assert.Equal(0m, row.DiscountAmount);
    }

    [Fact]
    public async Task Rows_AreOrderedByAccountingDateDescending_AcrossSalesAndReturns()
    {
        var useCase = MakeUseCase(
            new[] { MakeSalesLine(1, 100m, 0m, new DateTime(2026, 11, 1)) },
            new[] { MakeReturnLine(1, 100m, 0m, new DateTime(2026, 11, 20)) });

        var rows = (await Run(useCase)).ToList();

        Assert.True(rows[0].IsReturn);      // 20/11 đứng trước 01/11
        Assert.False(rows[1].IsReturn);
    }
}
