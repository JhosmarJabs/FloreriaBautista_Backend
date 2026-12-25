using FloreriaBautista.Data;
using FloreriaBautista.Models.DTOs.Sync;
using FloreriaBautista.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FloreriaBautista.Services.Employee;

/// <summary>
/// Lee la política de sincronización (fila única) con caché en memoria. El PUT de
/// administración la invalida con <see cref="Invalidar"/>. Si la fila no existe se
/// usan los valores por defecto.
/// </summary>
public static class MobileSyncPolicyLector
{
    public const string ClaveCache = "mobile-sync-settings:v1";
    private static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(10);

    public static async Task<MobileSyncPolicyDto> ObtenerAsync(AppDbContext context, IMemoryCache cache)
    {
        if (cache.TryGetValue(ClaveCache, out MobileSyncPolicyDto? enCache) && enCache is not null)
            return enCache;

        var fila = await context.MobileSyncSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1);
        var dto  = MapToDto(fila ?? new MobileSyncSettings(), conAuditoria: fila is not null);

        cache.Set(ClaveCache, dto, Vigencia);
        return dto;
    }

    public static void Invalidar(IMemoryCache cache) => cache.Remove(ClaveCache);

    public static MobileSyncPolicyDto MapToDto(MobileSyncSettings s, bool conAuditoria = true) => new()
    {
        Modo                   = s.Modo,
        IntervaloMinutos       = s.IntervaloMinutos,
        PreferirWifi           = s.PreferirWifi,
        DatosMoviles           = s.DatosMoviles,
        LoteMinimo             = s.LoteMinimo,
        ReintentoMaximoMinutos = s.ReintentoMaximoMinutos,
        ActualizadoEn          = conAuditoria ? s.ActualizadoEn : null,
        ActualizadoPor         = conAuditoria ? s.ActualizadoPor : null
    };
}
