using System.Text;
using FloreriaBautista.Controllers;
using FloreriaBautista.Models;
using FloreriaBautista.Models.DTOs.Common;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.DTOs.Products;
using FloreriaBautista.Models.DTOs.QuickSale;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Enums;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Services;
using FloreriaBautista.Services.ImportExport;
using FloreriaBautista.Services.Recommendations;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Venta rápida con precio libre: quien cobra decide el precio solo en los tres
/// productos reservados y solo en mostrador. El catálogo y los pedidos web no cambian.
/// </summary>
public class VentaPrecioLibreTests
{
    // 20 de octubre de 2026, 12:00 en la florería (UTC-6).
    private static readonly DateTime Mediodia = new(2026, 10, 20, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Hoy      = new(2026, 10, 20);

    // ── Total, renglones y corte (AC-01, AC-02) ───────────────────

    [Fact]
    public async Task Un_ramo_a_70_queda_pagado_y_entra_al_corte()
    {
        using var ctx = Contexto();
        var ana = ctx.AgregarEmpleado("Ana");

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(
            Venta(70m, Libre(ProductosPrecioLibre.Ramo, 70m)), ana);

        Assert.Equal(70m, pedido.Total);
        Assert.Equal(0m, pedido.SaldoPendiente);
        Assert.Equal(70m, Assert.Single(pedido.Pagos).Monto);
        Assert.Equal(EstadosPedido.Entregado, pedido.EstadoPedido);
        var renglon = Assert.Single(pedido.Items);
        Assert.Equal("Ramo", renglon.NombreProducto);
        Assert.Equal(70m, renglon.PrecioUnitario);

        var corte = await ctx.CrearCorteService().PreviewAsync(ana);
        Assert.Equal(70m, corte.TotalEfectivo);
        Assert.Equal(1, corte.PedidosContados);
    }

    [Fact]
    public async Task El_mismo_producto_a_dos_precios_son_dos_renglones()
    {
        using var ctx = Contexto();
        var ana = ctx.AgregarEmpleado("Ana");

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(
            Venta(190m, Libre(ProductosPrecioLibre.Ramo, 45m, 2), Libre(ProductosPrecioLibre.Ramo, 100m)), ana);

        Assert.Equal(190m, pedido.Total);
        Assert.Equal([45m, 100m], pedido.Items.Select(i => i.PrecioUnitario).Order());
    }

    [Fact]
    public async Task Una_venta_mixta_suma_catalogo_y_precio_libre_y_cuadra_con_lo_capturado()
    {
        using var ctx = Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var catalogo = ctx.AgregarProducto(350m, "Docena");
        var venta    = Venta(445.50m,
            new OrderItemRequestDto { ProductId = catalogo.Id, Cantidad = 1 },
            Libre(ProductosPrecioLibre.Otro, 45.50m), Libre(ProductosPrecioLibre.Canasta, 50m));
        venta.TotalCapturado = 445.50m;

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ana);

        Assert.Equal(445.50m, pedido.Total);
        Assert.Equal(350m, pedido.Items.Single(i => i.ProductId == catalogo.Id).PrecioUnitario);
    }

