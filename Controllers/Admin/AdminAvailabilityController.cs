using FloreriaBautista.Models.DTOs.Common;
using FloreriaBautista.Models.DTOs.Inventory;
using FloreriaBautista.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloreriaBautista.Controllers.Admin;

[ApiController]
[Tags("2. Operaciones y Ventas")]
[Route("api/admin/availability")]
[Authorize(Roles = "ADMIN,EMPLEADO")]
public class AdminAvailabilityController : ControllerBase
{
    private readonly IAvailabilityService _availability;

    public AdminAvailabilityController(IAvailabilityService availability)
    {
        _availability = availability;
    }

    [HttpGet("supply-cycle")]
    public async Task<IActionResult> CicloAbastecimiento()
    {
        var result = await _availability.ObtenerCicloAbastecimientoAsync();
        return Ok(ApiResponseDto<SupplyCycleDto>.Ok(result));
    }
}
