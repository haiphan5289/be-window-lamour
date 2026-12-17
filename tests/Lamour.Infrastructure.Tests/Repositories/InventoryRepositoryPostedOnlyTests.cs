using Lamour.Domain.Entities;
using Lamour.Infrastructure.Persistence;
using Lamour.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lamour.Infrastructure.Tests.Repositories;

// Chứng từ Treo/Nháp chưa đụng tồn kho nên không được tính vào Xuất kho và Sổ chi tiết vật tư.
public class InventoryRepositoryPostedOnlyTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly InventoryRepository _sut;

    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To   = new(2026, 12, 31);
    private static readonly DateTime Date = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);

    public InventoryRepositoryPostedOnlyTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        _sut = new InventoryRepository(_db);

        _db.Products.Add(new Product { Id = 1, Code = "20", Name = "PH Balance", Unit = "Chai" });
        _db.Warehouses.Add(new Warehouse { Id = 4, Code = "HH", Name = "Hàng hóa" });
        _db.Customers.Add(new Customer { Id = 1, Code = "KH1", Name = "Spa" });

        AddOrder("BH-POSTED", SalesOrderStatus.Normal, 10);
        AddOrder("BH-HELD",   SalesOrderStatus.Held,   100);
        AddOrder("BH-DRAFT",  SalesOrderStatus.Draft,  1000);
        AddReturn("BTL-POSTED", SalesReturnStatus.Confirmed, 3);
        AddReturn("BTL-HELD",   SalesReturnStatus.Held,      30);
        AddReturn("BTL-DRAFT",  SalesReturnStatus.Draft,     300);
        _db.SaveChanges();
    }

    private void AddOrder(string number, SalesOrderStatus status, int qty) =>
        _db.SalesOrders.Add(new SalesOrder
        {
            DocumentNumber = number, AccountingDate = Date, DocumentDate = Date, CustomerId = 1, Status = status,
            Lines = new List<SalesOrderLine> { new() { ProductId = 1, WarehouseId = 4, Quantity = qty } },
        });

    private void AddReturn(string number, SalesReturnStatus status, int qty) =>
        _db.SalesReturns.Add(new SalesReturn
        {
            DocumentNumber = number, AccountingDate = Date, DocumentDate = Date, CustomerId = 1, Status = status,
            Lines = new List<SalesReturnLine> { new() { ProductId = 1, WarehouseId = 4, Quantity = qty } },
        });

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ExportQtyByProduct_CountsPostedDocumentsOnly()
        => Assert.Equal(7, (await _sut.GetExportQtyByProductAsync(From, To))[1]);

    [Fact]
    public async Task ExportQtyByWarehouseProduct_CountsPostedDocumentsOnly()
        => Assert.Equal(7, (await _sut.GetExportQtyByWarehouseProductAsync(From, To))[(4, 1)]);

    [Fact]
    public async Task TransactionLines_ShowPostedDocumentsOnly()
    {
        var lines = (await _sut.GetTransactionLinesByProductAsync(1, From, To)).ToList();
        Assert.Equal(10, lines.Sum(l => l.ExportQty));
        Assert.Equal(3, lines.Sum(l => l.ImportQty));
    }
}
