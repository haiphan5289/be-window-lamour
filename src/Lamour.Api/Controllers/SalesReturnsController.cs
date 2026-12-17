using Lamour.Application.Features.SalesReturn.Dtos;
using Lamour.Application.Features.SalesReturn.UseCases;
// TODO: [Authorize] — add back when WPF client wires up Bearer token for this endpoint
using Microsoft.AspNetCore.Mvc;

namespace Lamour.Api.Controllers;

[ApiController]
[Route("api/v1/sales-returns")]
[Lamour.Api.Filters.BroadcastStockChanged]
public class SalesReturnsController : ControllerBase
{
    private readonly IGetSalesReturnsUseCase        _getAll;
    private readonly IGetSalesReturnByIdUseCase     _getById;
    private readonly IGetNextSalesReturnCodeUseCase _getNextCode;
    private readonly ICreateSalesReturnUseCase      _create;
    private readonly IUpdateSalesReturnUseCase      _update;
    private readonly IDeleteSalesReturnUseCase      _delete;
    private readonly IConfirmSalesReturnUseCase     _confirm;
    private readonly IUnconfirmSalesReturnUseCase   _unconfirm;
    private readonly ICreateSalesReturnWarehouseReceiptUseCase _createWarehouseReceipt;
    private readonly IDuplicateSalesReturnUseCase   _duplicate;

    public SalesReturnsController(
        IGetSalesReturnsUseCase        getAll,
        IGetSalesReturnByIdUseCase     getById,
        IGetNextSalesReturnCodeUseCase getNextCode,
        ICreateSalesReturnUseCase      create,
        IUpdateSalesReturnUseCase      update,
        IDeleteSalesReturnUseCase      delete,
        IConfirmSalesReturnUseCase     confirm,
        IUnconfirmSalesReturnUseCase   unconfirm,
        ICreateSalesReturnWarehouseReceiptUseCase createWarehouseReceipt,
        IDuplicateSalesReturnUseCase   duplicate)
    {
        _getAll      = getAll;
        _getById     = getById;
        _getNextCode = getNextCode;
        _create      = create;
        _update      = update;
        _delete      = delete;
        _confirm     = confirm;
        _unconfirm   = unconfirm;
        _createWarehouseReceipt = createWarehouseReceipt;
        _duplicate   = duplicate;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] DateTime? from_date, [FromQuery] DateTime? to_date, [FromQuery] string? search, CancellationToken ct)
        => Ok(await _getAll.ExecuteAsync(from_date, to_date, search, ct));

    [HttpGet("next-code")]
    public async Task<IActionResult> GetNextCode(CancellationToken ct)
        => Ok(new { code = await _getNextCode.ExecuteAsync(ct) });

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var result = await _getById.ExecuteAsync(id, ct);
        return result is null ? NotFound() : Ok(result);
    }

    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateSalesReturnRequestDto request, CancellationToken ct)
    {
        var result = await _create.ExecuteAsync(request, ct);
        return Created($"/api/v1/sales-returns/{result.Id}", result);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id, [FromBody] UpdateSalesReturnRequestDto request, CancellationToken ct)
        => Ok(await _update.ExecuteAsync(id, request, ct));

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await _delete.ExecuteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:int}/confirm")]
    public async Task<IActionResult> Confirm(int id, CancellationToken ct)
        => Ok(await _confirm.ExecuteAsync(id, ct));

    [HttpPost("{id:int}/unconfirm")]
    public async Task<IActionResult> Unconfirm(int id, CancellationToken ct)
        => Ok(await _unconfirm.ExecuteAsync(id, ct));

    [HttpPost("{id:int}/create-warehouse-receipt")]
    public async Task<IActionResult> CreateWarehouseReceipt(int id, CancellationToken ct)
    {
        var result = await _createWarehouseReceipt.ExecuteAsync(id, ct);
        return Created($"/api/v1/warehouse-receipts/{result.Id}", result);
    }

    [HttpPost("{id:int}/duplicate")]
    public async Task<IActionResult> Duplicate(int id, CancellationToken ct)
    {
        var result = await _duplicate.ExecuteAsync(id, ct);
        return Created($"/api/v1/sales-returns/{result.Id}", result);
    }
}
