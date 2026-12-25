using System.Text.Json;
using FloreriaBautista.Models;
using FloreriaBautista.Models.DTOs.Orders;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Venta anticipada que registra el personal: datos obligatorios, recoger en
/// sucursal o entregar a domicilio, envío, anticipo y cliente por nombre y teléfono.
/// </summary>
public class VentaAnticipadaPersonalTests
{
    private static readonly DateOnly Hoy = new(2026, 10, 20);

    // ── Datos obligatorios (AC-12) ────────────────────────────────

    public static TheoryData<string, Action<CreatePhysicalOrderRequestDto>> Faltantes => new()
    {
        { "Escribe el nombre del cliente.",                    r => r.NombreCliente = "   " },
        { "Escribe el nombre del cliente.",                    r => r.NombreCliente = " cliente  MOSTRADOR " },
        { "El nombre del cliente admite máximo 100 caracteres.", r => r.NombreCliente = new string('a', 101) },
        { "Escribe qué se va a vender.",                       r => r.Notas = " " },
        { "Elige la fecha de entrega.",                        r => r.FechaEntrega = default },
        { "La fecha de entrega no puede ser anterior a hoy.",  r => r.FechaEntrega = Hoy.AddDays(-1) },
        { "Elige la hora de entrega.",                         r => r.HoraEntrega = null },
        { "Escribe el teléfono del cliente a 10 dígitos.",     r => r.Telefono = null },
        { "Escribe el teléfono del cliente a 10 dígitos.",     r => r.Telefono = "771 123 456" },
        { "Escribe el teléfono del cliente a 10 dígitos.",     r => r.Telefono = "+52 771 123 4567" },
        { "Escribe el teléfono del cliente a 10 dígitos.",     r => r.Telefono = "77112345a7" },
        { "Dirección no válida. Valores admitidos: SUCURSAL_AHUATITLA, SUCURSAL_HUIZI, DOMICILIO.",
                                                               r => r.PuntoEntrega = "OTRA" },
        { "Elige la dirección: sucursal Ahuatitla, sucursal Huizi o entrega a domicilio.",
                                                               r => { r.PuntoEntrega = null; r.Direccion = null; } },
        { "Escribe la calle de entrega.",                      r => r.Direccion = null },
        { "Escribe la calle de entrega.",                      r => r.Direccion!.Calle = "" },
        { "Escribe la colonia de entrega.",                    r => r.Direccion!.Colonia = null! },
        { "Escribe el municipio de entrega.",                  r => r.Direccion!.Municipio = " " },
        { "Escribe las referencias de la entrega.",            r => r.Direccion!.Referencias = null },
        { "Las referencias admiten máximo 255 caracteres.",    r => r.Direccion!.Referencias = new string('a', 256) },
        { "El código postal admite máximo 10 caracteres.",     r => r.Direccion!.Cp = "12345678901" },
        { "El costo de envío debe estar entre $0 y $20,000.",  r => r.CostoEnvio = -1m },
        { "El costo de envío debe estar entre $0 y $20,000.",  r => r.CostoEnvio = 20000.01m },
        { "El costo de envío admite máximo 2 decimales.",      r => r.CostoEnvio = 10.005m },
    };

