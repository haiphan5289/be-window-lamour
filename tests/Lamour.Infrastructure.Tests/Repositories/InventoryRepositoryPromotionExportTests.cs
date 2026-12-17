using Lamour.Domain.Entities;
using Lamour.Infrastructure.Persistence;
using Lamour.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lamour.Infrastructure.Tests.Repositories;

// Hàng khuyến mại phải nằm trong cột Xuất kho và Sổ chi tiết vật tư như hàng bán.
public class InventoryRepositoryPromotionExportTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly InventoryRepository _sut;

    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To   = new(2026, 12, 31);

    public InventoryRepositoryPromotionExportTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        _sut = new InventoryRepository(_db);

        var date = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        _db.Products.Add(new Product { Id = 1, Code = "20", Name = "PH Balance", Unit = "Chai" });
        _db.Warehouses.Add(new Warehouse { Id = 4, Code = "HH", Name = "Hàng hóa" });
        _db.Customers.Add(new Customer { Id = 1, Code = "KH1", Name = "Spa" });
        _db.SalesOrders.Add(new SalesOrder
        {
            DocumentNumber = "BH-001", AccountingDate = date, DocumentDate = date, CustomerId = 1,
            Lines = new List<SalesOrderLine>
            {
                new() { ProductId = 1, WarehouseId = 4, Quantity = 10, IsPromotion = false },
                new() { ProductId = 1, WarehouseId = 4, Quantity = 3,  IsPromotion = true  },
            },
        });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ExportQtyByProduct_IncludesPromotion()
        => Assert.Equal(13, (await _sut.GetExportQtyByProductAsync(From, To))[1]);

    [Fact]
    public async Task ExportQtyByWarehouseProduct_IncludesPromotion()
        => Assert.Equal(13, (await _sut.GetExportQtyByWarehouseProductAsync(From, To))[(4, 1)]);

    [Fact]
    public async Task TransactionLines_IncludePromotion()
    {
        var lines = (await _sut.GetTransactionLinesByProductAsync(1, From, To)).ToList();
        Assert.Equal(13, lines.Sum(l => l.ExportQty));
    }
}
