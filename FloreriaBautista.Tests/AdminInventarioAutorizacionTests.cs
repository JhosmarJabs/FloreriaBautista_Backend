using System.Reflection;
using FloreriaBautista.Controllers.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Registrar un movimiento de inventario cambia el stock, así que es solo de ADMIN
/// (decisión del usuario, 2026-10-25). El EMPLEADO conserva las lecturas: por eso la
/// clase sigue en "ADMIN,EMPLEADO" y la restricción vive en la acción.
/// </summary>
public class AdminInventarioAutorizacionTests
{
    [Fact]
    public void RegistrarMovimiento_exige_solo_ADMIN()
    {
        var accion = typeof(AdminInventoryController).GetMethod(nameof(AdminInventoryController.RegistrarMovimiento));

        Assert.NotNull(accion);
        var atributo = accion!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(atributo);
        Assert.Equal("ADMIN", atributo!.Roles);
    }

    [Fact]
    public void Clase_conserva_ADMIN_y_EMPLEADO_para_las_lecturas()
    {
        var atributo = typeof(AdminInventoryController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(atributo);
        Assert.Equal("ADMIN,EMPLEADO", atributo!.Roles);
    }

    // inventario-rem-t01: la baja lógica de un insumo es solo de ADMIN y vive en la
    // ruta que el cliente ya llama (POST /api/admin/inventory/{id}/delete).
    [Fact]
    public void Eliminar_exige_solo_ADMIN_en_la_ruta_que_llama_el_cliente()
    {
        var accion = typeof(AdminInventoryController).GetMethod(nameof(AdminInventoryController.Eliminar));

        Assert.NotNull(accion);
        var atributo = accion!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(atributo);
        Assert.Equal("ADMIN", atributo!.Roles);
        var post = accion.GetCustomAttribute<HttpPostAttribute>();
        Assert.NotNull(post);
        Assert.Equal("{id:guid}/delete", post!.Template);
    }

    // Decisión #8 (2026-10-27): la predicción de compras es solo para ADMIN.
    [Theory]
    [InlineData(nameof(AdminInventoryController.Forecast))]
    [InlineData(nameof(AdminInventoryController.ObtenerReabastecimiento))]
    [InlineData(nameof(AdminInventoryController.ObtenerPrediccionSurtido))]
    public void Acciones_de_prediccion_exigen_solo_ADMIN(string nombreAccion)
    {
        var accion = typeof(AdminInventoryController).GetMethod(nombreAccion);

        Assert.NotNull(accion);
        var atributo = accion!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(atributo);
        Assert.Equal("ADMIN", atributo!.Roles);
    }
}
