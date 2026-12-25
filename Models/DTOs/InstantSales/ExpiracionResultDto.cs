namespace FloreriaBautista.Models.DTOs.InstantSales;

/// <summary>Resumen de una pasada del expirador de solicitudes instantaneas.</summary>
public class ExpiracionResultDto
{
    public int Escaladas            { get; set; }
    public int ExpiradasSinRespuesta { get; set; }
    public int ReservasLiberadas    { get; set; }

    /// <summary>
    /// true si tras la pasada quedan solicitudes vivas (PENDIENTE, o ACEPTADA con reserva vigente y sin pedido).
    /// Solo lo lee el servicio en segundo plano para decidir entre modo activo y reposo; no sale en la API.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool QuedanVivas { get; set; }
}
