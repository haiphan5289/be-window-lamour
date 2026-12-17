using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Lamour.Application.Features.Products.Repositories;
using Lamour.Application.Features.Warehouse.UseCases;
using Lamour.Application.Features.WarehouseReceipts.Dtos;
using Lamour.Application.Features.WarehouseReceipts.UseCases;
using Lamour.Application.Features.Warehouses.Repositories;
using Lamour.Domain.Entities;
using Lamour.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace Lamour.Infrastructure.UseCases;

// Đọc thẳng file "TỔNG HỢP TỒN KHO" xuất từ MISA:
//   "Tên kho : Hàng Hóa (65 )"  ← dòng mở đầu 1 kho
//   | Mã hàng | Tên hàng | ĐVT | Số lượng cuối kỳ | Giá trị |
// Đưa tồn từng kho VỀ ĐÚNG số trong file tại ngày chốt (phiếu nhập kho đã ghi sổ): thiếu thì nhập
// thêm, thừa thì điều chỉnh giảm (phiếu riêng, số lượng âm) — nhập lại cùng file không bị cộng đôi;
// chứng từ sau ngày chốt được giữ nguyên.
public class ImportOpeningStockUseCase : IImportOpeningStockUseCase
{
    private const string WarehousePrefix = "ten kho";

    private readonly IWarehouseRepository _warehouseRepo;
    private readonly IProductRepository _productRepo;
    private readonly IGetInventorySummaryUseCase _getSummary;
    private readonly ICreateWarehouseReceiptUseCase _createReceipt;
    private readonly IConfirmWarehouseReceiptUseCase _confirmReceipt;
    private readonly ILogger<ImportOpeningStockUseCase> _logger;

    public ImportOpeningStockUseCase(
        IWarehouseRepository warehouseRepo,
        IProductRepository productRepo,
        IGetInventorySummaryUseCase getSummary,
        ICreateWarehouseReceiptUseCase createReceipt,
        IConfirmWarehouseReceiptUseCase confirmReceipt,
        ILogger<ImportOpeningStockUseCase> logger)
    {
        _warehouseRepo  = warehouseRepo;
        _productRepo    = productRepo;
        _getSummary     = getSummary;
        _createReceipt  = createReceipt;
        _confirmReceipt = confirmReceipt;
        _logger         = logger;
    }

    private sealed record FileRow(int RowNumber, string Warehouse, string Code, string Name, int Quantity, decimal Value);

