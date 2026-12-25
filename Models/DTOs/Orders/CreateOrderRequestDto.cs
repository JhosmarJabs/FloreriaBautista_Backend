using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace FloreriaBautista.Models.DTOs.Orders;

public class CreateOrderRequestDto
{
    [Required] public DateOnly FechaEntrega { get; set; }
    public TimeOnly?           HoraEntrega  { get; set; }
    public string              TipoPedido   { get; set; } = "INSTANTANEO";
    public string?             Notas        { get; set; }
    // Costo de envío calculado por zona (0 = envío gratis). Se suma al Total del pedido.
    [Range(0, double.MaxValue)]
    public decimal?            CostoEnvio   { get; set; }

    public string?             CodigoCupon { get; set; }

    public Guid?               SolicitudVentaInstantaneaId { get; set; }

    [Required] public DireccionDto Direccion { get; set; } = null!;
    [Required] [MinLength(1)]
    public List<OrderItemRequestDto> Items   { get; set; } = [];
}

public class CreatePhysicalOrderRequestDto
{
    [Required(ErrorMessage = "Escribe el nombre del cliente.")]
    public string             NombreCliente { get; set; } = string.Empty;
    public string?            Telefono      { get; set; }
    [Required] public DateOnly FechaEntrega { get; set; }
    public TimeOnly?           HoraEntrega  { get; set; }
    public string              TipoPedido   { get; set; } = "INSTANTANEO";
    public string?             Notas        { get; set; }
    // Solo es obligatoria para pedidos ANTICIPADO (con entrega a domicilio).
    // Una venta INSTANTANEO de mostrador no tiene a dónde entregar.
    // Sin validación automática: qué campos exige depende de PuntoEntrega y el
    // estado no se pide. La valida ReglasVentaAnticipada.
    [ValidateNever]
    public DireccionDto?       Direccion    { get; set; }
    // Solo ANTICIPADO: SUCURSAL_AHUATITLA / SUCURSAL_HUIZI / DOMICILIO. Null
    // (la app 1.1.1 no lo envía) se trata como DOMICILIO.
    public string?             PuntoEntrega { get; set; }
    [Required] [MinLength(1)]
    public List<OrderItemRequestDto> Items  { get; set; } = [];

    // Lo que el empleado cobra al momento de registrar el pedido (puede ser
    // el total completo o solo un anticipo). Si es null/0 no se registra pago.
    [Range(0, double.MaxValue)]
    public decimal?            MontoPagado  { get; set; }
    // Requerido solo si MontoPagado > 0. EFECTIVO / TARJETA / TRANSFERENCIA / OTRO
    public string?             MetodoPago   { get; set; }
    // Costo de envío a domicilio (null/0 si el cliente recoge en sucursal).
    [Range(0, double.MaxValue)]
    public decimal?            CostoEnvio   { get; set; }
    // UUID generado en el cliente para deduplicación offline-first.
    public Guid?               IdLocalOffline { get; set; }
    // Se acepta y se ignora: la app 1.1.1 y la web instalada la siguen enviando
    // en las ventas de la cola. Ninguna venta se rechaza ya por existencias.
    public bool                VentaSincronizadaSinConexion { get; set; }
    // Instante de captura en el dispositivo (venta offline). Define a qué corte
    // pertenece la venta; el servidor lo valida (ventana de 48 h) y no lo toma
    // como autoridad.
    public DateTime?           CapturadoEn   { get; set; }
    // Total que vio el empleado al capturar. Si no coincide con el recalculado
    // con precios vigentes, la venta se rechaza (409) para que la revise.
    [Range(0, double.MaxValue)]
    public decimal?            TotalCapturado { get; set; }
}

public class DireccionDto
{
    [Required] public string Calle     { get; set; } = string.Empty;
    [Required] public string Colonia   { get; set; } = string.Empty;
    [Required] public string Municipio { get; set; } = string.Empty;
    [Required] public string Estado    { get; set; } = string.Empty;
    public string?           Cp        { get; set; }
    public string?           Referencias { get; set; }
}

public class OrderItemRequestDto
{
    [Required] public Guid ProductId  { get; set; }
    [Required] [Range(1, 999)]
    public int             Cantidad   { get; set; }
    public string?         Notas      { get; set; }
    // Precio unitario que decide quien cobra. Obligatorio en los productos de
    // ProductosPrecioLibre y rechazado en cualquier otro.
    public decimal?        PrecioLibre { get; set; }
}
