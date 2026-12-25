namespace FloreriaBautista.Models.Entities;

/// <summary>
/// Política de sincronización de la app móvil: cuándo y cómo envía el celular lo
/// que capturó sin conexión. Fila única (Id = 1) que edita el ADMIN y que cada
/// celular recibe dentro de <c>GET /api/employee/sync</c>.
///
/// El servidor NO hace cumplir la política (no rechaza peticiones por llegar
/// fuera de ella): solo orienta al celular. La validación de negocio no cambia.
/// </summary>
public class MobileSyncSettings
{
    public const string ModoTotal       = "TOTAL";
    public const string ModoPeriodica   = "PERIODICA";
    public const string ModoAdaptativa  = "ADAPTATIVA";

    public const string DatosPermitidos        = "PERMITIDOS";
    public const string DatosSoloPrioritarias  = "SOLO_PRIORITARIAS";

    public int      Id                       { get; set; } = 1;

    /// <summary>TOTAL (al momento) · PERIODICA (cada cierto tiempo) · ADAPTATIVA.</summary>
    public string   Modo                     { get; set; } = ModoPeriodica;

    /// <summary>Cada cuántos minutos envía en modo PERIODICA / ADAPTATIVA (15-720).</summary>
    public int      IntervaloMinutos         { get; set; } = 60;

    public bool     PreferirWifi             { get; set; } = true;

    /// <summary>PERMITIDOS o SOLO_PRIORITARIAS (con datos móviles).</summary>
    public string   DatosMoviles             { get; set; } = DatosPermitidos;

    /// <summary>Pendientes mínimos para disparar un envío en modo ADAPTATIVA (1-50).</summary>
    public int      LoteMinimo               { get; set; } = 5;

    /// <summary>Tope de espera entre reintentos tras un fallo, en minutos (1-60).</summary>
    public int      ReintentoMaximoMinutos   { get; set; } = 5;

    public DateTime ActualizadoEn            { get; set; } = DateTime.UtcNow;
    public Guid?    ActualizadoPor           { get; set; }
}
