namespace FloreriaBautista.Models;

/// <summary>
/// Productos reservados de la venta rápida: su precio lo manda quien cobra
/// (<c>precioLibre</c>) y solo se venden en mostrador. Los crea la migración
/// AddProductosPrecioLibre. La web y la app llevan una copia de estos valores.
/// </summary>
public static class ProductosPrecioLibre
{
    public static readonly Guid Ramo    = new("f1b00000-0000-4000-8000-000000000001");
    public static readonly Guid Canasta = new("f1b00000-0000-4000-8000-000000000002");
    public static readonly Guid Otro    = new("f1b00000-0000-4000-8000-000000000003");

    public const decimal PrecioMinimo = 1m;
    public const decimal PrecioMaximo = 20000m;

    public static readonly IReadOnlyDictionary<Guid, string> Nombres = new Dictionary<Guid, string>
    {
        [Ramo]    = "Ramo",
        [Canasta] = "Canasta",
        [Otro]    = "Otro"
    };

    /// <summary>Los mismos ids, para excluirlos en consultas de EF.</summary>
    public static readonly Guid[] Ids = [Ramo, Canasta, Otro];

    public static bool EsReservado(Guid productId) => Nombres.ContainsKey(productId);
}

/// <summary>Valores de <c>puntoEntrega</c> en la venta anticipada del personal.</summary>
public static class PuntosEntrega
{
    public const string SucursalAhuatitla = "SUCURSAL_AHUATITLA";
    public const string SucursalHuizi     = "SUCURSAL_HUIZI";
    public const string Domicilio         = "DOMICILIO";

    /// <summary>Entidad que se guarda siempre: al personal no se le pide.</summary>
    public const string Estado = "Hidalgo";

    public const decimal CostoEnvioMaximo = 20000m;

    /// <summary>Lo que se guarda como calle cuando el cliente recoge en sucursal.</summary>
    public static readonly IReadOnlyDictionary<string, string> TextoSucursal = new Dictionary<string, string>
    {
        [SucursalAhuatitla] = "Recoge en sucursal Ahuatitla",
        [SucursalHuizi]     = "Recoge en sucursal Huizi"
    };
}
