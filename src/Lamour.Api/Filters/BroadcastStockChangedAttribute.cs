using Lamour.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Lamour.Api.Filters;

// Gắn lên controller có thao tác làm đổi tồn kho: sau mỗi request ghi, bắn "ProductsBulkChanged" để
// mọi máy WPF bỏ cache sản phẩm (kèm SL tồn) và nạp lại số mới ở lần dùng kế tiếp.
public sealed class BroadcastStockChangedAttribute : TypeFilterAttribute
{
    public BroadcastStockChangedAttribute() : base(typeof(Filter)) { }

    private sealed class Filter : IAsyncActionFilter
    {
        private readonly INotificationBroadcaster _broadcaster;
        private readonly ILogger<Filter> _logger;

        public Filter(INotificationBroadcaster broadcaster, ILogger<Filter> logger)
        {
            _broadcaster = broadcaster;
            _logger      = logger;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            await next();

            var method = context.HttpContext.Request.Method;
            if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)) return;

            // Bắn cả khi action lỗi: có thao tác ghi nhiều bước, có thể đã đổi tồn một phần; bắn thừa vô hại.
            // Không dùng token của request: client ngắt kết nối thì các máy khác vẫn phải được báo.
            try
            {
                await _broadcaster.ProductsBulkChangedAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not broadcast ProductsBulkChanged after {Method} {Path}",
                    method, context.HttpContext.Request.Path);
            }
        }
    }
}
