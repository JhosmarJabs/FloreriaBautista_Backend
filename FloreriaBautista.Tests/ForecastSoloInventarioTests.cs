using System.Globalization;
using System.Text.Json;
using FloreriaBautista.Models.DTOs.Analytics;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Enums;
using FloreriaBautista.Services;
using FloreriaBautista.Services.Interfaces;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// ventas-sin-insumos (AC-11 a AC-13): el pronóstico sale solo de los movimientos de inventario.
/// Ventas, pedidos anticipados y demanda no cubierta no lo cambian.
/// </summary>
public class ForecastSoloInventarioTests
{
    // Los servicios usan DateTime.UtcNow para las semanas: las fechas salen de ahí, no del reloj falso.
    private static readonly DateTime LunesActual =
        ISOWeek.ToDateTime(ISOWeek.GetYear(DateTime.UtcNow), ISOWeek.GetWeekOfYear(DateTime.UtcNow), DayOfWeek.Monday);

    [Fact]
    public async Task Cuenta_las_ventas_viejas_y_el_consumo_a_mano_pero_no_merma_entradas_ni_ajustes()
    {
        using var ctx = new PedidosTestContext(DateTime.UtcNow);
        var insumo = Insumo(ctx);
        Mover(ctx, insumo, 1, "SALIDA",  "VENTA", 10);
        Mover(ctx, insumo, 1, "SALIDA",  "OTRO", 6);
        Mover(ctx, insumo, 1, "SALIDA",  "MANIPULACION", 100);
        Mover(ctx, insumo, 1, "SALIDA",  "CADUCIDAD", 200);
        Mover(ctx, insumo, 1, "ENTRADA", "RECEPCION", 400);
        Mover(ctx, insumo, 1, "AJUSTE",  "CONTEO_FISICO", 800);

        var r = await Pronostico(ctx).GenerarRecomendacionAsync(insumo.Id);

        Assert.Equal(16m, r.Factores.ConsumoPromedioReciente);
    }

    [Fact]
    public async Task Una_semana_sin_consumo_anotado_cuenta_como_cero()
    {
        using var ctx = new PedidosTestContext(DateTime.UtcNow);
        var insumo = Insumo(ctx);
        Mover(ctx, insumo, 2, "SALIDA", "OTRO", 19);

        var r = await Pronostico(ctx).GenerarRecomendacionAsync(insumo.Id);

        // Media ponderada de [0, 19] con pesos 1.0 y 0.9.
        Assert.Equal(9m, r.Factores.ConsumoPromedioReciente);
    }

    [Theory]
    [InlineData(3)]   // historial corto
    [InlineData(14)]  // historial suficiente para la comparación con el modelo
    public async Task Ventas_pedidos_anticipados_y_demanda_no_cambian_la_recomendacion(int semanas)
    {
        using var ctx = new PedidosTestContext(DateTime.UtcNow, ignorarTransacciones: true);
        var ana    = ctx.AgregarEmpleado("Ana");
        var insumo = Insumo(ctx);
        for (var s = 1; s <= semanas; s++)
            Mover(ctx, insumo, s, "SALIDA", "OTRO", 20 + s);
        var modelo = new ModeloEspia();

        var antes = JsonSerializer.Serialize(await Pronostico(ctx, modelo).GenerarRecomendacionAsync(insumo.Id));

        var producto = ctx.AgregarProducto();
        ctx.Db.ProductRecipes.Add(new ProductRecipe
        {
            Id = Guid.NewGuid(), ProductId = producto.Id, InventoryItemId = insumo.Id, CantidadRequerida = 5
        });
        ctx.Db.SaveChanges();
        await ctx.CrearOrderService().CrearPedidoFisicoAsync(new CreatePhysicalOrderRequestDto
        {
            NombreCliente = "Cliente mostrador", FechaEntrega = ctx.Fechas.HoyLocal(), TipoPedido = "INSTANTANEO",
            Items = [new OrderItemRequestDto { ProductId = producto.Id, Cantidad = 2 }]
        }, ana);
        var lunes = DateOnly.FromDateTime(LunesActual);
        Pedido(ctx, producto, lunes.AddDays(2), EstadosPedido.PendienteValidacion);  // esta semana
        Pedido(ctx, producto, lunes.AddDays(9), EstadosPedido.PendienteValidacion);  // la siguiente
        Pedido(ctx, producto, lunes.AddDays(-5), EstadosPedido.Entregado);           // ya entregado
        ctx.Db.UncoveredDemands.Add(new UncoveredDemand
        {
            Id = Guid.NewGuid(), InventoryItemId = insumo.Id, CantidadSolicitada = 90, CantidadDisponible = 0,
            Deficit = 90, Origen = "VENTA_INSTANTANEA", FechaRegistro = LunesActual.AddDays(-4)
        });
        ctx.Db.SaveChanges();

        var despues = JsonSerializer.Serialize(await Pronostico(ctx, modelo).GenerarRecomendacionAsync(insumo.Id));

        Assert.Equal(antes, despues);
        Assert.DoesNotContain("edidos anticipados", despues);
        Assert.Equal(semanas >= 12 ? 2 : 0, modelo.Recibidas.Count);
        if (semanas >= 12)
            Assert.Equal(modelo.Recibidas[0], modelo.Recibidas[1]);
    }

