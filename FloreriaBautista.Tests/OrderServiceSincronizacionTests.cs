using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Un tipo de pedido no admitido se rechaza antes de escribir nada.
/// </summary>
public class OrderServiceSincronizacionTests
{
    // 11 de agosto de 2026, 23:00 en la florería (UTC-6) = 12 de agosto 05:00 UTC.
    private static readonly DateTime Utc23HoraLocal = new(2026, 8, 12, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Manana = new(2026, 8, 12);

    [Fact]
    public async Task Pedido_Fisico_Con_Tipo_No_Admitido_Se_Rechaza_Sin_Crear_El_Cliente()
    {
        using var ctx = new PedidosTestContext(Utc23HoraLocal);
        var producto = ctx.AgregarProducto();

        await Assert.ThrowsAsync<AppException>(() => ctx.CrearOrderService().CrearPedidoFisicoAsync(
            new CreatePhysicalOrderRequestDto
            {
                NombreCliente = "QA cliente tipo invalido",
                FechaEntrega  = Manana,
                TipoPedido    = "PROGRAMADO",
                Items         = [new OrderItemRequestDto { ProductId = producto.Id, Cantidad = 1 }]
            }));

        Assert.False(await ctx.Db.Customers.AnyAsync(c => c.Nombre == "QA cliente tipo invalido"));
    }
}
