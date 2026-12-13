using System.Text.Json.Serialization;

namespace Lamour.Application.Features.WarehouseReceipts.Dtos;

// Kết quả xem trước / nhập tồn kho đầu kỳ từ file "Tổng hợp tồn kho" của MISA.
public class OpeningStockImportResultDto
{
    [JsonPropertyName("applied")]         public bool Applied { get; set; }
    [JsonPropertyName("cutoff_date")]     public DateOnly CutoffDate { get; set; }
    [JsonPropertyName("rows")]            public List<OpeningStockRowDto> Rows { get; set; } = new();
    // Lỗi chặn việc nhập (thiếu kho, thiếu mã…) — còn lỗi thì không ghi gì.
    [JsonPropertyName("errors")]          public List<string> Errors { get; set; } = new();
    [JsonPropertyName("warnings")]        public List<string> Warnings { get; set; } = new();
    [JsonPropertyName("receipt_numbers")] public List<string> ReceiptNumbers { get; set; } = new();
}

public class OpeningStockRowDto
{
    [JsonPropertyName("warehouse_name")] public string WarehouseName { get; set; } = "";
    [JsonPropertyName("product_code")]   public string ProductCode { get; set; } = "";
    [JsonPropertyName("product_name")]   public string ProductName { get; set; } = "";
    [JsonPropertyName("current_qty")]    public int CurrentQty { get; set; }
    [JsonPropertyName("file_qty")]       public int FileQty { get; set; }
    [JsonPropertyName("delta_qty")]      public int DeltaQty { get; set; }
}
