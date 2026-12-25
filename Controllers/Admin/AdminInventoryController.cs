using FloreriaBautista.Models.DTOs.Common;
using FloreriaBautista.Models.DTOs.Inventory;
using FloreriaBautista.Services;
using FloreriaBautista.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloreriaBautista.Controllers.Admin;

[ApiController]
[Tags("2. Operaciones y Ventas")]
[Route("api/admin/inventory")]
[Authorize(Roles = "ADMIN,EMPLEADO")]
public class AdminInventoryController : ControllerBase
{
    private readonly IInventoryService _inventoryService;
    private readonly IForecastService  _forecastService;

    public AdminInventoryController(IInventoryService inventoryService, IForecastService forecastService)
    {
        _inventoryService = inventoryService;
        _forecastService  = forecastService;
    }

    // GET /api/admin/inventory/kpis
    [HttpGet("kpis")]
    public async Task<IActionResult> ObtenerKpis()
    {
        var kpis = await _inventoryService.ObtenerKpisAsync();
        return Ok(ApiResponseDto<InventoryKpisDto>.Ok(kpis));
    }

    // GET /api/admin/inventory/index — lectura completa para el front en memoria
    [HttpGet("index")]
    public async Task<IActionResult> Indice()
    {
        var resultado = await _inventoryService.ListarIndiceAsync();
        return Ok(ApiResponseDto<IndexResultDto<InventoryIndexDto>>.Ok(resultado));
    }

    // GET /api/admin/inventory/delta?desde=<ISO-8601> — solo lo cambiado
    [HttpGet("delta")]
    public async Task<IActionResult> Delta([FromQuery] DateTime? desde)
    {
        var resultado = await _inventoryService.ListarDeltaAsync(FechaHelper.DesdeDelta(desde));
        return Ok(ApiResponseDto<IndexResultDto<InventoryIndexDto>>.Ok(resultado));
    }

    // GET /api/admin/inventory?tipo=FLOR&bajoMinimo=true&busqueda=rosa
    [HttpGet]
    public async Task<IActionResult> Listar(
        [FromQuery] string? tipo,
        [FromQuery] bool?   bajoMinimo,
        [FromQuery] string? busqueda,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        [FromQuery] string? sucursal = null) // COMPAT-SUCURSAL-1.1.1: sinónimo de tipo
    {
        // COMPAT-SUCURSAL-1.1.1: la app 1.1.1 manda ?sucursal=; si llegan los dos, manda tipo.
        if (string.IsNullOrWhiteSpace(tipo)) tipo = sucursal;

        var resultado = await _inventoryService.ListarAsync(tipo, bajoMinimo, busqueda, page, size);
        return Ok(ApiResponseDto<PagedResultDto<InventoryItemDto>>.Ok(resultado));
    }

    // GET /api/admin/inventory/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detalle(Guid id)
    {
        var item = await _inventoryService.ObtenerAsync(id);
        return Ok(ApiResponseDto<InventoryItemDto>.Ok(item));
    }

    // POST /api/admin/inventory
    [HttpPost]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Crear([FromBody] CreateInventoryItemDto request)
    {
        var item = await _inventoryService.CrearAsync(request);
        return Ok(ApiResponseDto<InventoryItemDto>.Ok(item, "Insumo creado correctamente."));
    }

    // POST /api/admin/inventory/{id} (Actualizar / Borrado lógico)
    [HttpPost("{id:guid}")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Actualizar(Guid id, [FromBody] UpdateInventoryItemDto request)
    {
        var item = await _inventoryService.ActualizarAsync(id, request);
        return Ok(ApiResponseDto<InventoryItemDto>.Ok(item, "Insumo actualizado correctamente."));
    }

    // POST /api/admin/inventory/{id}/delete (baja lógica: Activo = false, conserva historial)
    [HttpPost("{id:guid}/delete")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Eliminar(Guid id)
    {
        await _inventoryService.EliminarAsync(id);
        return Ok(ApiResponseDto<object>.Ok(new { }, "Insumo eliminado correctamente."));
    }

    // POST /api/admin/inventory/movements
    [HttpPost("movements")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> RegistrarMovimiento([FromBody] RegisterMovementRequestDto request)
    {
        var usuarioId = ObtenerUsuarioId();
        if (usuarioId == null) return Unauthorized();
        var movimiento = await _inventoryService.RegistrarMovimientoAsync(request, usuarioId.Value);
        return Ok(ApiResponseDto<InventoryMovementDto>.Ok(movimiento, "Movimiento registrado."));
    }

    // GET /api/admin/inventory/movements?inventoryItemId=xxx
    [HttpGet("movements")]
    public async Task<IActionResult> ListarMovimientos(
        [FromQuery] Guid? inventoryItemId,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20)
    {
        var resultado = await _inventoryService.ListarMovimientosAsync(inventoryItemId, page, size);
        return Ok(ApiResponseDto<PagedResultDto<InventoryMovementDto>>.Ok(resultado));
    } 
    
    // GET /api/admin/inventory/{id}/history
    [HttpGet("{id:guid}/history")]
    public async Task<IActionResult> ObtenerHistorial(Guid id)
    {
        var historial = await _inventoryService.ObtenerHistorialAsync(id);
        return Ok(ApiResponseDto<InventoryHistoryDto>.Ok(historial));
    }

    // GET /api/admin/inventory/{id}/prediccion-surtido
    // Propuesta 1 (modelos predictivos): cantidad sugerida a surtir la próxima semana,
    // calculada por regresión lineal sobre el consumo semanal + módulo de temporada.
    // Solo ADMIN (decisión #8, 2026-10-27; plan §10).
    [HttpGet("{id:guid}/prediccion-surtido")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ObtenerPrediccionSurtido(Guid id)
    {
        var prediccion = await _inventoryService.ObtenerPrediccionSurtidoAsync(id);
        return Ok(ApiResponseDto<SupplyForecastDto>.Ok(prediccion));
    }

    // GET /api/admin/inventory/reabastecimiento
    // Propuesta 1 (modelos predictivos): lista de insumos a surtir, cada uno con el consumo
    // predicho por el modelo y la cantidad sugerida a comprar la próxima semana.
    // Solo ADMIN (decisión #8, 2026-10-27; plan §10).
    [HttpGet("reabastecimiento")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> ObtenerReabastecimiento([FromQuery] bool refresh = false)
    {
        var lista = await _inventoryService.ObtenerReabastecimientoAsync(refresh);
        return Ok(ApiResponseDto<List<SupplyReplenishmentItemDto>>.Ok(lista));
    }

    // POST /api/admin/inventory/snapshots
    [HttpPost("snapshots")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> RegistrarSnapshot()
    {
        await _inventoryService.RegistrarSnapshotDiarioAsync();
        return Ok(ApiResponseDto<object>.Ok(new { }, "Snapshot diario registrado con éxito."));
    }

    // GET /api/admin/inventory/{id}/forecast
    // Solo ADMIN (decisión #8, 2026-10-27; plan §10).
    [HttpGet("{id:guid}/forecast")]
    [Authorize(Roles = "ADMIN")]
    public async Task<IActionResult> Forecast(Guid id)
    {
        var result = await _forecastService.GenerarRecomendacionAsync(id);
        return Ok(ApiResponseDto<ForecastResultDto>.Ok(result));
    }

    private Guid? ObtenerUsuarioId()
    {
        var claim = User.FindFirst("sub")?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
