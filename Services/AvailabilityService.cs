using FloreriaBautista.Data;
using FloreriaBautista.Models.DTOs.Inventory;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FloreriaBautista.Services;

/// <summary>Calendario de compra de insumos: próximo abastecimiento y su corte. No lee ventas ni existencias.</summary>
public class AvailabilityService : IAvailabilityService
{
    private readonly AppDbContext  _context;
    private readonly IFechaHelper  _fechas;
    private readonly IMemoryCache  _cache;
    private readonly ILogger<AvailabilityService> _logger;

    private const string CacheSupplySettings = "supply-settings:v1";
    private static readonly TimeSpan TtlSettings = TimeSpan.FromMinutes(5);

    public AvailabilityService(
        AppDbContext context, IFechaHelper fechas,
        IMemoryCache cache, ILogger<AvailabilityService> logger)
    {
        _context = context;
        _fechas  = fechas;
        _cache   = cache;
        _logger  = logger;
    }

    // ── Ciclo de abastecimiento ──────────────────────────────────────

    public async Task<SupplyCycleDto> ObtenerCicloAbastecimientoAsync()
    {
        var settings = await ObtenerSettingsAsync();
        var hoy = _fechas.HoyLocal();
        var ahora = _fechas.AhoraLocal();
        var proximo = ProximoDiaAbastecimiento(hoy, settings.DiaAbastecimiento);
        var cutoff = CutoffDateTime(proximo, settings.DiaCutoff, settings.HoraCutoff);

        return new SupplyCycleDto
        {
            ProximoAbastecimiento = proximo,
            Cutoff                = CorteAUtc(cutoff),
            EstadoActual          = ahora < cutoff ? "ABIERTO" : "CERRADO"
        };
    }

    // ── Helpers privados ─────────────────────────────────────────────

    internal async Task<SupplySettings> ObtenerSettingsAsync()
    {
        if (_cache.TryGetValue(CacheSupplySettings, out SupplySettings? cached) && cached is not null)
            return cached;

        var settings = await _context.SupplySettings.FindAsync(1)
            ?? new SupplySettings();

        _cache.Set(CacheSupplySettings, settings, TtlSettings);
        return settings;
    }

    internal static DateOnly ProximoDiaAbastecimiento(DateOnly hoy, int diaAbastecimiento)
    {
        var diasHasta = ((diaAbastecimiento - (int)hoy.DayOfWeek) + 7) % 7;
        if (diasHasta == 0) diasHasta = 7;
        return hoy.AddDays(diasHasta);
    }

    /// <summary>Corte en hora local de la tienda (sin zona). Se compara con <c>AhoraLocal()</c>; para
    /// entregarlo en un DTO se convierte con <see cref="CorteAUtc"/>.</summary>
    internal static DateTime CutoffDateTime(DateOnly proximoAbastecimiento, int diaCutoff, TimeOnly horaCutoff)
    {
        var diffDias = ((int)proximoAbastecimiento.DayOfWeek - diaCutoff + 7) % 7;
        var cutoffDate = proximoAbastecimiento.AddDays(-diffDias);
        return cutoffDate.ToDateTime(horaCutoff, DateTimeKind.Unspecified);
    }

    /// <summary>Instante UTC real de un corte en hora local de la tienda. Usa <c>GetUtcOffset</c> (como
    /// <c>FechaHelper.InicioDelDiaUtc</c>) porque <c>ConvertTimeToUtc</c> lanza en horas inexistentes.</summary>
    internal static DateTime CorteAUtc(DateTime cutoffLocal, TimeZoneInfo zona)
    {
        var local = DateTime.SpecifyKind(cutoffLocal, DateTimeKind.Unspecified);
        return DateTime.SpecifyKind(local - zona.GetUtcOffset(local), DateTimeKind.Utc);
    }

    private DateTime CorteAUtc(DateTime cutoffLocal) => CorteAUtc(cutoffLocal, _fechas.Zona);
}
