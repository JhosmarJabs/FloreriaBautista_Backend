using System.Text.Json;
using FloreriaBautista.Controllers;
using FloreriaBautista.Models.DTOs.Inventory;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services;
using FloreriaBautista.Services.Notifications;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// ventas-sin-insumos (AC-14): el consumo reciente que lee Alexa es la suma de las salidas de
/// consumo registradas; las ventas ya no lo mueven.
/// </summary>
public class ConsumoRecienteTests
{
    // Martes 20 de octubre de 2026, 12:00 en la florería (UTC-6).
    private static readonly DateTime Ahora = new(2026, 10, 20, 18, 0, 0, DateTimeKind.Utc);
    // Hoy local menos 30 días = 20 de septiembre, 00:00 en la florería.
    private static readonly DateTime InicioVentana = new(2026, 9, 20, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Suma_las_salidas_de_consumo_de_la_ventana_y_nada_mas()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var rosa   = Insumo(ctx, "Rosa roja");
        var liston = Insumo(ctx, "Listón");
        Mover(ctx, rosa, "SALIDA",  "OTRO", 7, Ahora.AddDays(-1));
        Mover(ctx, rosa, "SALIDA",  "VENTA", 5, InicioVentana);              // el límite entra
        Mover(ctx, rosa, "SALIDA",  "OTRO", 900, InicioVentana.AddTicks(-1)); // un instante antes, no
        Mover(ctx, rosa, "SALIDA",  "MANIPULACION", 100, Ahora.AddDays(-1));
        Mover(ctx, rosa, "SALIDA",  "CADUCIDAD", 200, Ahora.AddDays(-1));
        Mover(ctx, rosa, "ENTRADA", "RECEPCION", 300, Ahora.AddDays(-1));
        Mover(ctx, rosa, "AJUSTE",  "CONTEO_FISICO", 400, Ahora.AddDays(-1));
        Mover(ctx, liston, "SALIDA", "MANIPULACION", 2, Ahora.AddDays(-1));

        var consumo = await Inventario(ctx).ObtenerConsumoRecienteAsync();

        Assert.Equal(12, Assert.Single(consumo).Value);
        Assert.Equal(12, consumo[rosa.Id]);
    }

    [Fact]
    public async Task Alexa_responde_el_consumo_anotado_a_mano_y_una_venta_nueva_no_lo_cambia()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var ana  = ctx.AgregarEmpleado("Ana");
        var rosa = Insumo(ctx, "Rosa roja");
        await Inventario(ctx).RegistrarMovimientoAsync(
            new RegisterMovementRequestDto { InventoryItemId = rosa.Id, Tipo = "SALIDA", Cantidad = 8 }, ana);
        // RegistrarMovimientoAsync fecha con el reloj del equipo; se lleva a la ventana de la prueba.
        ctx.Db.InventoryMovements.Single().FechaHora = Ahora.AddDays(-2);
        ctx.Db.SaveChanges();

        Assert.Equal(8, await UnidadesConsumidasEnAlexa(ctx));

        var producto = ctx.AgregarProducto();
        ctx.Db.ProductRecipes.Add(new ProductRecipe
        {
            Id = Guid.NewGuid(), ProductId = producto.Id, InventoryItemId = rosa.Id, CantidadRequerida = 5
        });
        ctx.Db.SaveChanges();
        await ctx.CrearOrderService().CrearPedidoFisicoAsync(new CreatePhysicalOrderRequestDto
        {
            NombreCliente = "Cliente mostrador", FechaEntrega = new DateOnly(2026, 10, 20), TipoPedido = "INSTANTANEO",
            Items = [new OrderItemRequestDto { ProductId = producto.Id, Cantidad = 2 }]
        }, ana);

        Assert.Equal(8, await UnidadesConsumidasEnAlexa(ctx));
    }

    // ── Andamiaje ─────────────────────────────────────────────────

    private static async Task<int> UnidadesConsumidasEnAlexa(PedidosTestContext ctx)
    {
        var respuesta = Assert.IsType<OkObjectResult>(
            await new AlexaController(ctx.Db, null!, Inventario(ctx), ctx.Fechas, null!).GetInventory(null, null));
        return JsonSerializer.SerializeToElement(respuesta.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("data").GetProperty("items")[0].GetProperty("unidadesConsumidas").GetInt32();
    }

    private static InventoryService Inventario(PedidosTestContext ctx) =>
        new(ctx.Db, NullLogger<InventoryService>.Instance, null!, new MemoryCache(new MemoryCacheOptions()),
            ctx.Fechas, new NotificationService(ctx.Db, NullLogger<NotificationService>.Instance),
            null!, new NullWhatsAppNotifier());

    private static InventoryItem Insumo(PedidosTestContext ctx, string nombre)
    {
        var insumo = new InventoryItem
        {
            Id = Guid.NewGuid(), Nombre = nombre, StockActual = 50, StockMinimo = 1,
            Tipo = "FLOR", UnidadMedida = "pza", Activo = true
        };
        ctx.Db.InventoryItems.Add(insumo);
        ctx.Db.SaveChanges();
        return insumo;
    }

    private static void Mover(PedidosTestContext ctx, InventoryItem insumo, string tipo, string categoria,
        int cantidad, DateTime fechaHora)
    {
        ctx.Db.InventoryMovements.Add(new InventoryMovement
        {
            Id = Guid.NewGuid(), InventoryItemId = insumo.Id, TipoMovimiento = tipo, MotivoCategoria = categoria,
            Cantidad = cantidad, UsuarioId = Guid.NewGuid(), FechaHora = fechaHora
        });
        ctx.Db.SaveChanges();
    }
}
