namespace FloreriaBautista.Models.Entities;

/// <summary>
/// Última sincronización conocida de cada empleado: la fila se actualiza en cada
/// <c>GET /api/employee/sync</c>. Permite al administrador ver si un celular lleva
/// horas sin enviar sus ventas.
/// </summary>
public class MobileSyncStatus
{
    public Guid      UsuarioId              { get; set; }
    public DateTime  UltimaSincronizacionEn { get; set; } = DateTime.UtcNow;

    /// <summary>Operaciones en cola que el celular declaró al sincronizar (dato informativo).</summary>
    public int       PendientesReportados   { get; set; }
    public string?   VersionApp             { get; set; }

    public User Usuario { get; set; } = null!;
}