    public async Task<OpeningStockImportResultDto> ExecuteAsync(
        Stream excelStream, DateOnly cutoffDate, bool apply, CancellationToken ct = default)
    {
        var result   = new OpeningStockImportResultDto { CutoffDate = cutoffDate };
        var fileRows = ReadFile(excelStream, result.Errors);

        var warehouses = (await _warehouseRepo.GetAllAsync(ct))
            .GroupBy(w => Normalize(w.Name)).ToDictionary(g => g.Key, g => g.First());
        var products = (await _productRepo.GetAllAsync(ct))
            .Where(p => !string.IsNullOrWhiteSpace(p.Code))
            .GroupBy(p => p.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var receipts = new List<(string Warehouse, CreateWarehouseReceiptRequestDto Request)>();

        foreach (var group in fileRows.GroupBy(r => Normalize(r.Warehouse)))
        {
            if (!warehouses.TryGetValue(group.Key, out var warehouse))
            {
                result.Errors.Add($"Không có kho \"{group.First().Warehouse}\" trong phần mềm.");
                continue;
            }

            // Tồn đầu của kỳ bắt đầu từ hôm sau ngày chốt = tồn cuối ngày chốt.
            var current = (await _getSummary.ExecuteAsync(
                    cutoffDate.AddDays(1), new DateOnly(2999, 12, 31), [warehouse.Id], ct: ct))
                .ToDictionary(i => i.ProductId, i => i.OpeningQty);

            var lines     = new List<CreateWarehouseReceiptLineDto>();
            var decreases = new List<CreateWarehouseReceiptLineDto>();
            var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in group)
            {
                if (!seen.Add(row.Code))
                {
                    result.Errors.Add($"Dòng {row.RowNumber}: mã {row.Code} bị lặp trong kho {warehouse.Name}.");
                    continue;
                }
                if (!products.TryGetValue(row.Code, out var product))
                {
                    result.Errors.Add($"Dòng {row.RowNumber}: không có mã {row.Code} ({row.Name}) trong danh mục hàng hóa.");
                    continue;
                }
                if (!product.IsActive)
                {
                    result.Errors.Add($"Dòng {row.RowNumber}: mã {row.Code} ({product.Name}) đã ngưng kinh doanh.");
                    continue;
                }
                // Cùng mã nhưng khác tên ⇒ có thể là 2 mặt hàng khác nhau — chặn để không cộng nhầm tồn.
                if (Normalize(product.Name) != Normalize(row.Name))
                {
                    result.Errors.Add($"Dòng {row.RowNumber}: mã {row.Code} trong file là \"{row.Name}\" nhưng phần mềm là \"{product.Name}\".");
                    continue;
                }

                current.TryGetValue(product.Id, out var currentQty);
                var delta = row.Quantity - currentQty;

                result.Rows.Add(new OpeningStockRowDto
                {
                    WarehouseName = warehouse.Name,
                    ProductCode   = row.Code,
                    ProductName   = product.Name,
                    CurrentQty    = currentQty,
                    FileQty       = row.Quantity,
                    DeltaQty      = delta,
                });

                if (delta == 0) continue;

                // File có giá trị thì lấy đơn giá theo file, không thì theo giá vốn của hàng hóa.
                var unitPrice = row.Value > 0 && row.Quantity > 0
                    ? Math.Round(row.Value / row.Quantity, 2)
                    : product.CostPrice;

                // delta > 0: nhập thêm; delta < 0: điều chỉnh giảm (số lượng và thành tiền âm).
                (delta > 0 ? lines : decreases).Add(new CreateWarehouseReceiptLineDto
                {
                    ProductId     = product.Id,
                    WarehouseId   = warehouse.Id,
                    Quantity      = delta,
                    UnitPrice     = unitPrice,
                    Amount        = unitPrice * delta,
                    DebitAccount  = "1561",
                    CreditAccount = "411",
                });
            }

            var date = cutoffDate.ToDateTime(TimeOnly.MinValue);
            if (lines.Count > 0)
                receipts.Add((warehouse.Name, new CreateWarehouseReceiptRequestDto
                {
                    ReceiptType    = (int)WarehouseReceiptType.Other,
                    AccountingDate = date,
                    DocumentDate   = date,
                    Description    = $"Tồn đầu kỳ - {warehouse.Name}",
                    Lines          = lines,
                }));
            if (decreases.Count > 0)
                receipts.Add((warehouse.Name, new CreateWarehouseReceiptRequestDto
                {
                    ReceiptType    = (int)WarehouseReceiptType.Other,
                    AccountingDate = date,
                    DocumentDate   = date,
                    Description    = $"Điều chỉnh giảm tồn đầu kỳ - {warehouse.Name}",
                    Lines          = decreases,
                }));
        }

        if (!apply) return result;

        if (result.Errors.Count > 0)
            throw new DomainException($"File còn {result.Errors.Count} lỗi, chưa nhập gì. {result.Errors[0]}");

        foreach (var (warehouseName, request) in receipts)
        {
            var created = await _createReceipt.ExecuteAsync(request, ct);
            await _confirmReceipt.ExecuteAsync(created.Id, ct);
            result.ReceiptNumbers.Add(created.ReceiptNumber);
            _logger.LogInformation("Imported opening stock {ReceiptNumber} warehouse={Warehouse} lines={Count}",
                created.ReceiptNumber, warehouseName, request.Lines.Count);
        }

        result.Applied = true;
        return result;
    }

    private static List<FileRow> ReadFile(Stream stream, List<string> errors)
    {
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(stream); }
        catch (Exception) { throw new DomainException("Không đọc được file. Hãy chọn file Excel .xlsx."); }

        using (workbook)
        {
            var rows      = new List<FileRow>();
            var warehouse = "";

            foreach (var row in workbook.Worksheet(1).RowsUsed())
            {
                var first = row.Cell(1).GetString().Trim();
                if (Normalize(first).StartsWith(WarehousePrefix, StringComparison.Ordinal))
                {
                    // "Tên kho : Hàng Hóa (65 )" → "Hàng Hóa"
                    var name = first[(first.IndexOf(':') + 1)..];
                    var paren = name.LastIndexOf('(');
                    warehouse = (paren > 0 ? name[..paren] : name).Trim();
                    continue;
                }

                var code        = row.Cell(2).GetString().Trim();
                var productName = row.Cell(3).GetString().Trim();
                // Bỏ tiêu đề, dòng trống và dòng "Số dòng = N".
                if (warehouse.Length == 0 || code.Length == 0 || productName.Length == 0) continue;
                if (Normalize(code) == "ma hang") continue;

                if (!row.Cell(5).TryGetValue(out decimal quantity) || quantity < 0 || quantity != Math.Truncate(quantity)
                    || quantity > int.MaxValue)
                {
                    errors.Add($"Dòng {row.RowNumber()}: số lượng của mã {code} phải là số nguyên không âm.");
                    continue;
                }
                row.Cell(6).TryGetValue(out decimal value);

                rows.Add(new FileRow(row.RowNumber(), warehouse, code, productName, (int)quantity, value));
            }

            if (rows.Count == 0 && errors.Count == 0)
                throw new DomainException("File không đúng mẫu \"Tổng hợp tồn kho\" (không thấy dòng \"Tên kho : …\" và mặt hàng).");

            return rows;
        }
    }

    // So tên không phân biệt hoa thường, dấu và khoảng trắng thừa ("Hàng Hóa" = "Hàng hoá").
    private static string Normalize(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c == 'đ' ? 'd' : c);
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
