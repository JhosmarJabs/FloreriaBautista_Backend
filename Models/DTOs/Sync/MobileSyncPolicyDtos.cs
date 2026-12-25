using System.ComponentModel.DataAnnotations;
using FloreriaBautista.Models.DTOs.Employee;

namespace FloreriaBautista.Models.DTOs.Sync;

/// <summary>Política de sincronización que recibe cada celular (y que ve el ADMIN).</summary>
public class MobileSyncPolicyDto
{
    public string    Modo                   { get; set; } = "PERIODICA";
    public int       IntervaloMinutos       { get; set; } = 60;
    public bool      PreferirWifi           { get; set; } = true;
    public string    DatosMoviles           { get; set; } = "PERMITIDOS";
    public int       LoteMinimo             { get; set; } = 5;
    public int       ReintentoMaximoMinutos { get; set; } = 5;
    public DateTime? ActualizadoEn          { get; set; }
    public Guid?     ActualizadoPor         { get; set; }
}

/// <summary>
/// El PUT es reemplazo total: los seis campos son obligatorios y van acotados;
/// [ApiController] responde 400 con el campo identificado antes de entrar a la acción.
/// </summary>
public class ActualizarMobileSyncSettingsRequest
{
    [Required(ErrorMessage = "modo es obligatorio.")]
    [RegularExpression("^(TOTAL|PERIODICA|ADAPTATIVA)$",
        ErrorMessage = "modo debe ser TOTAL, PERIODICA o ADAPTATIVA.")]
    public string? Modo { get; set; }

    [Required(ErrorMessage = "intervaloMinutos es obligatorio.")]
    [Range(15, 720, ErrorMessage = "intervaloMinutos debe estar entre 15 y 720.")]
    public int? IntervaloMinutos { get; set; }

    [Required(ErrorMessage = "preferirWifi es obligatorio.")]
    public bool? PreferirWifi { get; set; }

    [Required(ErrorMessage = "datosMoviles es obligatorio.")]
    [RegularExpression("^(PERMITIDOS|SOLO_PRIORITARIAS)$",
        ErrorMessage = "datosMoviles debe ser PERMITIDOS o SOLO_PRIORITARIAS.")]
    public string? DatosMoviles { get; set; }

    [Required(ErrorMessage = "loteMinimo es obligatorio.")]
    [Range(1, 50, ErrorMessage = "loteMinimo debe estar entre 1 y 50.")]
    public int? LoteMinimo { get; set; }

    [Required(ErrorMessage = "reintentoMaximoMinutos es obligatorio.")]
    [Range(1, 60, ErrorMessage = "reintentoMaximoMinutos debe estar entre 1 y 60.")]
    public int? ReintentoMaximoMinutos { get; set; }
}

/// <summary>Una fila de «estado» para el ADMIN: cuándo sincronizó por última vez cada empleado.</summary>
public class EstadoSyncEmpleadoDto
{
    public Guid      UsuarioId              { get; set; }
    public string    Nombre                 { get; set; } = string.Empty;
    public DateTime? UltimaSincronizacionEn { get; set; }
    public int?      MinutosDesdeUltima     { get; set; }
    public int       PendientesReportados   { get; set; }
    public string?   VersionApp             { get; set; }
}

/// <summary>
/// Resumen de caja que viaja en el sync para que el celular muestre un corte
/// provisional sin conexión: los mismos números que <c>GET cash-cut/preview</c>
/// más el corte del día si ya está cerrado.
/// </summary>
public class ResumenCajaDto
{
    public CashCutPreviewDto Preview     { get; set; } = new();
    public CashCutDto?       CorteDelDia { get; set; }
}
