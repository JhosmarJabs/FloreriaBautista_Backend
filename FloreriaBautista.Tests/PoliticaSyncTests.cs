using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using FloreriaBautista.Controllers.Admin;
using FloreriaBautista.Controllers.Employee;
using FloreriaBautista.Models.DTOs.Common;
using FloreriaBautista.Models.DTOs.Sync;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services;
using FloreriaBautista.Services.Audit;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Política de sincronización (ADMIN), estado por empleado y la política + resumen
/// de caja dentro del sync del empleado (offline-first-02). El 401/403 reales por
/// HTTP se verifican en QA; aquí se comprueba que la restricción exista en el
/// servidor (atributo Authorize) y la lógica de cada acción.
/// </summary>
public class PoliticaSyncTests
{
    private static readonly DateTime Mediodia = new(2026, 8, 11, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Hoy      = new(2026, 8, 11);

    private static ActualizarMobileSyncSettingsRequest Valida() => new()
    {
        Modo = "ADAPTATIVA", IntervaloMinutos = 30, PreferirWifi = false,
        DatosMoviles = "SOLO_PRIORITARIAS", LoteMinimo = 10, ReintentoMaximoMinutos = 15
    };

    private static IList<ValidationResult> Validar(object modelo)
    {
        var r = new List<ValidationResult>();
        Validator.TryValidateObject(modelo, new ValidationContext(modelo), r, validateAllProperties: true);
        return r;
    }

    private static ControllerContext Contexto(Guid usuarioId) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", usuarioId.ToString())], "test"))
        }
    };

    private static AdminMobileSyncSettingsController Admin(PedidosTestContext ctx, IMemoryCache cache, Guid adminId) =>
        new(ctx.Db, cache, new AuditService(ctx.Db, NullLogger<AuditService>.Instance), ctx.Fechas)
        { ControllerContext = Contexto(adminId) };

    private static EmployeeSyncController Sync(PedidosTestContext ctx, IMemoryCache cache, Guid usuarioId) =>
        new(new ProductService(ctx.Db, NullLogger<ProductService>.Instance), ctx.CrearOrderService(),
            ctx.Fechas, ctx.Db, ctx.CrearCorteService(), cache, NullLogger<EmployeeSyncController>.Instance)
        { ControllerContext = Contexto(usuarioId) };

    private static T Datos<T>(IActionResult r) =>
        Assert.IsType<ApiResponseDto<T>>(Assert.IsType<OkObjectResult>(r).Value).Data!;

    // ── AC-02-09 (restricción en el servidor) ─────────────────────

    [Fact]
    public void El_Controlador_De_Administracion_Exige_Rol_ADMIN()
    {
        var auth = Assert.Single(typeof(AdminMobileSyncSettingsController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>());
        Assert.Equal("ADMIN", auth.Roles);
    }

    // ── AC-02-10 ──────────────────────────────────────────────────

    [Fact]
    public void Una_Configuracion_Valida_Pasa() => Assert.Empty(Validar(Valida()));

    [Theory]
    [InlineData("intervalo", 14)]
    [InlineData("intervalo", 721)]
    [InlineData("lote", 0)]
    [InlineData("lote", 51)]
    [InlineData("reintento", 0)]
    [InlineData("reintento", 61)]
    public void Los_Numeros_Fuera_De_Rango_Se_Rechazan_Con_El_Campo(string campo, int valor)
    {
        var r = Valida();
        string miembro;
        switch (campo)
        {
            case "intervalo": r.IntervaloMinutos = valor; miembro = nameof(r.IntervaloMinutos); break;
            case "lote":      r.LoteMinimo = valor; miembro = nameof(r.LoteMinimo); break;
            default:          r.ReintentoMaximoMinutos = valor; miembro = nameof(r.ReintentoMaximoMinutos); break;
        }
        Assert.Contains(Validar(r), e => e.MemberNames.Contains(miembro));
    }

    [Fact]
    public void Los_Limites_Del_Rango_Son_Validos()
    {
        var r = Valida();
        r.IntervaloMinutos = 15; r.LoteMinimo = 1; r.ReintentoMaximoMinutos = 1;
        Assert.Empty(Validar(r));
        r.IntervaloMinutos = 720; r.LoteMinimo = 50; r.ReintentoMaximoMinutos = 60;
        Assert.Empty(Validar(r));
    }

    [Theory]
    [InlineData("MANUAL")]
    [InlineData("total")]
    [InlineData("")]
    public void Un_Modo_Desconocido_Se_Rechaza(string modo)
    {
        var r = Valida(); r.Modo = modo;
        Assert.Contains(Validar(r), e => e.MemberNames.Contains(nameof(r.Modo)));
    }

    [Fact]
    public void Datos_Moviles_Desconocido_O_Campos_Ausentes_Se_Rechazan()
    {
        var r = Valida(); r.DatosMoviles = "NUNCA";
        Assert.Contains(Validar(r), e => e.MemberNames.Contains(nameof(r.DatosMoviles)));

        var vacio = new ActualizarMobileSyncSettingsRequest();
        Assert.Equal(6, Validar(vacio).Count);
    }

    // ── GET / PUT ─────────────────────────────────────────────────

    [Fact]
    public async Task GET_Sin_Fila_Devuelve_Los_Valores_Por_Defecto()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");

        var p = Datos<MobileSyncPolicyDto>(await Admin(ctx, new MemoryCache(new MemoryCacheOptions()), admin).Obtener());

        Assert.Equal("PERIODICA", p.Modo);
        Assert.Equal(60, p.IntervaloMinutos);
        Assert.True(p.PreferirWifi);
        Assert.Equal("PERMITIDOS", p.DatosMoviles);
        Assert.Equal(5, p.LoteMinimo);
        Assert.Equal(5, p.ReintentoMaximoMinutos);
    }

    [Fact]
    public async Task PUT_Guarda_Audita_Antes_Y_Despues_Y_Recrea_La_Fila_Borrada()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");
        var cache = new MemoryCache(new MemoryCacheOptions());

        var guardada = Datos<MobileSyncPolicyDto>(await Admin(ctx, cache, admin).Actualizar(Valida()));

        Assert.Equal("ADAPTATIVA", guardada.Modo);
        Assert.Equal(admin, guardada.ActualizadoPor);
        var fila = ctx.Db.MobileSyncSettings.Single();
        Assert.Equal(1, fila.Id);
        Assert.Equal(30, fila.IntervaloMinutos);

        var auditoria = ctx.Db.AuditLogs.Single(a => a.Entidad == "MobileSyncSettings");
        Assert.Equal("ACTUALIZAR", auditoria.Accion);
        Assert.Contains("antes", auditoria.Detalles!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("despues", auditoria.Detalles!, StringComparison.OrdinalIgnoreCase);
    }

    // ── AC-02-11 / AC-02-12 / AC-02-13 ────────────────────────────

    [Fact]
    public async Task Un_Cambio_De_Politica_Se_Ve_En_El_Siguiente_Sync_Porque_La_Cache_Se_Invalida()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");
        var ana   = ctx.AgregarEmpleado("Ana");
        var cache = new MemoryCache(new MemoryCacheOptions());

        var antes = Datos<EmployeeSyncResponseDto>(await Sync(ctx, cache, ana).Sync(null, null, null));
        Assert.Equal("PERIODICA", antes.Politica!.Modo);   // queda en caché

        await Admin(ctx, cache, admin).Actualizar(Valida());

        var despues = Datos<EmployeeSyncResponseDto>(await Sync(ctx, cache, ana).Sync(null, null, null));
        Assert.Equal("ADAPTATIVA", despues.Politica!.Modo);
        Assert.Equal(30, despues.Politica.IntervaloMinutos);
    }

    [Fact]
    public async Task El_Sync_Trae_Resumen_De_Caja_Igual_Al_Preview_Y_Registra_El_Estado()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");
        var ana   = ctx.AgregarEmpleado("Ana");
        var rol   = new Role { Id = Guid.NewGuid(), Nombre = "EMPLEADO" };
        ctx.Db.Roles.Add(rol);
        ctx.Db.UserRoles.Add(new UserRole { UserId = ana, RoleId = rol.Id });
        ctx.Db.SaveChanges();

        var venta = ctx.AgregarPedido(Hoy, "ENTREGADO", atendidoPor: ana, fechaCreacion: Mediodia, total: 400m);
        ctx.AgregarPagoEfectivo(venta.Id, Mediodia, 400m);
        var cache = new MemoryCache(new MemoryCacheOptions());

        var sync = Datos<EmployeeSyncResponseDto>(await Sync(ctx, cache, ana).Sync(null, 3, "1.2.0"));

        var preview = await ctx.CrearCorteService().PreviewAsync(ana);
        Assert.NotNull(sync.Politica);
        Assert.Equal(preview.TotalEfectivo, sync.ResumenCaja!.Preview.TotalEfectivo);
        Assert.Equal(preview.EfectivoEsperado, sync.ResumenCaja.Preview.EfectivoEsperado);
        Assert.Equal(preview.PedidosContados, sync.ResumenCaja.Preview.PedidosContados);
        Assert.Null(sync.ResumenCaja.CorteDelDia);

        var estado = Datos<List<EstadoSyncEmpleadoDto>>(await Admin(ctx, cache, admin).Estado());
        var fila = Assert.Single(estado);
        Assert.Equal(ana, fila.UsuarioId);
        Assert.Equal(3, fila.PendientesReportados);
        Assert.Equal("1.2.0", fila.VersionApp);
        Assert.Equal(0, fila.MinutosDesdeUltima);
        Assert.Equal(Mediodia, fila.UltimaSincronizacionEn!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task Una_App_Que_No_Manda_Pendientes_Ni_Version_Sincroniza_Con_Cero_Y_Vacio()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana   = ctx.AgregarEmpleado("Ana");
        var cache = new MemoryCache(new MemoryCacheOptions());

        await Sync(ctx, cache, ana).Sync(null, null, null);

        var fila = ctx.Db.MobileSyncStatuses.Single(s => s.UsuarioId == ana);
        Assert.Equal(0, fila.PendientesReportados);
        Assert.Null(fila.VersionApp);
    }

    [Fact]
    public async Task Pendientes_Y_Version_Se_Acotan_Y_El_Segundo_Sync_Actualiza_La_Misma_Fila()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana   = ctx.AgregarEmpleado("Ana");
        var cache = new MemoryCache(new MemoryCacheOptions());

        await Sync(ctx, cache, ana).Sync(null, -5, new string('x', 80));
        var primera = ctx.Db.MobileSyncStatuses.Single();
        Assert.Equal(0, primera.PendientesReportados);
        Assert.Equal(30, primera.VersionApp!.Length);

        await Sync(ctx, cache, ana).Sync(null, 999_999, "2.0.0");
        using var bd = ctx.NuevoContexto();
        var fila = bd.MobileSyncStatuses.Single();
        Assert.Equal(10_000, fila.PendientesReportados);
        Assert.Equal("2.0.0", fila.VersionApp);
    }

    [Fact]
    public async Task El_Sync_Delta_Tambien_Trae_Politica_Y_Resumen()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana   = ctx.AgregarEmpleado("Ana");
        var cache = new MemoryCache(new MemoryCacheOptions());

        var sync = Datos<EmployeeSyncResponseDto>(
            await Sync(ctx, cache, ana).Sync(Mediodia.AddHours(-1), null, null));

        Assert.True(sync.EsDelta);
        Assert.NotNull(sync.Politica);
        Assert.NotNull(sync.ResumenCaja);
    }

    [Fact]
    public async Task El_Resumen_Incluye_El_Corte_Del_Dia_Si_Ya_Se_Cerro()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana   = ctx.AgregarEmpleado("Ana");
        var cache = new MemoryCache(new MemoryCacheOptions());
        var corte = await ctx.CrearCorteService().CerrarAsync(ana,
            new FloreriaBautista.Models.DTOs.Employee.CreateCashCutRequestDto { EfectivoDeclarado = 0m });

        var sync = Datos<EmployeeSyncResponseDto>(await Sync(ctx, cache, ana).Sync(null, null, null));

        Assert.True(sync.ResumenCaja!.Preview.YaCerrado);
        Assert.Equal(corte.Id, sync.ResumenCaja.CorteDelDia!.Id);
    }

    // ── Estado: solo empleados activos, la más antigua primero ────

    [Fact]
    public async Task El_Estado_Lista_Empleados_Activos_Con_La_Sincronizacion_Mas_Antigua_Primero()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");
        var ana   = ctx.AgregarEmpleado("Ana");
        var beto  = ctx.AgregarEmpleado("Beto");
        var cris  = ctx.AgregarEmpleado("Cris");
        var rol   = new Role { Id = Guid.NewGuid(), Nombre = "EMPLEADO" };
        ctx.Db.Roles.Add(rol);
        foreach (var id in new[] { ana, beto, cris })
            ctx.Db.UserRoles.Add(new UserRole { UserId = id, RoleId = rol.Id });
        ctx.Db.Users.Single(u => u.Id == cris).Estado = "INACTIVO";
        ctx.Db.MobileSyncStatuses.Add(new MobileSyncStatus { UsuarioId = ana,  UltimaSincronizacionEn = Mediodia.AddHours(-1) });
        ctx.Db.MobileSyncStatuses.Add(new MobileSyncStatus { UsuarioId = beto, UltimaSincronizacionEn = Mediodia.AddHours(-5), PendientesReportados = 7 });
        ctx.Db.SaveChanges();

        var estado = Datos<List<EstadoSyncEmpleadoDto>>(
            await Admin(ctx, new MemoryCache(new MemoryCacheOptions()), admin).Estado());

        Assert.Equal([beto, ana], estado.Select(e => e.UsuarioId).ToArray());
        Assert.Equal(300, estado[0].MinutosDesdeUltima);
        Assert.Equal(7, estado[0].PendientesReportados);
    }

    [Fact]
    public async Task El_Estado_Sin_Empleados_Devuelve_Lista_Vacia()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var admin = ctx.AgregarEmpleado("Admin");

        var estado = Datos<List<EstadoSyncEmpleadoDto>>(
            await Admin(ctx, new MemoryCache(new MemoryCacheOptions()), admin).Estado());

        Assert.Empty(estado);
    }
}
