using FloreriaBautista.Data;
using FloreriaBautista.Extensions;
using FloreriaBautista.Models.DTOs.Common;
using FloreriaBautista.Models.DTOs.Sync;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services.Employee;
using FloreriaBautista.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FloreriaBautista.Controllers.Admin;

/// <summary>
/// Política de sincronización de la app móvil y estado de sincronización de cada
/// empleado. Solo ADMIN, verificado aquí en el servidor.
/// </summary>
[ApiController]
[Tags("2. Operaciones y Ventas")]
[Route("api/admin/mobile-sync-settings")]
[Authorize(Roles = "ADMIN")]
public class AdminMobileSyncSettingsController : ControllerBase
{
    private readonly AppDbContext  _context;
    private readonly IMemoryCache  _cache;
    private readonly IAuditService _audit;
    private readonly IFechaHelper  _fechas;

    public AdminMobileSyncSettingsController(
        AppDbContext context, IMemoryCache cache, IAuditService audit, IFechaHelper fechas)
    {
        _context = context;
        _cache   = cache;
        _audit   = audit;
        _fechas  = fechas;
    }

    [HttpGet]
    public async Task<IActionResult> Obtener()
    {
        var s = await _context.MobileSyncSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1);
        return Ok(ApiResponseDto<MobileSyncPolicyDto>.Ok(
            MobileSyncPolicyLector.MapToDto(s ?? new MobileSyncSettings(), conAuditoria: s is not null)));
    }

    [HttpPut]
    public async Task<IActionResult> Actualizar([FromBody] ActualizarMobileSyncSettingsRequest request)
    {
        var s = await _context.MobileSyncSettings.FirstOrDefaultAsync(x => x.Id == 1);
        var antes = MobileSyncPolicyLector.MapToDto(s ?? new MobileSyncSettings(), conAuditoria: false);

        if (s is null)
        {
            s = new MobileSyncSettings { Id = 1 };
            _context.MobileSyncSettings.Add(s);
        }

        var usuarioId = User.UsuarioIdRequerido();

        s.Modo                   = request.Modo!;
        s.IntervaloMinutos       = request.IntervaloMinutos!.Value;
        s.PreferirWifi           = request.PreferirWifi!.Value;
        s.DatosMoviles           = request.DatosMoviles!;
        s.LoteMinimo             = request.LoteMinimo!.Value;
        s.ReintentoMaximoMinutos = request.ReintentoMaximoMinutos!.Value;
        s.ActualizadoEn          = DateTime.UtcNow;
        s.ActualizadoPor         = usuarioId;

        await _context.SaveChangesAsync();
        MobileSyncPolicyLector.Invalidar(_cache);

        var despues = MobileSyncPolicyLector.MapToDto(s, conAuditoria: false);
        await _audit.RegistrarAsync("ACTUALIZAR", "MobileSyncSettings", "1", usuarioId,
            new { antes, despues });

        return Ok(ApiResponseDto<MobileSyncPolicyDto>.Ok(MobileSyncPolicyLector.MapToDto(s)));
    }

    /// <summary>Cuándo sincronizó por última vez cada empleado activo (la más antigua primero).</summary>
    [HttpGet("estado")]
    public async Task<IActionResult> Estado()
    {
        var ahora = _fechas.AhoraUtc();

        var empleados = await _context.Users
            .AsNoTracking()
            .Where(u => u.Estado == "ACTIVO"
                     && u.UserRoles.Any(ur => ur.Role.Nombre == "EMPLEADO"))
            .Select(u => new { u.Id, u.Nombre, u.Apellido })
            .ToListAsync();

        var estados = (await _context.MobileSyncStatuses.AsNoTracking().ToListAsync())
            .ToDictionary(m => m.UsuarioId);

        var lista = empleados
            .Select(u =>
            {
                estados.TryGetValue(u.Id, out var st);
                return new EstadoSyncEmpleadoDto
                {
                    UsuarioId              = u.Id,
                    Nombre                 = $"{u.Nombre} {u.Apellido}".Trim(),
                    UltimaSincronizacionEn = st?.UltimaSincronizacionEn,
                    MinutosDesdeUltima     = st is null
                        ? null
                        : Math.Max(0, (int)(ahora - st.UltimaSincronizacionEn).TotalMinutes),
                    PendientesReportados   = st?.PendientesReportados ?? 0,
                    VersionApp             = st?.VersionApp
                };
            })
            // Sin sincronización conocida primero, luego la más antigua.
            .OrderBy(e => e.UltimaSincronizacionEn ?? DateTime.MinValue)
            .ThenBy(e => e.Nombre)
            .ToList();

        return Ok(ApiResponseDto<List<EstadoSyncEmpleadoDto>>.Ok(lista));
    }
}
