using FloreriaBautista.Models;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Exceptions;

namespace FloreriaBautista.Services;

/// <summary>Datos de la venta anticipada ya validados, como se guardan.</summary>
public sealed record DatosVentaAnticipada(
    string Nombre, string Telefono, DireccionDto Direccion, decimal? CostoEnvio);

/// <summary>
/// Datos obligatorios de la venta anticipada que registra el personal
/// (POST /api/orders/physical con ANTICIPADO). No aplica a los pedidos web.
/// </summary>
public static class ReglasVentaAnticipada
{
    private const string ClienteMostrador = "Cliente Mostrador";

    // Topes de las columnas de customers y orders.
    private const int MaximoNombre      = 100;
    private const int MaximoCalle       = 150;
    private const int MaximoColonia     = 100;
    private const int MaximoMunicipio   = 100;
    private const int MaximoCp          = 10;
    private const int MaximoReferencias = 255;

    /// <summary>
    /// Devuelve los datos normalizados o lanza <see cref="AppException"/> (400) con el
    /// primer dato que falta. No consulta ni escribe nada.
    /// </summary>
    public static DatosVentaAnticipada Validar(CreatePhysicalOrderRequestDto request)
    {
        var nombre = Texto(request.NombreCliente, MaximoNombre,
            "Escribe el nombre del cliente.", "El nombre del cliente admite");
        var palabras = nombre.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (string.Join(' ', palabras).Equals(ClienteMostrador, StringComparison.OrdinalIgnoreCase))
            throw new AppException("Escribe el nombre del cliente.");

        // Un precio libre no dice qué se vende («Ramo»): hay que describirlo.
        if (string.IsNullOrWhiteSpace(request.Notas)
            && request.Items.Any(i => ProductosPrecioLibre.EsReservado(i.ProductId)))
            throw new AppException("Escribe qué se va a vender.");

        if (request.FechaEntrega == default)
            throw new AppException("Elige la fecha de entrega.");
        if (request.HoraEntrega is null)
            throw new AppException("Elige la hora de entrega.");

        var telefono = NormalizarTelefono(request.Telefono);
        if (telefono.Length != 10 || !telefono.All(char.IsAsciiDigit))
            throw new AppException("Escribe el teléfono del cliente a 10 dígitos.");

        var punto = request.PuntoEntrega?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(punto))
        {
            if (request.Direccion is null)
                throw new AppException("Elige la dirección: sucursal Ahuatitla, sucursal Huizi o entrega a domicilio.");
            punto = PuntosEntrega.Domicilio;
        }

        // En sucursal no hay a dónde llevarlo: no se guarda otra dirección ni se cobra envío.
        if (PuntosEntrega.TextoSucursal.TryGetValue(punto, out var sucursal))
            return new(nombre, telefono,
                new DireccionDto { Calle = sucursal, Estado = PuntosEntrega.Estado }, null);

        if (punto != PuntosEntrega.Domicilio)
            throw new AppException(
                $"Dirección no válida. Valores admitidos: {PuntosEntrega.SucursalAhuatitla}, " +
                $"{PuntosEntrega.SucursalHuizi}, {PuntosEntrega.Domicilio}.");

        var d  = request.Direccion;
        var cp = d?.Cp?.Trim();
        var direccion = new DireccionDto
        {
            Calle       = Texto(d?.Calle, MaximoCalle, "Escribe la calle de entrega.", "La calle admite"),
            Colonia     = Texto(d?.Colonia, MaximoColonia, "Escribe la colonia de entrega.", "La colonia admite"),
            Municipio   = Texto(d?.Municipio, MaximoMunicipio, "Escribe el municipio de entrega.", "El municipio admite"),
            Referencias = Texto(d?.Referencias, MaximoReferencias, "Escribe las referencias de la entrega.", "Las referencias admiten"),
            Estado      = PuntosEntrega.Estado,
            Cp          = string.IsNullOrEmpty(cp) ? null : cp
        };
        if (cp?.Length > MaximoCp)
            throw new AppException($"El código postal admite máximo {MaximoCp} caracteres.");

        if (request.CostoEnvio is < 0 or > PuntosEntrega.CostoEnvioMaximo)
            throw new AppException("El costo de envío debe estar entre $0 y $20,000.");
        if (request.CostoEnvio is decimal envio && decimal.Round(envio, 2) != envio)
            throw new AppException("El costo de envío admite máximo 2 decimales.");

        return new(nombre, telefono, direccion, request.CostoEnvio);
    }

    /// <summary>El teléfono sin espacios ni guiones; sirve también para comparar los ya guardados.</summary>
    public static string NormalizarTelefono(string? telefono) =>
        string.Concat((telefono ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-'));

    private static string Texto(string? valor, int maximo, string siFalta, string siSobra)
    {
        var texto = valor?.Trim() ?? "";
        if (texto.Length == 0) throw new AppException(siFalta);
        if (texto.Length > maximo) throw new AppException($"{siSobra} máximo {maximo} caracteres.");
        return texto;
    }
}