    [Fact]
    public async Task Un_reenvio_de_la_cola_no_duplica_la_venta()
    {
        using var ctx = Contexto();
        var ana   = ctx.AgregarEmpleado("Ana");
        var venta = Venta(70m, Libre(ProductosPrecioLibre.Ramo, 70m));
        venta.IdLocalOffline = Guid.NewGuid();
        venta.TotalCapturado = 70m;

        var primera = await ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ana);
        var reenvio = await ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ana);

        Assert.Equal(primera.Id, reenvio.Id);
        Assert.Equal(1, ctx.Db.Orders.Count());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("20000")]
    [InlineData("45.50")]
    [InlineData("45.500")]
    public async Task Los_precios_dentro_del_tope_se_aceptan(string precio)
    {
        using var ctx = Contexto();
        var p = Decimal(precio);

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(
            Venta(p, Libre(ProductosPrecioLibre.Otro, p)), ctx.AgregarEmpleado("Ana"));

        Assert.Equal(p, pedido.Total);
    }

    // ── Rechazos sin crear nada (AC-03, AC-04, AC-05) ─────────────

    [Fact]
    public async Task El_precio_de_un_producto_de_catalogo_no_se_cambia()
    {
        using var ctx = Contexto();
        var catalogo = ctx.AgregarProducto(350m);

        await Rechaza(ctx, Venta(1m, Libre(catalogo.Id, 1m)),
            "No se puede cambiar el precio de un producto del catálogo.");
    }

    [Theory]
    [InlineData(null, "Escribe el precio de «Ramo».")]
    [InlineData("0", "El precio de «Ramo» debe estar entre $1 y $20,000.")]
    [InlineData("0.99", "El precio de «Ramo» debe estar entre $1 y $20,000.")]
    [InlineData("-5", "El precio de «Ramo» debe estar entre $1 y $20,000.")]
    [InlineData("20000.01", "El precio de «Ramo» debe estar entre $1 y $20,000.")]
    [InlineData("70.125", "El precio de «Ramo» admite máximo 2 decimales.")]
    public async Task Un_reservado_exige_un_precio_valido(string? precio, string mensaje)
    {
        using var ctx = Contexto();
        await Rechaza(ctx, Venta(70m, Libre(ProductosPrecioLibre.Ramo, precio is null ? null : Decimal(precio))), mensaje);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("70")]
    public async Task Un_cliente_web_no_puede_pedir_un_reservado(string? precio)
    {
        using var ctx = Contexto();
        var usuario = ClienteWeb(ctx);

        var ex = await Assert.ThrowsAsync<AppException>(() => ctx.CrearOrderService().CrearPedidoClienteAsync(usuario,
            Web(Libre(ProductosPrecioLibre.Ramo, precio is null ? null : Decimal(precio)))));

        Assert.Equal("«Ramo» solo se vende en mostrador.", ex.Message);
        Assert.Empty(ctx.Db.Orders);
    }

    [Fact]
    public async Task Un_cliente_web_no_puede_poner_precio_a_un_producto_de_catalogo()
    {
        using var ctx = Contexto();
        var usuario  = ClienteWeb(ctx);
        var catalogo = ctx.AgregarProducto(350m);

        await Assert.ThrowsAsync<AppException>(() => ctx.CrearOrderService()
            .CrearPedidoClienteAsync(usuario, Web(Libre(catalogo.Id, 1m))));

        Assert.Empty(ctx.Db.Orders);
    }

    // El pedido web conserva precio base en el renglón, oferta y total calculado por promociones.
    [Fact]
    public async Task El_pedido_web_conserva_su_total_con_oferta_y_envio()
    {
        using var ctx = Contexto();
        var usuario = ClienteWeb(ctx);
        var oferta  = ctx.AgregarProducto(350m, "Con oferta");
        var normal  = ctx.AgregarProducto(200m, "Normal");
        ctx.Db.Ofertas.Add(new Oferta { Id = Guid.NewGuid(), ProductoId = oferta.Id, PrecioOferta = 300m, Activo = true });
        ctx.Db.SaveChanges();
        var peticion = Web(new OrderItemRequestDto { ProductId = oferta.Id, Cantidad = 2 },
                           new OrderItemRequestDto { ProductId = normal.Id, Cantidad = 1 });
        peticion.CostoEnvio = 120m;

        var pedido = await ctx.CrearOrderService().CrearPedidoClienteAsync(usuario, peticion);

        Assert.Equal(920m, pedido.Total);
        Assert.Equal(300m, pedido.Items.Single(i => i.ProductId == oferta.Id).PrecioUnitario);
        Assert.Equal(200m, pedido.Items.Single(i => i.ProductId == normal.Id).PrecioUnitario);
    }

    // ── Protecciones (AC-06, AC-07) ───────────────────────────────

    [Fact]
    public async Task Un_reservado_no_se_edita_ni_se_elimina()
    {
        using var ctx = Contexto();
        var servicio = new ProductService(ctx.Db, NullLogger<ProductService>.Instance);

        foreach (var id in ProductosPrecioLibre.Ids)
        {
            await Assert.ThrowsAsync<AppException>(() => servicio.ActualizarAsync(id,
                new UpdateProductRequestDto { PrecioBase = 99m, Visibilidad = "AMBOS", Activo = false }));
            await Assert.ThrowsAsync<AppException>(() => servicio.EliminarAsync(id));
        }

        Assert.All(Reservados(ctx), p =>
        {
            Assert.True(p.Activo);
            Assert.Equal(0m, p.PrecioBase);
            Assert.Equal("SOLO_SUCURSAL", p.Visibilidad);
        });
    }

    [Fact]
    public async Task Un_producto_de_catalogo_se_sigue_editando_y_eliminando()
    {
        using var ctx = Contexto();
        var catalogo = ctx.AgregarProducto(350m);
        var servicio = new ProductService(ctx.Db, NullLogger<ProductService>.Instance);

        await servicio.ActualizarAsync(catalogo.Id, new UpdateProductRequestDto { PrecioBase = 400m });
        await servicio.EliminarAsync(catalogo.Id);

        var guardado = ctx.Db.Products.AsNoTracking().Single(p => p.Id == catalogo.Id);
        Assert.Equal(400m, guardado.PrecioBase);
        Assert.False(guardado.Activo);
    }

    [Fact]
    public async Task Importar_productos_no_modifica_un_reservado()
    {
        using var ctx = Contexto();
        var csv = "nombre,descripcion,preciobase,tipo,visibilidad\nRamo,Cambiado,99,RAMO,AMBOS\nGirasoles,Nuevo,120,RAMO,AMBOS\n";

        var resultado = await new ImportService(ctx.Db, NullLogger<ImportService>.Instance)
            .ImportarProductosAsync(new MemoryStream(Encoding.UTF8.GetBytes(csv)), "productos.csv");

        Assert.Equal(1, resultado.Errores);
        Assert.Equal(1, resultado.Insertados);
        Assert.Equal(0, resultado.Actualizados);
        Assert.All(Reservados(ctx), p => Assert.Equal("SOLO_SUCURSAL", p.Visibilidad));
    }

    [Fact]
    public async Task Un_reservado_no_entra_en_una_plantilla()
    {
        using var ctx = Contexto();
        var catalogo    = ctx.AgregarProducto(350m);
        var controlador = new QuickSaleTemplatesController(ctx.Db);

        var creada = await controlador.Crear(Plantilla(catalogo.Id));
        Assert.IsType<OkObjectResult>(creada);
        var id = ctx.Db.QuickSaleTemplates.Single().Id;

        var alCrear      = Assert.IsType<BadRequestObjectResult>(await controlador.Crear(Plantilla(ProductosPrecioLibre.Otro)));
        var alActualizar = Assert.IsType<BadRequestObjectResult>(
            await controlador.Actualizar(id, Plantilla(catalogo.Id, ProductosPrecioLibre.Ramo)));

        const string mensaje = "Ramo, Canasta y Otro ya tienen su propio botón de precio libre y no se agregan a plantillas.";
        Assert.Equal(mensaje, Assert.IsType<ApiResponseDto<object>>(alCrear.Value).Message);
        Assert.Equal(mensaje, Assert.IsType<ApiResponseDto<object>>(alActualizar.Value).Message);
        Assert.Equal(1, ctx.Db.QuickSaleTemplates.Count());
        Assert.Equal(catalogo.Id, ctx.Db.QuickSaleTemplateItems.Single().ProductId);
    }

    [Fact]
    public async Task La_tienda_no_muestra_los_reservados_y_el_empleado_si()
    {
        using var ctx = Contexto();
        ctx.AgregarProducto(350m, "Ramo de rosas");
        var servicio = new ProductService(ctx.Db, NullLogger<ProductService>.Instance);

        var publico  = await servicio.ListarPublicosAsync(null, null, null, 1, 50);
        var busqueda = await servicio.ListarPublicosAsync("Ramo", null, null, 1, 50);
        var empleado = await servicio.ListarParaEmpleadoAsync(null, null, null, 1, 50);

        Assert.Equal("Ramo de rosas", Assert.Single(publico.Items).Nombre);
        Assert.Equal("Ramo de rosas", Assert.Single(busqueda.Items).Nombre);
        Assert.Equal(4, empleado.Items.Count);
        await Assert.ThrowsAsync<NotFoundException>(() => servicio.ObtenerPublicoAsync(ProductosPrecioLibre.Ramo));
    }

    // Aunque sean lo más vendido: con el modelo, por más vendidos y por novedad.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Los_reservados_no_se_recomiendan(bool conModelo)
    {
        using var ctx = Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var visto    = ctx.AgregarProducto(350m, "Visto");
        var sugerido = ctx.AgregarProducto(200m, "Sugerido");
        await ctx.CrearOrderService().CrearPedidoFisicoAsync(
            Venta(900m, Libre(ProductosPrecioLibre.Ramo, 100m, 9)), ana);

        var ruta = Path.Combine(Path.GetTempPath(), $"recomendador-{Guid.NewGuid():N}.json");
        try
        {
            if (conModelo) File.WriteAllText(ruta, Artefacto(visto.Id, ProductosPrecioLibre.Ramo, sugerido.Id));
            var artefacto = new RecommenderArtifact(NullLogger<RecommenderArtifact>.Instance,
                new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Recomendador:RutaArtefacto"] = ruta }).Build());
            Assert.Equal(conModelo, artefacto.Disponible);

            var recomendados = await new RecommendationService(ctx.Db, artefacto,
                NullLogger<RecommendationService>.Instance).ObtenerRecomendadosAsync([visto.Id], 4);

            Assert.Equal(sugerido.Id, Assert.Single(recomendados).ProductId);
            Assert.Equal(conModelo, !recomendados[0].EsFallback);
        }
        finally
        {
            File.Delete(ruta);
        }
    }

    // ── Ayudas ────────────────────────────────────────────────────

    internal static PedidosTestContext Contexto()
    {
        var ctx = new PedidosTestContext(Mediodia, ignorarTransacciones: true);
        AgregarReservados(ctx);
        return ctx;
    }

    /// <summary>Las tres filas tal como las inserta la migración AddProductosPrecioLibre.</summary>
    internal static void AgregarReservados(PedidosTestContext ctx)
    {
        foreach (var (id, nombre) in ProductosPrecioLibre.Nombres)
            ctx.Db.Products.Add(new Product
            {
                Id = id, Nombre = nombre, Descripcion = "Precio libre", PrecioBase = 0m,
                Tipo = "PRECIO_LIBRE", Estado = "ACTIVO", Visibilidad = "SOLO_SUCURSAL"
            });
        ctx.Db.SaveChanges();
    }

    private static List<Product> Reservados(PedidosTestContext ctx) =>
        ctx.Db.Products.AsNoTracking().Where(p => ProductosPrecioLibre.Ids.Contains(p.Id)).ToList();

    private static decimal Decimal(string valor) =>
        decimal.Parse(valor, System.Globalization.CultureInfo.InvariantCulture);

    internal static OrderItemRequestDto Libre(Guid id, decimal? precio, int cantidad = 1) =>
        new() { ProductId = id, Cantidad = cantidad, PrecioLibre = precio };

    private static CreatePhysicalOrderRequestDto Venta(decimal pagado, params OrderItemRequestDto[] items) => new()
    {
        NombreCliente = "Cliente nuevo de mostrador",
        FechaEntrega  = Hoy,
        TipoPedido    = "INSTANTANEO",
        Items         = [.. items],
        MontoPagado   = pagado,
        MetodoPago    = "EFECTIVO"
    };

    private static CreateOrderRequestDto Web(params OrderItemRequestDto[] items) => new()
    {
        TipoPedido   = "ANTICIPADO",
        FechaEntrega = Hoy,
        Direccion    = new DireccionDto { Calle = "Calle 1", Colonia = "Centro", Municipio = "Huejutla", Estado = "Hidalgo" },
        Items        = [.. items]
    };

    private static SaveQuickSaleTemplateRequestDto Plantilla(params Guid[] productos) => new()
    {
        Nombre = "Plantilla",
        Items  = productos.Select(p => new SaveQuickSaleTemplateItemRequestDto { ProductId = p }).ToList()
    };

    private static Guid ClienteWeb(PedidosTestContext ctx)
    {
        var usuario = Guid.NewGuid();
        ctx.Db.Customers.Add(new Customer
        {
            Id = Guid.NewGuid(), UserId = usuario, TipoCliente = "SESION", Nombre = "Ana", Telefono = "5551112222"
        });
        ctx.Db.SaveChanges();
        return usuario;
    }

    private static async Task Rechaza(PedidosTestContext ctx, CreatePhysicalOrderRequestDto venta, string mensaje)
    {
        var clientes = ctx.Db.Customers.Count();

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ctx.AgregarEmpleado("Ana")));

        Assert.Equal(mensaje, ex.Message);
        Assert.Empty(ctx.Db.Orders);
        Assert.Empty(ctx.Db.Payments);
        Assert.Equal(clientes, ctx.Db.Customers.Count());
    }

    private static string Artefacto(Guid visto, Guid reservado, Guid sugerido) => $$"""
        {
          "scoring": "suma simple",
          "top_n_por_producto": { "{{visto}}": [["{{reservado}}", 0.9], ["{{sugerido}}", 0.5]] },
          "fallback_mas_vendidos": ["{{reservado}}"]
        }
        """;
}
