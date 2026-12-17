using Lamour.Application.Abstractions;
using Lamour.Application.Features.Products.Repositories;
using Lamour.Application.Features.Sales.Dtos;
using Lamour.Application.Features.Sales.Repositories;
using Lamour.Application.Features.Sales.UseCases;
using Lamour.Application.Features.Warehouse.Repositories;
using Lamour.Application.Features.Warehouses.Repositories;
using Lamour.Domain.Entities;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Lamour.Application.Tests.Features.Sales.UseCases;

// Hàng khuyến mại xuất kho thật như hàng bán (khớp MISA) — chỉ khác giá = 0.
public class SalesOrderPromotionStockTests
{
    private const int ProductId   = 1;
    private const int WarehouseId = 4;

    private readonly Product _product = new()
    {
        Id = ProductId, Code = "20", Name = "PH Balance", Unit = "Chai", IsActive = true,
    };
    private readonly Mock<ISalesOrderRepository>            _repo          = new();
    private readonly Mock<IProductRepository>               _productRepo   = new();
    private readonly Mock<IWarehouseRepository>             _warehouseRepo = new();
    private readonly Mock<IProductWarehouseStockRepository> _stockRepo     = new();
    private readonly Mock<IUnitOfWork>                      _uow           = new();
    private int _stock;

