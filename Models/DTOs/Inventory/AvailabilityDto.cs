namespace FloreriaBautista.Models.DTOs.Inventory;

public class SupplyCycleDto
{
    public DateOnly ProximoAbastecimiento { get; set; }
    public DateTime Cutoff                { get; set; }
    public string   EstadoActual          { get; set; } = string.Empty; // ABIERTO / CERRADO
}

public class SupplySettingsDto
{
    public int      DiaAbastecimiento         { get; set; }
    public string   HoraCutoff                { get; set; } = string.Empty;
    public int      DiaCutoff                 { get; set; }
    public int      ToleranciaUnidades        { get; set; }
    public decimal  ToleranciaPorcentaje      { get; set; }
    public bool     UsarToleranciaAbsoluta    { get; set; }
    public decimal  MargenSeguridadPorcentaje { get; set; }
    public int      DiasMinimosAnticipacion   { get; set; }
    public bool     PermitirVentaSinReceta    { get; set; }
}
