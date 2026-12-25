using System.Reflection;
using FloreriaBautista.Controllers.Admin;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Enums;
using FloreriaBautista.Services.Interfaces;
using FloreriaBautista.Services.WhatsApp;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// ventas-sin-insumos (AC-01 a AC-08 y AC-19): vender, preparar, cobrar o cancelar no lee ni
/// escribe insumos por ningún canal. Cada prueba compara el inventario antes y después.
/// </summary>
public class VentasSinInsumosTests
{
    // Martes 20 de octubre de 2026, 12:00 en la florería (UTC-6).
    private static readonly DateTime Ahora  = new(2026, 10, 20, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Hoy    = new(2026, 10, 20);
    private static readonly DateOnly Manana = new(2026, 10, 21);

    // ── Mostrador (AC-01, AC-02) ──────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mostrador_se_registra_con_su_pago_y_su_corte_sin_mirar_insumos(bool conReceta)
    {
        using var ctx = Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var producto = Producto(ctx, conReceta, stock: 0);
        var antes    = Inventario(ctx);

        var venta = await ctx.CrearOrderService().CrearPedidoFisicoAsync(Mostrador(producto.Id, cantidad: 2), ana);

        Assert.Equal(EstadosPedido.Entregado, venta.EstadoPedido);
        Assert.Equal(700m, venta.Total);
        Assert.Equal(0m, venta.SaldoPendiente);
        var pago = Assert.Single(ctx.Db.Payments.AsNoTracking().ToList());
        Assert.Equal(700m, pago.Monto);
        Assert.Equal(ana, pago.RegistradoPorUsuarioId);
        var corte = await ctx.CrearCorteService().PreviewAsync(ana);
        Assert.Equal(700m, corte.TotalVentas);
        Assert.Equal(700m, corte.TotalEfectivo);
        Assert.Equal(1, corte.PedidosContados);
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Anticipado (AC-02, AC-03) ─────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Anticipado_de_mostrador_se_acepta_con_insumos_en_cero(bool conReceta)
    {
        using var ctx = Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var producto = Producto(ctx, conReceta, stock: 0);
        var antes    = Inventario(ctx);

        // Para hoy: antes no daba tiempo de abastecer y se rechazaba.
        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(new CreatePhysicalOrderRequestDto
        {
            NombreCliente = "Cliente anticipado",
            Telefono      = "7711234567",
            FechaEntrega  = Hoy,
            HoraEntrega   = new TimeOnly(12, 0),
            TipoPedido    = "ANTICIPADO",
            Direccion     = Direccion(),
            Items         = [new OrderItemRequestDto { ProductId = producto.Id, Cantidad = 3 }]
        }, ana);

        Assert.Equal(EstadosPedido.PendienteValidacion, pedido.EstadoPedido);
        Assert.Equal(1050m, pedido.SaldoPendiente);
        Assert.Equal(antes, Inventario(ctx));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pedido_web_se_acepta_con_insumos_en_cero(bool conReceta)
    {
        using var ctx = Contexto();
        var usuario = Guid.NewGuid();
        ctx.Db.Customers.Add(new Customer
        {
            Id = Guid.NewGuid(), UserId = usuario, TipoCliente = "REGISTRADO",
            Nombre = "Ana", Apellido = "Web", Telefono = "5551112222"
        });
        var producto = Producto(ctx, conReceta, stock: 0);
        var antes    = Inventario(ctx);

        var pedido = await ctx.CrearOrderService().CrearPedidoClienteAsync(usuario, new CreateOrderRequestDto
        {
            TipoPedido   = "ANTICIPADO",
            FechaEntrega = Hoy,
            Direccion    = Direccion(),
            Items        = [new OrderItemRequestDto { ProductId = producto.Id, Cantidad = 3 }]
        });

        Assert.Equal(EstadosPedido.PendienteValidacion, pedido.EstadoPedido);
        Assert.Equal(1050m, pedido.Total);
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Cambios de estado (AC-04, AC-05) ──────────────────────────

    [Fact]
    public async Task Preparar_llevar_y_entregar_no_toca_insumos_y_audita_cada_cambio()
    {
        using var ctx = Contexto();
        var admin    = AgregarAdmin(ctx);
        var producto = Producto(ctx, conReceta: true, stock: 100);
        var pedido   = PedidoCon(ctx, producto, EstadosPedido.PendienteValidacion);
        var antes    = Inventario(ctx);

        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.EnPreparacion);
        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.EnRuta);
        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.Entregado);

        Assert.Equal(EstadosPedido.Entregado, ctx.Recargar(pedido.Id).EstadoPedido);
        Assert.Equal(3, ctx.Db.AuditLogs.AsNoTracking()
            .Count(a => a.Accion == "CAMBIO_ESTADO" && a.EntidadId == pedido.Id.ToString() && a.UsuarioId == admin));
        Assert.Equal(antes, Inventario(ctx));
    }

    [Theory]
    [InlineData("EN_PREPARACION")]
    [InlineData("CANCELADO")]
    public async Task Resolver_una_anulacion_solo_cambia_el_estado(string destino)
    {
        using var ctx = Contexto();
        var admin    = AgregarAdmin(ctx);
        var producto = Producto(ctx, conReceta: true, stock: 100);
        var pedido   = PedidoCon(ctx, producto, EstadosPedido.PendienteValidacion);
        var antes    = Inventario(ctx);

        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.EnPreparacion);
        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.PendienteAnulacion);
        await Cambiar(ctx, pedido.Id, admin, destino);