    public SalesOrderPromotionStockTests()
    {
        SetStock(100);
        _productRepo.Setup(r => r.GetByIdAsync(ProductId, It.IsAny<CancellationToken>())).ReturnsAsync(_product);
        _productRepo.Setup(r => r.GetByIdTrackedAsync(ProductId, It.IsAny<CancellationToken>())).ReturnsAsync(_product);
        _warehouseRepo.Setup(r => r.GetByIdAsync(WarehouseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Warehouse { Id = WarehouseId, Code = "HH", Name = "Hàng hóa" });
        _stockRepo.Setup(r => r.GetQuantityAsync(ProductId, WarehouseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _stock);
        _stockRepo.Setup(r => r.AdjustQuantityAsync(ProductId, WarehouseId, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback((int _, int _, int delta, CancellationToken _) => _stock += delta);
        _repo.Setup(r => r.AddAsync(It.IsAny<SalesOrder>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SalesOrder o, CancellationToken _) => o);
    }

    private void SetStock(int quantity)
    {
        _stock = quantity;
        _product.StockQuantity = quantity;
    }

    private static SalesOrderLineDto Dto(int quantity, bool promo) => new()
    {
        ProductId = ProductId, WarehouseId = WarehouseId, Quantity = quantity,
        UnitPrice = promo ? 0 : 100_000, IsPromotion = promo,
    };

    private SalesOrder Existing(SalesOrderStatus status, params (int Qty, bool Promo)[] lines)
    {
        var order = new SalesOrder
        {
            Id = 1, DocumentNumber = "BH00001", Status = status,
            Lines = lines.Select(l => new SalesOrderLine
            {
                ProductId = ProductId, WarehouseId = WarehouseId, Quantity = l.Qty, IsPromotion = l.Promo,
            }).ToList(),
        };
        _repo.Setup(r => r.GetByIdTrackedAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        _repo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(order);
        return order;
    }

    private Task<SalesOrderResponseDto> Create(params SalesOrderLineDto[] lines) =>
        new CreateSalesOrderUseCase(_repo.Object, _productRepo.Object, _warehouseRepo.Object, _stockRepo.Object,
                _uow.Object, Mock.Of<ILogger<CreateSalesOrderUseCase>>())
            .ExecuteAsync(new CreateSalesOrderRequestDto
            {
                DocumentNumber = "XK00001", CustomerId = 1, Lines = lines.ToList(),
            });

    private Task<SalesOrderResponseDto> Update(params SalesOrderLineDto[] lines) =>
        new UpdateSalesOrderUseCase(_repo.Object, _productRepo.Object, _warehouseRepo.Object, _stockRepo.Object,
                _uow.Object, Mock.Of<ILogger<UpdateSalesOrderUseCase>>())
            .ExecuteAsync(1, new UpdateSalesOrderRequestDto
            {
                DocumentNumber = "BH00001", CustomerId = 1, Lines = lines.ToList(),
            });

    private Task<SalesOrderResponseDto> Confirm() =>
        new ConfirmSalesOrderUseCase(_repo.Object, _productRepo.Object, _stockRepo.Object, _uow.Object,
            Mock.Of<ILogger<ConfirmSalesOrderUseCase>>()).ExecuteAsync(1);

    [Fact]
    public async Task Create_DeductsPaidAndPromotionLines()
    {
        await Create(Dto(10, promo: false), Dto(3, promo: true));
        Assert.Equal(87, _stock);
        Assert.Equal(87, _product.StockQuantity);
    }

    [Fact]
    public async Task Create_PromotionOnly_WithoutStock_IsHeld()
    {
        SetStock(0);
        var result = await Create(Dto(1, promo: true));
        Assert.NotNull(result.StockWarning);
        Assert.Equal(0, _stock);
    }

    [Fact]
    public async Task Create_SameProductPaidAndPromotion_ChecksTotal()
    {
        SetStock(11);
        var result = await Create(Dto(10, promo: false), Dto(3, promo: true));
        Assert.NotNull(result.StockWarning);
        Assert.Contains("cần 13", result.StockWarning);
        Assert.Equal(11, _stock);
    }

    [Fact]
    public async Task Create_SameProductPaidAndPromotion_ExactStock_Succeeds()
    {
        SetStock(13);
        var result = await Create(Dto(10, promo: false), Dto(3, promo: true));
        Assert.Null(result.StockWarning);
        Assert.Equal(0, _stock);
    }

    [Fact]
    public async Task Confirm_DeductsPromotionLines()
    {
        Existing(SalesOrderStatus.Held, (10, false), (3, true));
        await Confirm();
        Assert.Equal(87, _stock);
    }

    [Fact]
    public async Task Confirm_SameProductPaidAndPromotion_ChecksTotal()
    {
        SetStock(11);
        Existing(SalesOrderStatus.Held, (10, false), (3, true));
        var result = await Confirm();
        Assert.NotNull(result.StockWarning);
        Assert.Equal(11, _stock);
    }

    [Fact]
    public async Task Unconfirm_RestoresPromotionLines()
    {
        SetStock(87);
        Existing(SalesOrderStatus.Normal, (10, false), (3, true));
        await new UnconfirmSalesOrderUseCase(_repo.Object, _productRepo.Object, _stockRepo.Object, _uow.Object,
            Mock.Of<ILogger<UnconfirmSalesOrderUseCase>>()).ExecuteAsync(1);
        Assert.Equal(100, _stock);
    }

    [Fact]
    public async Task Delete_PostedOrder_RestoresPromotionLines()
    {
        SetStock(87);
        Existing(SalesOrderStatus.Normal, (10, false), (3, true));
        await new DeleteSalesOrderUseCase(_repo.Object, _productRepo.Object, _stockRepo.Object, _uow.Object,
            Mock.Of<ILogger<DeleteSalesOrderUseCase>>()).ExecuteAsync(1);
        Assert.Equal(100, _stock);
    }

    [Fact]
    public async Task Delete_HeldOrder_DoesNotTouchStock()
    {
        Existing(SalesOrderStatus.Held, (3, true));
        await new DeleteSalesOrderUseCase(_repo.Object, _productRepo.Object, _stockRepo.Object, _uow.Object,
            Mock.Of<ILogger<DeleteSalesOrderUseCase>>()).ExecuteAsync(1);
        Assert.Equal(100, _stock);
    }

    [Fact]
    public async Task Update_PostedOrder_RestoresOldAndDeductsNewPromotion()
    {
        SetStock(87);
        Existing(SalesOrderStatus.Normal, (10, false), (3, true));
        await Update(Dto(10, promo: false), Dto(5, promo: true));
        Assert.Equal(85, _stock);
    }

    [Fact]
    public async Task Update_SameProductPaidAndPromotion_ChecksTotal()
    {
        SetStock(11);
        Existing(SalesOrderStatus.Held);
        var result = await Update(Dto(10, promo: false), Dto(3, promo: true));
        Assert.NotNull(result.StockWarning);
        Assert.Equal(11, _stock);
    }
}