    [Fact]
    public async Task Solo_entradas_o_merma_responde_SIN_DATOS_y_sugiere_el_minimo()
    {
        using var ctx = new PedidosTestContext(DateTime.UtcNow);
        var insumo = Insumo(ctx, minimo: 12);
        Mover(ctx, insumo, 2, "ENTRADA", "RECEPCION", 50);
        Mover(ctx, insumo, 1, "SALIDA",  "MANIPULACION", 4);
        Mover(ctx, insumo, 1, "SALIDA",  "CADUCIDAD", 3);

        var r = await Pronostico(ctx).GenerarRecomendacionAsync(insumo.Id);

        Assert.Equal("SIN_DATOS", r.NivelConfianza);
        Assert.Equal(12, r.CantidadRecomendada);
    }

    /// <summary>
    /// La variable «pedidos de la semana» del modelo se aproxima con los movimientos de consumo de la
    /// última semana completa, igual en la recomendación y en la predicción de surtido.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task El_modelo_recibe_el_numero_de_movimientos_de_consumo_de_la_semana(bool recomendacion)
    {
        using var ctx = new PedidosTestContext(DateTime.UtcNow);
        var insumo = Insumo(ctx);
        for (var s = 2; s <= 14; s++)
            Mover(ctx, insumo, s, "SALIDA", "OTRO", 5);
        Mover(ctx, insumo, 1, "SALIDA", "VENTA", 4);
        Mover(ctx, insumo, 1, "SALIDA", "OTRO", 4);
        Mover(ctx, insumo, 1, "SALIDA", "OTRO", 4);
        Mover(ctx, insumo, 1, "SALIDA", "MANIPULACION", 1);
        Mover(ctx, insumo, 0, "SALIDA", "OTRO", 9); // semana en curso: fuera
        Pedido(ctx, ProductoCon(ctx, insumo), DateOnly.FromDateTime(LunesActual.AddDays(-4)), EstadosPedido.Entregado);
        var modelo = new ModeloEspia();

        if (recomendacion)
            await Pronostico(ctx, modelo).GenerarRecomendacionAsync(insumo.Id);
        else
            await new InventoryService(ctx.Db, NullLogger<InventoryService>.Instance, modelo,
                    new MemoryCache(new MemoryCacheOptions()), ctx.Fechas, null!, null!, null!)
                .ObtenerPrediccionSurtidoAsync(insumo.Id);

        var enviado = JsonSerializer.Deserialize<SupplyFeaturesDto>(Assert.Single(modelo.Recibidas))!;
        Assert.Equal(3m, enviado.NumPedidosSemanaActual);
    }

    // ── Andamiaje ─────────────────────────────────────────────────

    private static ForecastService Pronostico(PedidosTestContext ctx, IMlPredictionClient? modelo = null) =>
        new(ctx.Db, modelo ?? new ModeloEspia(),
            new MemoryCache(new MemoryCacheOptions()), NullLogger<ForecastService>.Instance);

    private static InventoryItem Insumo(PedidosTestContext ctx, int minimo = 1)
    {
        var insumo = new InventoryItem
        {
            Id = Guid.NewGuid(), Nombre = "Rosa roja", StockActual = 3, StockMinimo = minimo,
            Tipo = "FLOR", UnidadMedida = "pza", Activo = true
        };
        ctx.Db.InventoryItems.Add(insumo);
        ctx.Db.SaveChanges();
        return insumo;
    }

    /// <param name="semanasAtras">1 = última semana completa; 0 = la semana en curso.</param>
    private static void Mover(PedidosTestContext ctx, InventoryItem insumo, int semanasAtras,
        string tipo, string categoria, int cantidad)
    {
        ctx.Db.InventoryMovements.Add(new InventoryMovement
        {
            Id = Guid.NewGuid(), InventoryItemId = insumo.Id, TipoMovimiento = tipo,
            MotivoCategoria = categoria, Cantidad = cantidad, UsuarioId = Guid.NewGuid(),
            FechaHora = DateTime.SpecifyKind(LunesActual.AddDays(-7 * semanasAtras).AddHours(12), DateTimeKind.Utc)
        });
        ctx.Db.SaveChanges();
    }

    private static Product ProductoCon(PedidosTestContext ctx, InventoryItem insumo)
    {
        var producto = ctx.AgregarProducto();
        ctx.Db.ProductRecipes.Add(new ProductRecipe
        {
            Id = Guid.NewGuid(), ProductId = producto.Id, InventoryItemId = insumo.Id, CantidadRequerida = 5
        });
        ctx.Db.SaveChanges();
        return producto;
    }

    private static void Pedido(PedidosTestContext ctx, Product producto, DateOnly entrega, string estado)
    {
        var pedido = ctx.AgregarPedido(entrega, estado,
            fechaCreacion: DateTime.SpecifyKind(LunesActual.AddDays(-4), DateTimeKind.Utc));
        ctx.Db.OrderItems.Add(new OrderItem
        {
            Id = Guid.NewGuid(), OrderId = pedido.Id, ProductId = producto.Id,
            Cantidad = 40, PrecioUnitario = 10m, Subtotal = 400m
        });
        ctx.Db.SaveChanges();
    }

    /// <summary>Guarda en JSON las variables que se le mandan al modelo.</summary>
    private sealed class ModeloEspia : IMlPredictionClient
    {
        public List<string> Recibidas { get; } = [];

        public Task<SupplyPredictionResultDto> PredecirSurtidoAsync(SupplyFeaturesDto features, CancellationToken ct = default)
        {
            Recibidas.Add(JsonSerializer.Serialize(features));
            return Task.FromResult(new SupplyPredictionResultDto { ConsumoPredicho = 10m, Algoritmo = "espía" });
        }

        public Task<MlServiceHealthDto> ObtenerEstadoAsync(CancellationToken ct = default) =>
            Task.FromResult(new MlServiceHealthDto());
    }
}
