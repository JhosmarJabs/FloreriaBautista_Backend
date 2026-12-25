using System.Text;
using System.Text.Json;
using FloreriaBautista.Controllers;
using FloreriaBautista.Controllers.Admin;
using FloreriaBautista.Data;
using FloreriaBautista.Helpers;
using FloreriaBautista.Models.DTOs.ImportExport;
using FloreriaBautista.Models.DTOs.Inventory;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Services;
using FloreriaBautista.Services.ImportExport;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// inventario-sin-sucursal: el insumo ya no tiene sucursal, tiene tipo (FLOR / INSUMO).
/// El nombre viejo solo sobrevive en dos puntos de la API para la app 1.1.1.
/// </summary>
public class InsumoTipoTests
{
    private static readonly DateTime Ahora = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static InventoryService CrearServicio(PedidosTestContext ctx) =>
        new(ctx.Db, NullLogger<InventoryService>.Instance, null!,
            new MemoryCache(new MemoryCacheOptions()), ctx.Fechas, null!, null!, null!);

    private static InventoryItem Agregar(PedidosTestContext ctx, string nombre, string tipo,
        bool activo = true, bool esFlorPrimaria = false)
    {
        var insumo = new InventoryItem
        {
            Id = Guid.NewGuid(), Nombre = nombre, Tipo = tipo, Activo = activo,
            EsFlorPrimaria = esFlorPrimaria, StockActual = 10, StockMinimo = 2, ActualizadoEn = Ahora
        };
        ctx.Db.InventoryItems.Add(insumo);
        ctx.Db.SaveChanges();
        return insumo;
    }

