using System.Text.Json.Serialization;

namespace Lamour.Application.Features.Sales.Dtos;

public class SalesOrderReportLineDto
{
    [JsonPropertyName("order_id")]         public int      OrderId         { get; set; }
    [JsonPropertyName("document_number")]  public string   DocumentNumber  { get; set; } = "";
    [JsonPropertyName("accounting_date")]  public DateTime AccountingDate  { get; set; }
    [JsonPropertyName("document_date")]    public DateTime DocumentDate    { get; set; }
    [JsonPropertyName("description")]      public string?  Description     { get; set; }
    [JsonPropertyName("customer_id")]      public int      CustomerId      { get; set; }
    [JsonPropertyName("customer_code")]    public string   CustomerCode    { get; set; } = "";
    [JsonPropertyName("customer_name")]    public string   CustomerName    { get; set; } = "";
    [JsonPropertyName("employee_id")]      public int?     EmployeeId      { get; set; }
    [JsonPropertyName("employee_name")]    public string?  EmployeeName    { get; set; }
    [JsonPropertyName("product_id")]       public int      ProductId       { get; set; }
    [JsonPropertyName("product_code")]     public string   ProductCode     { get; set; } = "";
    [JsonPropertyName("product_name")]     public string   ProductName     { get; set; } = "";
    [JsonPropertyName("unit")]             public string   Unit            { get; set; } = "";
    [JsonPropertyName("category")]         public string?  Category        { get; set; }
    [JsonPropertyName("quantity")]         public int      Quantity        { get; set; }
    [JsonPropertyName("unit_price")]       public decimal  UnitPrice       { get; set; }
    [JsonPropertyName("discount_rate")]    public decimal  DiscountRate    { get; set; }
    [JsonPropertyName("amount")]           public decimal  Amount          { get; set; }
    [JsonPropertyName("tax_rate")]         public decimal  TaxRate         { get; set; }
    [JsonPropertyName("tax_amount")]       public decimal  TaxAmount       { get; set; }

    // 2026-12-02: bộ cột mới khớp "Sổ chi tiết bán hàng" của MISA. Công thức GIỐNG HỆT
    // GetSalesOrderSummaryReportUseCase để tổng sổ chi tiết khớp báo cáo tổng hợp:
    //  - SalesAmount    = Quantity × UnitPrice (dòng thủ công IsAmountManual: lấy thẳng Amount)
    //  - DiscountAmount = SalesAmount × DiscountRate / 100 (dòng thủ công: 0); dòng TRẢ LẠI mang
    //                     giá trị ÂM (chiết khấu đã cấp được hoàn lại)
    //  - ReturnQuantity / ReturnValue chỉ có ở dòng trả lại (IsReturn = true), ReturnValue là giá trị
    //    gộp trước chiết khấu (SalesReturnLine.Amount).
    // Dòng trả lại: Quantity = 0, SalesAmount = 0; OrderId là Id của chứng từ TRẢ LẠI (không phải
    // SalesOrder) nên client không mở popup Chứng từ bán hàng cho dòng này.
    [JsonPropertyName("is_return")]        public bool     IsReturn        { get; set; }
    [JsonPropertyName("sales_amount")]     public decimal  SalesAmount     { get; set; }
    [JsonPropertyName("discount_amount")]  public decimal  DiscountAmount  { get; set; }
    [JsonPropertyName("return_quantity")]  public int      ReturnQuantity  { get; set; }
    [JsonPropertyName("return_value")]     public decimal  ReturnValue     { get; set; }
}
