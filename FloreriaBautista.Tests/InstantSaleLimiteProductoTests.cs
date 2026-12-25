using FloreriaBautista.Models.DTOs.InstantSales;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services;
using FloreriaBautista.Services.Audit;
using FloreriaBautista.Services.Interfaces;
using FloreriaBautista.Services.Realtime;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// ventas-sin-insumos (AC-02, AC-09, AC-10): la solicitud de venta instantánea se limita solo
/// por el máximo configurado en el producto, nunca por los insumos.
/// </summary>
public class InstantSaleLimiteProductoTests
{
    private static readonly DateTime Ahora = new(2026, 10, 20, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Mas_del_maximo_se_rechaza_diciendo_el_maximo_y_sin_mencionar_existencias()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var producto = Producto(ctx, limite: 5, conReceta: true);
        var avisos   = new RegistroSolicitudes();

        var r = await Solicitar(ctx, producto, cantidad: 6, avisos);

        Assert.Equal("RECHAZADA", r.Estado);
        Assert.Equal("Este producto admite máximo 5 por solicitud. Pide menos piezas o haz un pedido anticipado.",
            r.MotivoRechazo);
        var guardada = Assert.Single(ctx.Db.SolicitudesVentaInstantanea.AsNoTracking().ToList());
        Assert.Equal("RECHAZADA", guardada.Estado);
        Assert.Equal(r.MotivoRechazo, guardada.MotivoRechazo);
        Assert.NotNull(guardada.DecididaEn);
        Assert.Equal(0, avisos.Pendientes);
        Assert.Empty(ctx.Db.UncoveredDemands.AsNoTracking().ToList());
    }

    [Theory]
    [InlineData(5, 5, true)]      // justo el máximo, con insumos en 0
    [InlineData(5, 5, false)]     // sin receta
    [InlineData(null, 500, true)] // sin máximo, con insumos en 0
    [InlineData(null, 500, false)]
    public async Task Dentro_del_maximo_o_sin_maximo_queda_pendiente(int? limite, int cantidad, bool conReceta)
    {
        using var ctx = new PedidosTestContext(Ahora);
        var producto = Producto(ctx, limite, conReceta);
        var avisos   = new RegistroSolicitudes();

        var r = await Solicitar(ctx, producto, cantidad, avisos);

        Assert.Equal("PENDIENTE", r.Estado);
        Assert.Null(r.MotivoRechazo);
        Assert.Equal(1, avisos.Pendientes);
        Assert.Empty(ctx.Db.UncoveredDemands.AsNoTracking().ToList());
    }

    [Fact]
    public async Task Un_producto_no_habilitado_se_sigue_rechazando_por_su_motivo()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var producto = Producto(ctx, limite: 5, conReceta: false);
        producto.PermiteVentaInstantanea = false;
        ctx.Db.SaveChanges();

        var r = await Solicitar(ctx, producto, cantidad: 6, new RegistroSolicitudes());

        Assert.Equal("RECHAZADA", r.Estado);
        Assert.StartsWith("Este producto requiere al menos una semana de anticipación.", r.MotivoRechazo);
    }

    // ── Andamiaje ─────────────────────────────────────────────────

    private static Task<InstantSaleResponseDto> Solicitar(
        PedidosTestContext ctx, Product producto, int cantidad, IRealtimeNotifier avisos) =>
        new InstantSaleService(ctx.Db, ctx.Fechas, new AuditService(ctx.Db, NullLogger<AuditService>.Instance),
                avisos, NullLogger<InstantSaleService>.Instance)
            .CrearSolicitudAsync(ctx.ClienteId,
                new CreateInstantSaleRequestDto { ProductId = producto.Id, Cantidad = cantidad });

    private static Product Producto(PedidosTestContext ctx, int? limite, bool conReceta)
    {
        var producto = ctx.AgregarProducto();
        producto.PermiteVentaInstantanea = true;
        producto.LimiteVentaInstantanea  = limite;
        if (conReceta)
        {
            var insumo = new InventoryItem
            {
                Id = Guid.NewGuid(), Nombre = "Rosa roja", StockActual = 0, StockMinimo = 1,
                Tipo = "FLOR", UnidadMedida = "pza", Activo = true
            };
            ctx.Db.InventoryItems.Add(insumo);
            ctx.Db.ProductRecipes.Add(new ProductRecipe
            {
                Id = Guid.NewGuid(), ProductId = producto.Id, InventoryItemId = insumo.Id, CantidadRequerida = 1
            });
        }
        ctx.Db.SaveChanges();
        return producto;
    }

    /// <summary>Cuenta los avisos de solicitud pendiente que recibiría el administrador.</summary>
    private sealed class RegistroSolicitudes : IRealtimeNotifier
    {
        public int Pendientes { get; private set; }

        public Task SolicitudPendienteAsync(SolicitudVentaInstantaneaDto solicitud)
        {
            Pendientes++;
            return Task.CompletedTask;
        }

        public Task SolicitudEscaladaAsync(SolicitudVentaInstantaneaDto solicitud, Guid responsableId) => Task.CompletedTask;
        public Task SolicitudDecididaAsync(Guid solicitudId, SolicitudVentaInstantaneaDto solicitud) => Task.CompletedTask;
        public Task PedidoNuevoAsync(PedidoNuevoNotificacion notificacion) => Task.CompletedTask;
        public Task PedidoAnticipadoInformativoAsync(PedidoNuevoNotificacion notificacion) => Task.CompletedTask;
        public Task ReporteErrorCreadoAsync(Guid reporteId, string tipoRegistro, string nombreEmpleado) => Task.CompletedTask;
        public Task PedidoCambioEstadoAsync(Guid orderId, Guid empleadoId, string nuevoEstado) => Task.CompletedTask;
    }
}
