namespace FloreriaBautista.Helpers;

/// <summary>
/// Tipo de un insumo del inventario. Única regla de valores y de clasificación:
/// la usan el servicio de inventario, la importación y el modelo de datos.
/// </summary>
public static class TipoInsumo
{
    public const string FLOR   = "FLOR";
    public const string INSUMO = "INSUMO";

    public const string MensajeInvalido = "El tipo debe ser FLOR o INSUMO.";

    /// <summary>FLOR o INSUMO sin importar espacios ni mayúsculas; null si no es ninguno.</summary>
    public static string? Normalizar(string? texto)
    {
        var valor = texto?.Trim().ToUpperInvariant();
        return valor is FLOR or INSUMO ? valor : null;
    }

    /// <summary>Clasificación cuando no se indicó un tipo.</summary>
    public static string Derivar(bool esFlorPrimaria) => esFlorPrimaria ? FLOR : INSUMO;
}