    private static Task<ImportResultDto> ImportarAsync(PedidosTestContext ctx, params string[] lineas) =>
        new ImportService(ctx.Db, NullLogger<ImportService>.Instance).ImportarInventarioAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lineas))), "prueba.csv");

    /// <summary>JSON tal como lo recibe el cliente.</summary>
    private static JsonElement Json(IActionResult respuesta)
    {
        var ok = Assert.IsType<OkObjectResult>(respuesta);
        return JsonSerializer.SerializeToElement(ok.Value, Web).GetProperty("data");
    }

    // ── Regla de valores ─────────────────────────────────────────

    [Theory]
    [InlineData("FLOR", "FLOR")]
    [InlineData("flor", "FLOR")]
    [InlineData(" INSUMO ", "INSUMO")]
    [InlineData("PRINCIPAL", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Normalizar_solo_acepta_FLOR_e_INSUMO(string? texto, string? esperado) =>
        Assert.Equal(esperado, TipoInsumo.Normalizar(texto));

    [Theory]
    [InlineData(true, "FLOR")]
    [InlineData(false, "INSUMO")]
    public void Derivar_usa_la_marca_de_flor_primaria(bool esFlorPrimaria, string esperado) =>
        Assert.Equal(esperado, TipoInsumo.Derivar(esFlorPrimaria));

    [Fact]
    public void El_modelo_crea_la_columna_tipo_con_CHECK_y_sin_sucursal()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=no_existe")
            .UseSnakeCaseNamingConvention()
            .Options);

        var script = db.Database.GenerateCreateScript().ReplaceLineEndings("\n");
        var inicio = script.IndexOf("CREATE TABLE public.inventory_items (", StringComparison.Ordinal);
        Assert.True(inicio >= 0);
        var tabla = script[inicio..script.IndexOf(");\n", inicio, StringComparison.Ordinal)];

        Assert.Contains("tipo character varying(10) NOT NULL DEFAULT 'INSUMO'", tabla);
        Assert.Contains("CONSTRAINT ck_inventory_items_tipo CHECK (tipo IN ('FLOR','INSUMO'))", tabla);
        Assert.DoesNotContain("sucursal", tabla);
    }

    // ── Alta y edición ───────────────────────────────────────────

    [Fact]
    public async Task Alta_guarda_el_tipo_normalizado_aunque_no_coincida_con_flor_primaria()
    {
        using var ctx = new PedidosTestContext(Ahora);

        var creado = await CrearServicio(ctx).CrearAsync(
            new CreateInventoryItemDto { Nombre = "Follaje", Tipo = " flor ", EsFlorPrimaria = false });

        Assert.Equal("FLOR", creado.Tipo);
        using var otra = ctx.NuevoContexto();
        Assert.Equal("FLOR", (await otra.InventoryItems.SingleAsync(i => i.Id == creado.Id)).Tipo);
    }

    [Theory]
    [InlineData(null, true, "FLOR")]
    [InlineData(null, false, "INSUMO")]
    [InlineData("", true, "FLOR")]
    public async Task Alta_sin_tipo_lo_deriva(string? tipo, bool esFlorPrimaria, string esperado)
    {
        using var ctx = new PedidosTestContext(Ahora);

        var creado = await CrearServicio(ctx).CrearAsync(
            new CreateInventoryItemDto { Nombre = "Nuevo", Tipo = tipo, EsFlorPrimaria = esFlorPrimaria });

        Assert.Equal(esperado, creado.Tipo);
    }

    [Fact]
    public async Task Alta_con_tipo_invalido_falla_y_no_guarda()
    {
        using var ctx = new PedidosTestContext(Ahora);

        var error = await Assert.ThrowsAsync<AppException>(() => CrearServicio(ctx).CrearAsync(
            new CreateInventoryItemDto { Nombre = "Nuevo", Tipo = "PRINCIPAL" }));

        Assert.Equal("El tipo debe ser FLOR o INSUMO.", error.Message);
        using var otra = ctx.NuevoContexto();
        Assert.False(await otra.InventoryItems.AnyAsync());
    }

    [Fact]
    public async Task Sucursal_en_el_cuerpo_se_ignora_en_alta_y_edicion()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var svc = CrearServicio(ctx);
        var alta = JsonSerializer.Deserialize<CreateInventoryItemDto>(
            """{"nombre":"Rosa","sucursal":"HUEJUTLA","esFlorPrimaria":true}""", Web)!;
        var edicion = JsonSerializer.Deserialize<UpdateInventoryItemDto>(
            """{"sucursal":"INSUMO","stockMinimo":7}""", Web)!;

        var creado = await svc.CrearAsync(alta);
        Assert.Equal("FLOR", creado.Tipo);

        var editado = await svc.ActualizarAsync(creado.Id, edicion);
        Assert.Equal("FLOR", editado.Tipo);
        Assert.Equal(7, editado.StockMinimo);
    }

    [Fact]
    public async Task Edicion_sin_tipo_lo_conserva_aunque_cambie_flor_primaria()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = Agregar(ctx, "Follaje", "FLOR");

        var editado = await CrearServicio(ctx).ActualizarAsync(insumo.Id,
            new UpdateInventoryItemDto { StockActual = 3, EsFlorPrimaria = false });

        Assert.Equal("FLOR", editado.Tipo);
        Assert.Equal(3, editado.StockActual);
    }

    [Fact]
    public async Task Edicion_cambia_el_tipo_y_rechaza_uno_invalido_sin_guardar_nada()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = Agregar(ctx, "Listón", "FLOR");
        var svc = CrearServicio(ctx);

        Assert.Equal("INSUMO", (await svc.ActualizarAsync(insumo.Id,
            new UpdateInventoryItemDto { Tipo = "insumo" })).Tipo);

        await Assert.ThrowsAsync<AppException>(() => svc.ActualizarAsync(insumo.Id,
            new UpdateInventoryItemDto { Nombre = "Otro", Tipo = "MATRIZ" }));
        await ctx.Db.SaveChangesAsync(); // nada quedó a medias en el contexto

        using var otra = ctx.NuevoContexto();
        var guardado = await otra.InventoryItems.SingleAsync(i => i.Id == insumo.Id);
        Assert.Equal("Listón", guardado.Nombre);
        Assert.Equal("INSUMO", guardado.Tipo);
    }

    // ── Lecturas ─────────────────────────────────────────────────

    [Fact]
    public async Task Filtro_por_tipo_reparte_todos_los_activos_sin_repetir()
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Rosa", "FLOR", esFlorPrimaria: true);
        Agregar(ctx, "Follaje", "FLOR");
        Agregar(ctx, "Listón", "INSUMO");
        Agregar(ctx, "Baja", "FLOR", activo: false);
        var svc = CrearServicio(ctx);

        var flores  = (await svc.ListarAsync("flor", null, null, 1, 100)).Items.Select(i => i.Nombre);
        var insumos = (await svc.ListarAsync("INSUMO", null, null, 1, 100)).Items.Select(i => i.Nombre);

        Assert.Equal(["Follaje", "Rosa"], flores);
        Assert.Equal(["Listón"], insumos);
        Assert.Empty((await svc.ListarAsync("PRINCIPAL", null, null, 1, 100)).Items);
        Assert.Equal(3, (await svc.ListarAsync(null, null, null, 1, 100)).Total);
    }

    [Fact]
    public async Task Lista_indice_delta_y_detalle_traen_tipo_y_no_sucursal()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = Agregar(ctx, "Rosa", "FLOR");
        var api = new AdminInventoryController(CrearServicio(ctx), null!);

        var lecturas = new[]
        {
            Json(await api.Listar(null, null, null)).GetProperty("items")[0],
            Json(await api.Indice()).GetProperty("items")[0],
            Json(await api.Delta(Ahora.AddDays(-1))).GetProperty("items")[0],
            Json(await api.Detalle(insumo.Id))
        };

        Assert.All(lecturas, i =>
        {
            Assert.Equal("FLOR", i.GetProperty("tipo").GetString());
            Assert.False(i.TryGetProperty("sucursal", out _));
        });
    }

    [Fact]
    public async Task Kpis_cuentan_activos_y_no_traen_sucursales()
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Rosa", "FLOR");
        Agregar(ctx, "Listón", "INSUMO");
        Agregar(ctx, "Baja", "FLOR", activo: false);

        var kpis = Json(await new AdminInventoryController(CrearServicio(ctx), null!).ObtenerKpis());

        Assert.Equal(2, kpis.GetProperty("totalRegistros").GetInt32());
        Assert.Equal(2, kpis.GetProperty("sumaAlCosto").GetInt32());
        Assert.False(kpis.TryGetProperty("sucursales", out _));
    }

    [Fact]
    public async Task Alexa_responde_tipo_y_no_sucursal()
    {
        using var ctx = new PedidosTestContext(Ahora);
        var insumo = Agregar(ctx, "Rosa", "FLOR");
        var api = new AlexaController(ctx.Db, null!, CrearServicio(ctx), ctx.Fechas, null!);

        var lista   = Json(await api.GetInventory(null, null)).GetProperty("items")[0];
        var detalle = Json(await api.GetInventoryItem(insumo.Id));

        Assert.All(new[] { lista, detalle }, i =>
        {
            Assert.Equal("Rosa", i.GetProperty("nombre").GetString());
            Assert.Equal("FLOR", i.GetProperty("tipo").GetString());
            Assert.False(i.TryGetProperty("sucursal", out _));
        });
    }

    // ── Exportación e importación ────────────────────────────────

    [Fact]
    public async Task Exportar_pone_tipo_en_el_lugar_de_sucursal_e_incluye_todos()
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Listón", "INSUMO", activo: false);
        Agregar(ctx, "Rosa", "FLOR", esFlorPrimaria: true);

        var (contenido, _) = await new ExportService(ctx.Db, NullLogger<ExportService>.Instance)
            .ExportarInventarioAsync();
        var lineas = Encoding.UTF8.GetString(contenido)
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, lineas.Length);
        Assert.Equal("nombre,stock_actual,stock_minimo,tipo,suma_al_costo,precio_costo,es_flor_primaria,unidad_medida", lineas[0]);
        Assert.StartsWith("Listón,10,2,INSUMO,", lineas[1]);
        Assert.StartsWith("Rosa,10,2,FLOR,", lineas[2]);
    }

    [Fact]
    public async Task Importar_dos_veces_no_duplica_y_cambiar_el_tipo_actualiza()
    {
        using var ctx = new PedidosTestContext(Ahora);
        const string encabezado = "nombre,stock_actual,tipo";

        var primera = await ImportarAsync(ctx, encabezado, "Rosa,5,FLOR", "rosa,6,FLOR");
        var segunda = await ImportarAsync(ctx, encabezado, "ROSA,8,insumo");

        Assert.Equal((1, 1), (primera.Insertados, primera.Actualizados)); // la repetida del mismo lote
        Assert.Equal((0, 1), (segunda.Insertados, segunda.Actualizados));
        var insumo = await ctx.Db.InventoryItems.SingleAsync();
        Assert.Equal("INSUMO", insumo.Tipo);
        Assert.Equal(8, insumo.StockActual);
    }

    [Fact]
    public async Task Importar_con_tipo_invalido_marca_error_solo_en_su_fila()
    {
        using var ctx = new PedidosTestContext(Ahora);

        var r = await ImportarAsync(ctx, "nombre,stock_actual,tipo", "Rosa,5,FLOR", "Listón,5,PRINCIPAL", "Papel,5,INSUMO");

        Assert.Equal((2, 1), (r.Insertados, r.Errores));
        Assert.Equal("Fila 3: 'tipo' debe ser FLOR o INSUMO", Assert.Single(r.DetalleErrores));
        Assert.False(await ctx.Db.InventoryItems.AnyAsync(i => i.Nombre == "Listón"));
    }

    [Fact]
    public async Task Importar_sin_tipo_conserva_el_del_existente_y_deriva_el_del_nuevo()
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Follaje", "FLOR");

        // Archivo viejo: trae sucursal y no trae tipo.
        var r = await ImportarAsync(ctx, "nombre,stock_actual,sucursal,es_flor_primaria",
            "Follaje,20,HUEJUTLA,false", "Girasol,5,PRINCIPAL,true", "Papel,5,INVENTADA,false");

        Assert.Equal((2, 1, 0), (r.Insertados, r.Actualizados, r.Errores));
        var tipos = await ctx.Db.InventoryItems.ToDictionaryAsync(i => i.Nombre, i => i.Tipo);
        Assert.Equal("FLOR", tipos["Follaje"]);
        Assert.Equal("FLOR", tipos["Girasol"]);
        Assert.Equal("INSUMO", tipos["Papel"]);
    }

    [Theory]
    [InlineData("INSUMO", "inactivo-insumo")] // el del mismo tipo gana aunque esté inactivo
    [InlineData("", "activo-flor")]           // sin tipo gana el activo
    public async Task Importar_con_nombres_repetidos_elige_uno_con_la_regla(string tipo, string esperado)
    {
        using var ctx = new PedidosTestContext(Ahora);
        var ids = new Dictionary<string, Guid>
        {
            ["inactivo-flor"]   = Agregar(ctx, "Rosa", "FLOR", activo: false).Id,
            ["inactivo-insumo"] = Agregar(ctx, "Rosa", "INSUMO", activo: false).Id,
            ["activo-flor"]     = Agregar(ctx, "Rosa", "FLOR").Id
        };

        var r = await ImportarAsync(ctx, "nombre,stock_actual,tipo", $"Rosa,99,{tipo}");

        Assert.Equal((0, 1), (r.Insertados, r.Actualizados));
        Assert.Equal(ids[esperado], (await ctx.Db.InventoryItems.SingleAsync(i => i.StockActual == 99)).Id);
    }

    [Fact]
    public async Task Importar_con_nombres_repetidos_de_otro_tipo_elige_el_activo_y_le_cambia_el_tipo()
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Rosa", "FLOR", activo: false);
        var activo = Agregar(ctx, "Rosa", "FLOR");

        await ImportarAsync(ctx, "nombre,stock_actual,tipo", "Rosa,99,INSUMO");

        var cambiado = await ctx.Db.InventoryItems.SingleAsync(i => i.StockActual == 99);
        Assert.Equal(activo.Id, cambiado.Id);
        Assert.Equal("INSUMO", cambiado.Tipo);
    }

    // ── COMPAT-SUCURSAL-1.1.1 (se retira con el alias) ───────────

    [Theory]
    [InlineData(null, "FLOR", "Rosa")]
    [InlineData("INSUMO", null, "Listón")]
    [InlineData("INSUMO", "FLOR", "Listón")] // si llegan los dos, manda tipo
    public async Task Compat_listar_acepta_sucursal_como_sinonimo_de_tipo(string? tipo, string? sucursal, string esperado)
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Rosa", "FLOR");
        Agregar(ctx, "Listón", "INSUMO");

        var items = Json(await new AdminInventoryController(CrearServicio(ctx), null!)
            .Listar(tipo, null, null, sucursal: sucursal)).GetProperty("items");

        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(esperado, items[0].GetProperty("nombre").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Compat_mobile_sync_manda_sucursal_igual_a_tipo(bool delta)
    {
        using var ctx = new PedidosTestContext(Ahora);
        Agregar(ctx, "Rosa", "FLOR");
        Agregar(ctx, "Listón", "INSUMO");
        var api = new AdminMobileSyncController(
            new ProductService(ctx.Db, NullLogger<ProductService>.Instance),
            ctx.CrearOrderService(), CrearServicio(ctx), ctx.Db);

        var inventario = Json(await api.Sync(delta ? Ahora.AddDays(-1) : null)).GetProperty("inventario");

        Assert.Equal(2, inventario.GetArrayLength());
        Assert.All(inventario.EnumerateArray(), i =>
            Assert.Equal(i.GetProperty("tipo").GetString(), i.GetProperty("sucursal").GetString()));
    }
}
