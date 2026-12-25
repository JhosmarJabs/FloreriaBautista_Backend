using FloreriaBautista.Models.DTOs.Inventory;

namespace FloreriaBautista.Services.Interfaces;

public interface IAvailabilityService
{
    Task<SupplyCycleDto> ObtenerCicloAbastecimientoAsync();
}