        Assert.Equal(destino, ctx.Recargar(pedido.Id).EstadoPedido);
        Assert.Equal(antes, Inventario(ctx));
    }

    [Fact]
    public async Task Cancelar_un_pedido_viejo_que_si_desconto_no_devuelve_y_conserva_su_salida()
    {
        using var ctx = Contexto();
        var admin    = AgregarAdmin(ctx);
        var producto = Producto(ctx, conReceta: true, stock: 97);
        var pedido   = PedidoCon(ctx, producto, EstadosPedido.EnPreparacion);
        // La SALIDA tal como la escribía la versión anterior al preparar.
        var salida = new InventoryMovement
        {
            Id = Guid.NewGuid(), InventoryItemId = ctx.Db.InventoryItems.Single().Id,
            TipoMovimiento = "SALIDA", MotivoCategoria = "VENTA", Cantidad = 3,
            Motivo = $"Preparación — Pedido {pedido.Id}", UsuarioId = admin,
            FechaHora = Ahora.AddDays(-1), StockAntes = 100, StockDespues = 97
        };
        ctx.Db.InventoryMovements.Add(salida);
        ctx.Db.SaveChanges();
        var antes = Inventario(ctx);

        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.Cancelado);

        var cancelado = ctx.Recargar(pedido.Id);
        Assert.Equal(EstadosPedido.Cancelado, cancelado.EstadoPedido);
        Assert.Equal("prueba", cancelado.MotivoCancelacion);
        Assert.Equal(salida.Id, Assert.Single(ctx.Db.InventoryMovements.AsNoTracking().ToList()).Id);
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Pago de una venta instantánea (AC-06) ─────────────────────

    [Fact]
    public async Task Liquidar_una_venta_instantanea_tras_un_anticipo_y_un_reintento_no_toca_insumos()
    {
        using var ctx = Contexto();
        var admin    = AgregarAdmin(ctx);
        var producto = Producto(ctx, conReceta: true, stock: 100);
        var pedido   = PedidoInstantaneo(ctx, producto);
        var antes    = Inventario(ctx);
        var clave    = Guid.NewGuid();

        await Pagar(ctx, pedido.Id, admin, 100m, Guid.NewGuid());
        await Pagar(ctx, pedido.Id, admin, 250m, clave);
        var reintento = await Pagar(ctx, pedido.Id, admin, 250m, clave);

        Assert.Equal(0m, reintento.SaldoPendiente);
        var pagos = ctx.Db.Payments.AsNoTracking().Where(p => p.OrderId == pedido.Id).ToList();
        Assert.Equal([100m, 250m], pagos.Select(p => p.Monto).Order());
        Assert.Equal("LIQUIDACION", pagos.Single(p => p.Monto == 250m).TipoPago);
        Assert.Equal(antes, Inventario(ctx));

        // Y cancelarla después tampoco devuelve lo que nunca salió.
        await Cambiar(ctx, pedido.Id, admin, EstadosPedido.Cancelado);
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Venta sin conexión (AC-07) ────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Venta_sin_conexion_enviada_dos_veces_queda_una_sola(bool conMarca)
    {
        using var ctx = Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var producto = Producto(ctx, conReceta: true, stock: 0);
        var antes    = Inventario(ctx);
        var solicitud = Mostrador(producto.Id, cantidad: 1);
        solicitud.IdLocalOffline = Guid.NewGuid();
        solicitud.CapturadoEn    = Ahora.AddHours(-2);
        solicitud.TotalCapturado = 350m;
        solicitud.VentaSincronizadaSinConexion = conMarca;

        var primera = await ctx.CrearOrderService().CrearPedidoFisicoAsync(solicitud, ana);
        var reenvio = await ctx.CrearOrderService().CrearPedidoFisicoAsync(solicitud, ana);

        Assert.Equal(primera.Id, reenvio.Id);
        Assert.Single(ctx.Db.Orders.AsNoTracking().ToList());
        Assert.Single(ctx.Db.Payments.AsNoTracking().ToList());
        Assert.False(ctx.Db.AuditLogs.AsNoTracking().Any(a => a.Accion == "VENTA_OFFLINE_SIN_EXISTENCIAS"));
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Aviso de existencias bajas (AC-08) ────────────────────────

    [Theory]
    [InlineData("vender")]
    [InlineData("preparar")]
    [InlineData("pagar")]
    public async Task Con_el_insumo_justo_arriba_del_minimo_no_se_avisa_de_existencias_bajas(string accion)
    {
        using var ctx = Contexto();
        var admin    = AgregarAdmin(ctx);
        var producto = Producto(ctx, conReceta: true, stock: 6, minimo: 5);
        var whatsApp = new RegistroWhatsApp();
        var servicio = ctx.CrearOrderService(whatsApp: whatsApp);
        var antes    = Inventario(ctx);

        switch (accion)
        {
            case "vender":
                await servicio.CrearPedidoFisicoAsync(Mostrador(producto.Id, cantidad: 1), admin);
                break;
            case "preparar":
                await servicio.CambiarEstadoAsync(PedidoCon(ctx, producto, EstadosPedido.PendienteValidacion).Id,
                    new UpdateOrderStatusRequestDto { NuevoEstado = EstadosPedido.EnPreparacion },
                    ["ADMIN"], usuarioActor: admin);
                break;
            case "pagar":
                await servicio.RegistrarPagoAsync(PedidoInstantaneo(ctx, producto).Id,
                    new RegisterPaymentRequestDto { Monto = 350m, Metodo = "EFECTIVO" }, usuarioActor: admin);
                break;
        }

        Assert.False(ctx.Db.Notifications.AsNoTracking().Any(n => n.Tipo == "STOCK_BAJO"));
        Assert.DoesNotContain(WhatsAppConstantes.EventoStockBajo, whatsApp.Eventos);
        Assert.Equal(antes, Inventario(ctx));
    }

    // ── Endpoints de disponibilidad (AC-19) ───────────────────────

    [Fact]
    public void El_controlador_de_disponibilidad_solo_expone_el_ciclo_de_abastecimiento()
    {
        var rutas = typeof(AdminAvailabilityController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => $"{a.HttpMethods.Single()} {a.Template}");

        Assert.Equal(["GET supply-cycle"], rutas);
        Assert.Equal("ADMIN,EMPLEADO",
            typeof(AdminAvailabilityController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    }

    // ── Andamiaje ─────────────────────────────────────────────────

    private static PedidosTestContext Contexto() => new(Ahora, ignorarTransacciones: true);

    /// <summary>Todo lo que una venta podía tocar: existencias, marca de cambio, movimientos y demanda.</summary>
    private static string Inventario(PedidosTestContext ctx) => string.Join(" | ",
        ctx.Db.InventoryItems.AsNoTracking().OrderBy(i => i.Id)
            .Select(i => $"{i.Id}={i.StockActual}@{i.ActualizadoEn:O}").ToList()
            .Append($"movimientos={ctx.Db.InventoryMovements.AsNoTracking().Count()}")
            .Append($"demanda={ctx.Db.UncoveredDemands.AsNoTracking().Count()}"));

    /// <summary>Producto de $350; con receta gasta 3 piezas de un insumo.</summary>
    private static Product Producto(PedidosTestContext ctx, bool conReceta, int stock, int minimo = 1)
    {
        var insumo = new InventoryItem
        {
            Id = Guid.NewGuid(), Nombre = "Rosa roja", StockActual = stock, StockMinimo = minimo,
            Tipo = "FLOR", UnidadMedida = "pza", Activo = true, ActualizadoEn = Ahora.AddDays(-5)
        };
        ctx.Db.InventoryItems.Add(insumo);
        var producto = ctx.AgregarProducto(precio: 350m);
        if (conReceta)
            ctx.Db.ProductRecipes.Add(new ProductRecipe
            {
                Id = Guid.NewGuid(), ProductId = producto.Id, InventoryItemId = insumo.Id, CantidadRequerida = 3
            });
        ctx.Db.SaveChanges();
        return producto;
    }

    private static Order PedidoCon(PedidosTestContext ctx, Product producto, string estado)
    {
        var pedido = ctx.AgregarPedido(Manana, estado, total: 350m);
        ctx.Db.OrderItems.Add(new OrderItem
        {
            Id = Guid.NewGuid(), OrderId = pedido.Id, ProductId = producto.Id,
            Cantidad = 1, PrecioUnitario = 350m, Subtotal = 350m
        });
        ctx.Db.SaveChanges();
        return pedido;
    }

    /// <summary>Pedido con saldo completo, nacido de una solicitud de venta instantánea aceptada.</summary>
    private static Order PedidoInstantaneo(PedidosTestContext ctx, Product producto)
    {
        var pedido = PedidoCon(ctx, producto, EstadosPedido.EnPreparacion);
        pedido.TipoPedido     = "INSTANTANEO";
        pedido.SaldoPendiente = 350m;
        ctx.Db.SolicitudesVentaInstantanea.Add(new SolicitudVentaInstantanea
        {
            Id = Guid.NewGuid(), CustomerId = ctx.ClienteId, ProductId = producto.Id, Cantidad = 1,
            Estado = "ACEPTADA", OrderId = pedido.Id
        });
        ctx.Db.SaveChanges();
        return pedido;
    }

    private static CreatePhysicalOrderRequestDto Mostrador(Guid productoId, int cantidad) => new()
    {
        NombreCliente = "Cliente mostrador",
        FechaEntrega  = Hoy,
        TipoPedido    = "INSTANTANEO",
        Items         = [new OrderItemRequestDto { ProductId = productoId, Cantidad = cantidad }],
        MontoPagado   = 350m * cantidad,
        MetodoPago    = "EFECTIVO"
    };

    private static DireccionDto Direccion() => new()
    {
        Calle = "Av. Juárez 120", Colonia = "Centro", Municipio = "Huejutla", Estado = "Hidalgo",
        Referencias = "Portón verde"
    };

    private static Task Cambiar(PedidosTestContext ctx, Guid pedidoId, Guid admin, string estado) =>
        ctx.CrearOrderService().CambiarEstadoAsync(pedidoId,
            new UpdateOrderStatusRequestDto
            {
                NuevoEstado       = estado,
                MotivoCancelacion = estado == EstadosPedido.Cancelado ? "prueba" : null
            },
            ["ADMIN"], usuarioActor: admin);

    private static Task<OrderResponseDto> Pagar(
        PedidosTestContext ctx, Guid pedidoId, Guid admin, decimal monto, Guid clave) =>
        ctx.CrearOrderService().RegistrarPagoAsync(pedidoId,
            new RegisterPaymentRequestDto { Monto = monto, Metodo = "EFECTIVO", IdLocalOffline = clave },
            usuarioActor: admin);

    /// <summary>Con rol ADMIN: es quien recibiría el aviso STOCK_BAJO.</summary>
    private static Guid AgregarAdmin(PedidosTestContext ctx)
    {
        var rol = new Role { Id = Guid.NewGuid(), Nombre = "ADMIN" };
        ctx.Db.Roles.Add(rol);
        var id = ctx.AgregarEmpleado("Admin");
        ctx.Db.UserRoles.Add(new UserRole { UserId = id, RoleId = rol.Id });
        ctx.Db.SaveChanges();
        return id;
    }

    private sealed class RegistroWhatsApp : IWhatsAppNotifier
    {
        public List<string> Eventos { get; } = [];

        public Task<int> EncolarAsync(string tipoEvento, string texto, string? entidadTipo = null,
            Guid? entidadId = null, TimeSpan? deduplicarVentana = null)
        {
            Eventos.Add(tipoEvento);
            return Task.FromResult(1);
        }

        public Task<int> EncolarPruebaAsync(Guid? recipientId) => Task.FromResult(0);
    }
}