    [Theory]
    [MemberData(nameof(Faltantes))]
    public async Task Sin_un_dato_obligatorio_no_se_guarda_nada(string mensaje, Action<CreatePhysicalOrderRequestDto> quitar)
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var ana      = ctx.AgregarEmpleado("Ana");
        var clientes = ctx.Db.Customers.Count();
        var encargo  = Encargo();
        quitar(encargo);

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearOrderService().CrearPedidoFisicoAsync(encargo, ana));

        Assert.Equal(mensaje, ex.Message);
        Assert.Empty(ctx.Db.Orders);
        Assert.Equal(clientes, ctx.Db.Customers.Count());
    }

    [Fact]
    public async Task Solo_con_catalogo_la_descripcion_es_opcional()
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var encargo = Encargo();
        encargo.Notas = null;
        encargo.Items = [new OrderItemRequestDto { ProductId = ctx.AgregarProducto(350m).Id, Cantidad = 1 }];

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(encargo, ctx.AgregarEmpleado("Ana"));

        Assert.Equal(350m, pedido.Total);
    }

    // ── Domicilio y sucursal (AC-15, AC-17, AC-18) ────────────────

    [Theory]
    [InlineData("DOMICILIO")]
    [InlineData(null)] // La app 1.1.1 no envía puntoEntrega.
    public async Task A_domicilio_suma_el_envio_y_guarda_Hidalgo(string? punto)
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var encargo = Encargo();
        encargo.PuntoEntrega      = punto;
        encargo.CostoEnvio        = 80.50m;
        encargo.Direccion!.Calle  = "  Av. Juárez 120 ";
        encargo.Direccion!.Estado = "Veracruz";

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(encargo, ctx.AgregarEmpleado("Ana"));

        Assert.Equal(580.50m, pedido.Total);
        Assert.Equal(80.50m, pedido.CostoEnvio);
        Assert.Equal("Av. Juárez 120", pedido.Direccion.Calle);
        Assert.Equal("Centro", pedido.Direccion.Colonia);
        Assert.Equal("Huejutla", pedido.Direccion.Municipio);
        Assert.Equal("Portón verde", pedido.Direccion.Referencias);
        Assert.Equal("Hidalgo", pedido.Direccion.Estado);
        Assert.Equal(new TimeOnly(10, 30), pedido.HoraEntrega);
    }

    [Fact]
    public async Task A_domicilio_sin_envio_el_total_son_los_productos()
    {
        using var ctx = VentaPrecioLibreTests.Contexto();

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(Encargo(), ctx.AgregarEmpleado("Ana"));

        Assert.Equal(500m, pedido.Total);
    }

    [Theory]
    [InlineData("SUCURSAL_AHUATITLA", "Recoge en sucursal Ahuatitla")]
    [InlineData(" sucursal_huizi ", "Recoge en sucursal Huizi")]
    public async Task En_sucursal_no_pide_direccion_ni_cobra_envio(string punto, string calle)
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var ana     = ctx.AgregarEmpleado("Ana");
        var encargo = Encargo();
        encargo.PuntoEntrega = punto;
        encargo.Direccion    = null;
        var conDatosDeSobra  = Encargo();
        conDatosDeSobra.PuntoEntrega = punto;
        conDatosDeSobra.CostoEnvio   = 120m;

        foreach (var peticion in new[] { encargo, conDatosDeSobra })
        {
            var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(peticion, ana);

            Assert.Equal(500m, pedido.Total);
            Assert.Null(pedido.CostoEnvio);
            Assert.Equal(calle, pedido.Direccion.Calle);
            Assert.Equal("", pedido.Direccion.Colonia);
            Assert.Equal("", pedido.Direccion.Municipio);
            Assert.Equal("Hidalgo", pedido.Direccion.Estado);
            Assert.Null(pedido.Direccion.Referencias);
        }
    }

    // ── Anticipo (AC-10, AC-13) ───────────────────────────────────

    [Theory]
    [InlineData(null, 0, 500, 0)]
    [InlineData(0, 0, 500, 0)]
    [InlineData(200, 1, 300, 200)]
    [InlineData(500, 1, 0, 500)]
    public async Task El_anticipo_puede_faltar_ser_parcial_o_liquidar(int? anticipo, int pagos, int saldo, int pagado)
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var encargo = Encargo();
        encargo.MontoPagado = anticipo;
        encargo.MetodoPago  = anticipo > 0 ? "EFECTIVO" : null;

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(encargo, ctx.AgregarEmpleado("Ana"));

        Assert.Equal(saldo, pedido.SaldoPendiente);
        Assert.Equal(pagos, pedido.Pagos.Count);
        Assert.Equal(pagado, pedido.Pagos.Sum(p => p.Monto));
        Assert.Equal("PENDIENTE_VALIDACION", pedido.EstadoPedido);
    }

    [Fact]
    public async Task Con_anticipo_pide_la_forma_de_pago()
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var encargo = Encargo();
        encargo.MontoPagado = 200m;

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearOrderService().CrearPedidoFisicoAsync(encargo, ctx.AgregarEmpleado("Ana")));

        Assert.Equal("Debe indicar el método de pago para registrar el cobro.", ex.Message);
        Assert.Empty(ctx.Db.Orders);
    }

    // ── Cliente por nombre y teléfono (AC-14) ─────────────────────

    [Fact]
    public async Task Mismo_nombre_y_otro_telefono_es_otro_cliente()
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var ana = ctx.AgregarEmpleado("Ana");
        ctx.Db.Customers.Add(new Customer
        {
            Id = Guid.NewGuid(), TipoCliente = "FISICO", Nombre = "Lucía", Telefono = "771 000 0000"
        });
        ctx.Db.SaveChanges();

        var nuevo   = await ctx.CrearOrderService().CrearPedidoFisicoAsync(Encargo(), ana);
        var repite  = await ctx.CrearOrderService().CrearPedidoFisicoAsync(Encargo(), ana);
        var anterior = Encargo();
        anterior.Telefono = "7710000000";
        var mismo   = await ctx.CrearOrderService().CrearPedidoFisicoAsync(anterior, ana);

        Assert.Equal("7711234567", ClienteDe(ctx, nuevo.Id).Telefono);
        Assert.Equal(ClienteDe(ctx, nuevo.Id).Id, ClienteDe(ctx, repite.Id).Id);
        Assert.Equal("771 000 0000", ClienteDe(ctx, mismo.Id).Telefono);
        Assert.Equal(2, ctx.Db.Customers.Count(c => c.Nombre == "Lucía"));
    }

    // ── Lo que no cambia ──────────────────────────────────────────

    [Fact]
    public async Task La_venta_de_mostrador_sigue_sin_pedir_datos()
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var ana = ctx.AgregarEmpleado("Ana");

        var pedido = await ctx.CrearOrderService().CrearPedidoFisicoAsync(new CreatePhysicalOrderRequestDto
        {
            NombreCliente = "Cliente Mostrador",
            FechaEntrega  = Hoy,
            Items         = [new OrderItemRequestDto { ProductId = ctx.AgregarProducto(350m).Id, Cantidad = 1 }],
            MontoPagado   = 350m,
            MetodoPago    = "EFECTIVO"
        }, ana);

        var guardado = ctx.Recargar(pedido.Id);
        Assert.Equal("ENTREGADO", guardado.EstadoPedido);
        Assert.Equal("", guardado.DireccionEntregaCalle);
        Assert.Equal("", guardado.DireccionEntregaEstado);
        Assert.Equal(ana, guardado.AtendidoPorUsuarioId);
    }

    [Theory]
    [InlineData("Hidalgo", true)]
    [InlineData(null, false)]
    public async Task Una_venta_de_mostrador_con_envio_sigue_exigiendo_la_direccion_completa(string? estado, bool seGuarda)
    {
        using var ctx = VentaPrecioLibreTests.Contexto();
        var ana   = ctx.AgregarEmpleado("Ana");
        var venta = new CreatePhysicalOrderRequestDto
        {
            NombreCliente = "Cliente con envío",
            FechaEntrega  = Hoy,
            Items         = [new OrderItemRequestDto { ProductId = ctx.AgregarProducto(350m).Id, Cantidad = 1 }],
            CostoEnvio    = 120m,
            Direccion     = new DireccionDto { Calle = "Calle 1", Colonia = "Centro", Municipio = "Huejutla", Estado = estado! }
        };

        if (seGuarda)
        {
            Assert.Equal(470m, (await ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ana)).Total);
            return;
        }
        await Assert.ThrowsAsync<AppException>(() => ctx.CrearOrderService().CrearPedidoFisicoAsync(venta, ana));
        Assert.Empty(ctx.Db.Orders);
    }

    // ── Contrato JSON y validación automática ─────────────────────

    [Fact]
    public void El_contrato_acepta_los_campos_nuevos()
    {
        const string json = """
            { "nombreCliente": "Lucía", "telefono": "7711234567", "fechaEntrega": "2026-10-20", "horaEntrega": "10:30:00",
              "tipoPedido": "ANTICIPADO", "puntoEntrega": "DOMICILIO", "notas": "Ramo de rosas", "costoEnvio": 80,
              "direccion": { "calle": "Calle 1", "colonia": "Centro", "municipio": "Huejutla", "referencias": "Portón" },
              "items": [ { "productId": "f1b00000-0000-4000-8000-000000000001", "cantidad": 1, "precioLibre": 45.5 } ] }
            """;

        var peticion = JsonSerializer.Deserialize<CreatePhysicalOrderRequestDto>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(new TimeOnly(10, 30), peticion.HoraEntrega);
        Assert.Equal("DOMICILIO", peticion.PuntoEntrega);
        Assert.Equal(45.5m, peticion.Items[0].PrecioLibre);
        Assert.Equal(ProductosPrecioLibre.Ramo, peticion.Items[0].ProductId);
        Assert.True(EsValida(peticion)); // Sin estado: no se rechaza antes de llegar al servicio.
    }

    [Fact]
    public void El_pedido_web_sigue_exigiendo_la_direccion_completa()
    {
        var peticion = new CreateOrderRequestDto
        {
            FechaEntrega = Hoy,
            Direccion    = new DireccionDto { Calle = "Calle 1", Colonia = "Centro", Municipio = "Huejutla" },
            Items        = [new OrderItemRequestDto { ProductId = Guid.NewGuid(), Cantidad = 1 }]
        };

        Assert.False(EsValida(peticion));
        peticion.Direccion.Estado = "Hidalgo";
        Assert.True(EsValida(peticion));
    }

    // La misma validación que corre [ApiController] antes de entrar al controlador.
    private static bool EsValida(object peticion)
    {
        var servicios = new ServiceCollection().AddLogging();
        servicios.AddMvcCore().AddDataAnnotations();
        using var proveedor = servicios.BuildServiceProvider();
        var contexto = new ActionContext();
        proveedor.GetRequiredService<IObjectModelValidator>().Validate(contexto, null, "", peticion);
        return contexto.ModelState.IsValid;
    }

    private static Customer ClienteDe(PedidosTestContext ctx, Guid pedidoId) =>
        ctx.Db.Orders.AsNoTracking().Include(o => o.Customer).Single(o => o.Id == pedidoId).Customer;

    private static CreatePhysicalOrderRequestDto Encargo() => new()
    {
        NombreCliente = "Lucía",
        Telefono      = "771-123 4567",
        FechaEntrega  = Hoy,
        HoraEntrega   = new TimeOnly(10, 30),
        TipoPedido    = "ANTICIPADO",
        PuntoEntrega  = "DOMICILIO",
        Notas         = "Ramo de 24 rosas rojas",
        Direccion     = new DireccionDto
        {
            Calle = "Av. Juárez 120", Colonia = "Centro", Municipio = "Huejutla", Referencias = "Portón verde"
        },
        Items         = [VentaPrecioLibreTests.Libre(ProductosPrecioLibre.Ramo, 500m)]
    };
}
