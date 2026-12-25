using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Services;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// inventario-rem-t01: «Eliminar Insumo» es una baja lógica. El insumo queda con
/// Activo = false, conserva sus movimientos, desaparece de las lecturas del inventario
/// y el delta lo devuelve inactivo para que la lista en memoria lo retire.
/// </summary>
public class InventoryEliminarTests
{
    private static readonly DateTime Ahora = new(2026, 12, 11, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime AntesDeLaBaja = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static InventoryService CrearServicio(PedidosTestContext ctx) =>
        new(ctx.Db, NullLogger<InventoryService>.Instance, null!,
            new MemoryCache(new MemoryCacheOptions()), null!, null!, null!, null!);

    private static async Task<InventoryItem> AgregarInsumoConMovimientosAsync(PedidosTestContext ctx, int movimientos = 2)
    {
        var insumo = new InventoryItem
        {
            Id = Guid.NewGuid(), Nombre = "Listón rojo", StockActual = 10, StockMinimo = 2,
            Tipo = "FLOR", UnidadMedida = "pza", Activo = true, ActualizadoEn = AntesDeLaBaja
        };
        ctx.Db.InventoryItems.Add(insumo);
        for (var i = 0; i < movimientos; i++)
        {
            ctx.Db.InventoryMovements.Add(new InventoryMovement
            {
                Id = Guid.NewGuid(), InventoryItemId = insumo.Id, TipoMovimiento = "ENTRADA", Cantidad = 5
            });
        }
        await ctx.Db.SaveChangesAsync();
        return insumo;
    }

    [Fact]
    public async Task Baja_deja_el_insumo_en_BD_con_Activo_false_y_fecha_actualizada()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = await AgregarInsumoConMovimientosAsync(ctx);

        await CrearServicio(ctx).EliminarAsync(insumo.Id);

        using var otra = ctx.NuevoContexto();
        var guardado = await otra.InventoryItems.SingleAsync(i => i.Id == insumo.Id);
        Assert.False(guardado.Activo);
        Assert.True(guardado.ActualizadoEn > AntesDeLaBaja);
    }

    [Fact]
    public async Task Baja_conserva_todos_los_movimientos()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = await AgregarInsumoConMovimientosAsync(ctx, movimientos: 3);

        await CrearServicio(ctx).EliminarAsync(insumo.Id);

        using var otra = ctx.NuevoContexto();
        Assert.Equal(3, await otra.InventoryMovements.CountAsync(m => m.InventoryItemId == insumo.Id));
    }

    [Fact]
    public async Task Insumo_dado_de_baja_no_aparece_en_indice_ni_en_listado()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = await AgregarInsumoConMovimientosAsync(ctx);
        var svc = CrearServicio(ctx);
        Assert.Contains((await svc.ListarIndiceAsync()).Items, i => i.Id == insumo.Id);

        await svc.EliminarAsync(insumo.Id);

        Assert.DoesNotContain((await svc.ListarIndiceAsync()).Items, i => i.Id == insumo.Id);
        Assert.DoesNotContain((await svc.ListarAsync(null, null, null, 1, 100)).Items, i => i.Id == insumo.Id);
    }

    [Fact]
    public async Task Delta_devuelve_el_insumo_dado_de_baja_como_inactivo()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = await AgregarInsumoConMovimientosAsync(ctx);
        var svc = CrearServicio(ctx);

        await svc.EliminarAsync(insumo.Id);

        var delta = await svc.ListarDeltaAsync(AntesDeLaBaja.AddMinutes(1));
        var item = Assert.Single(delta.Items, i => i.Id == insumo.Id);
        Assert.False(item.Activo);
    }

    [Fact]
    public async Task Baja_repetida_sobre_insumo_inactivo_no_falla()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = await AgregarInsumoConMovimientosAsync(ctx);
        var svc = CrearServicio(ctx);

        await svc.EliminarAsync(insumo.Id);
        await svc.EliminarAsync(insumo.Id);

        Assert.False((await ctx.Db.InventoryItems.SingleAsync(i => i.Id == insumo.Id)).Activo);
    }

    [Fact]
    public async Task Baja_de_id_inexistente_lanza_NotFound()
    {
        using var ctx = new PedidosTestContext(Ahora);

        await Assert.ThrowsAsync<NotFoundException>(() => CrearServicio(ctx).EliminarAsync(Guid.NewGuid()));
    }
}
