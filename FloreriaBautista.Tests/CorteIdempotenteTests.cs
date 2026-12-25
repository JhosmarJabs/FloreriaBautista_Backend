using FloreriaBautista.Models.DTOs.Employee;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Models.Exceptions;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// Corte de caja idempotente y capturable sin conexión (offline-first-02).
/// InMemory no aplica índices únicos: la carrera real se simula con un interceptor
/// que, justo antes del SaveChanges del corte, guarda "la otra petición" y hace
/// fallar el guardado como lo haría PostgreSQL (23505 sobre ix_cash_cuts_id_local_offline).
/// La carrera contra PostgreSQL de verdad se verifica en QA.
/// </summary>
public class CorteIdempotenteTests
{
    // 11 de agosto de 2026, 12:00 en la florería (UTC-6).
    private static readonly DateTime Mediodia = new(2026, 8, 11, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Hoy      = new(2026, 8, 11);
    private static readonly DateOnly Ayer     = new(2026, 8, 10);

    // Ayer 20:00 hora local = 11 de agosto 02:00 UTC.
    private static readonly DateTime AyerALas20 = new(2026, 8, 11, 2, 0, 0, DateTimeKind.Utc);

    private const string Indice = "ix_cash_cuts_id_local_offline";

    private static CreateCashCutRequestDto Corte(Guid? id = null, DateTime? captura = null, decimal declarado = 0m) => new()
    {
        EfectivoDeclarado = declarado,
        IdLocalOffline    = id,
        CapturadoEn       = captura
    };

    // ── AC-02-01 / AC-02-02 ───────────────────────────────────────

    [Fact]
    public async Task Primer_Envio_Guarda_Un_Corte_Con_Totales_Del_Servidor()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");
        var venta = ctx.AgregarPedido(Hoy, "ENTREGADO", atendidoPor: ana, fechaCreacion: Mediodia, total: 500m);
        ctx.AgregarPagoEfectivo(venta.Id, Mediodia, 500m);
        var x = Guid.NewGuid();

        // El celular declara 480; los totales no viajan: los calcula el servidor.
        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(x, declarado: 480m));

        Assert.False(dto.YaExistia);
        Assert.Equal(x, dto.IdLocalOffline);
        Assert.Equal(500m, dto.TotalVentas);
        Assert.Equal(500m, dto.EfectivoEsperado);
        Assert.Equal(-20m, dto.Diferencia);
        Assert.Single(ctx.Db.CashCuts.Where(c => c.IdLocalOffline == x));
    }

    [Fact]
    public async Task El_Reenvio_Devuelve_El_Mismo_Corte_Sin_Auditar_Otra_Vez()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");
        var x   = Guid.NewGuid();

        var primero = await ctx.CrearCorteService().CerrarAsync(ana, Corte(x));
        var reenvio = await ctx.CrearCorteService().CerrarAsync(ana, Corte(x));

        Assert.Equal(primero.Id, reenvio.Id);
        Assert.True(reenvio.YaExistia);
        Assert.Single(ctx.Db.CashCuts);
        Assert.Single(ctx.Db.AuditLogs.Where(a => a.Entidad == "CashCut" && a.Accion == "CERRAR"));
    }

    // ── AC-02-03 ──────────────────────────────────────────────────

    [Fact]
    public async Task La_Colision_Simultanea_Devuelve_El_Corte_Ya_Guardado()
    {
        var x        = Guid.NewGuid();
        var colision = new ColisionAlGuardarCorte(Error23505(Indice));
        using var ctx = new PedidosTestContext(Mediodia, colision);
        var ana     = ctx.AgregarEmpleado("Ana");
        var ganador = Guid.NewGuid();

        colision.OtraPeticion = () => GuardarCorteGanador(ctx, ganador, x, ana);

        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(x));

        Assert.True(colision.Disparada);
        Assert.Equal(ganador, dto.Id);
        Assert.True(dto.YaExistia);
        using var bd = ctx.NuevoContexto();
        Assert.Single(bd.CashCuts.Where(c => c.IdLocalOffline == x));
    }

    [Fact]
    public async Task Otro_Error_Al_Guardar_Se_Propaga()
    {
        var x        = Guid.NewGuid();
        var colision = new ColisionAlGuardarCorte(Error23505("ix_otra_restriccion"));
        using var ctx = new PedidosTestContext(Mediodia, colision);
        var ana = ctx.AgregarEmpleado("Ana");
        colision.OtraPeticion = () => GuardarCorteGanador(ctx, Guid.NewGuid(), x, ana);

        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.CrearCorteService().CerrarAsync(ana, Corte(x)));
    }

    private const string IndiceDelDia = "ix_cash_cuts_usuario_id_fecha_local";

    // Contra Postgres real la carrera reporta el índice del día (más antiguo), no el del idLocalOffline.
    [Fact]
    public async Task La_Colision_Del_Indice_Del_Dia_Con_El_Mismo_IdLocal_Devuelve_El_Corte_Ya_Guardado()
    {
        var x        = Guid.NewGuid();
        var colision = new ColisionAlGuardarCorte(Error23505(IndiceDelDia));
        using var ctx = new PedidosTestContext(Mediodia, colision);
        var ana     = ctx.AgregarEmpleado("Ana");
        var ganador = Guid.NewGuid();

        colision.OtraPeticion = () => GuardarCorteGanador(ctx, ganador, x, ana);

        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(x));

        Assert.True(colision.Disparada);
        Assert.Equal(ganador, dto.Id);
        Assert.True(dto.YaExistia);
        using var bd = ctx.NuevoContexto();
        Assert.Single(bd.CashCuts.Where(c => c.UsuarioId == ana));
    }

    [Fact]
    public async Task La_Colision_Del_Indice_Del_Dia_Con_Otro_IdLocal_Se_Rechaza_Como_Corte_Ya_Cerrado()
    {
        var x        = Guid.NewGuid();
        var colision = new ColisionAlGuardarCorte(Error23505(IndiceDelDia));
        using var ctx = new PedidosTestContext(Mediodia, colision);
        var ana = ctx.AgregarEmpleado("Ana");

        // La petición ganadora trae otro idLocalOffline pero cierra el mismo día.
        colision.OtraPeticion = () => GuardarCorteGanador(ctx, Guid.NewGuid(), Guid.NewGuid(), ana);

        var ex = await Assert.ThrowsAsync<AppException>(() => ctx.CrearCorteService().CerrarAsync(ana, Corte(x)));

        Assert.True(colision.Disparada);
        Assert.Equal("Ya cerraste tu corte de caja de hoy.", ex.Message);
        using var bd = ctx.NuevoContexto();
        Assert.Single(bd.CashCuts.Where(c => c.UsuarioId == ana));
    }

    [Fact]
    public async Task La_Colision_Del_Indice_Del_Dia_Con_IdLocal_Ajeno_No_Entrega_Datos_Del_Corte()
    {
        var x        = Guid.NewGuid();
        var colision = new ColisionAlGuardarCorte(Error23505(IndiceDelDia));
        using var ctx = new PedidosTestContext(Mediodia, colision);
        var ana  = ctx.AgregarEmpleado("Ana");
        var beto = ctx.AgregarEmpleado("Beto");

        colision.OtraPeticion = () => GuardarCorteGanador(ctx, Guid.NewGuid(), x, beto);

        var ex = await Assert.ThrowsAsync<AppException>(() => ctx.CrearCorteService().CerrarAsync(ana, Corte(x)));

        Assert.Equal("Este corte pertenece a otra persona.", ex.Message);
    }

    // ── AC-02-04 ──────────────────────────────────────────────────

    [Fact]
    public async Task El_Mismo_IdLocal_De_Otro_Empleado_Se_Rechaza_Sin_Datos_Del_Corte()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana  = ctx.AgregarEmpleado("Ana");
        var beto = ctx.AgregarEmpleado("Beto");
        var x    = Guid.NewGuid();

        await ctx.CrearCorteService().CerrarAsync(ana, Corte(x, declarado: 123.45m));

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(beto, Corte(x)));

        Assert.DoesNotContain("123", ex.Message);
        Assert.DoesNotContain(x.ToString(), ex.Message);
        Assert.Single(ctx.Db.CashCuts);
    }

    // ── AC-02-05 ──────────────────────────────────────────────────

    [Fact]
    public async Task Corte_Capturado_Ayer_Calcula_El_Dia_De_Ayer_Hasta_La_Captura_Y_No_Sella_Gastos_De_Hoy()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        // Ayer 19:00 local (antes de la captura de las 20:00): entra.
        var antes = ctx.AgregarPedido(Ayer, "ENTREGADO", atendidoPor: ana,
            fechaCreacion: AyerALas20.AddHours(-1), total: 300m);
        ctx.AgregarPagoEfectivo(antes.Id, AyerALas20.AddHours(-1), 300m);
        // Ayer 21:00 local (después de la captura): fuera por el tope.
        var despues = ctx.AgregarPedido(Ayer, "ENTREGADO", atendidoPor: ana,
            fechaCreacion: AyerALas20.AddHours(1), total: 999m);
        ctx.AgregarPagoEfectivo(despues.Id, AyerALas20.AddHours(1), 999m);
        // Hoy: no es de ese día.
        var deHoy = ctx.AgregarPedido(Hoy, "ENTREGADO", atendidoPor: ana, fechaCreacion: Mediodia, total: 777m);
        ctx.AgregarPagoEfectivo(deHoy.Id, Mediodia, 777m);
        var gastoHoy = ctx.AgregarGasto(ana, Mediodia, 50m);
        var gastoAyer = ctx.AgregarGasto(ana, AyerALas20.AddHours(-2), 20m);

        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), AyerALas20));

        Assert.Equal(Ayer, dto.FechaLocal);
        Assert.Equal(300m, dto.TotalVentas);
        Assert.Equal(300m, dto.TotalEfectivo);
        Assert.Equal(20m, dto.TotalGastos);
        Assert.Equal(AyerALas20, dto.FechaHoraCierre);
        Assert.Equal(AyerALas20, dto.PeriodoFinUtc);
        Assert.Equal(AyerALas20, dto.CapturadoEn);

        ctx.Db.Entry(gastoHoy).Reload();
        ctx.Db.Entry(gastoAyer).Reload();
        Assert.Null(gastoHoy.CashCutId);
        Assert.Equal(dto.Id, gastoAyer.CashCutId);
    }

    // ── AC-02-06 ──────────────────────────────────────────────────

    [Fact]
    public async Task Captura_De_Mas_De_48_Horas_Se_Rechaza()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), Mediodia.AddHours(-49))));

        Assert.Contains("48 horas", ex.Message);
        Assert.Empty(ctx.Db.CashCuts);
    }

    [Fact]
    public async Task Captura_En_El_Futuro_Se_Rechaza()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), Mediodia.AddMinutes(10))));

        Assert.Contains("futuro", ex.Message);
        Assert.Empty(ctx.Db.CashCuts);
    }

    // ── AC-02-07 ──────────────────────────────────────────────────

    [Fact]
    public async Task Corte_Ya_Cerrado_Hoy_Rechaza_Otro_Con_Distinto_IdLocal()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        await ctx.CrearCorteService().CerrarAsync(ana, Corte());   // "web": sin llave

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid())));

        Assert.Equal("Ya cerraste tu corte de caja de hoy.", ex.Message);
    }

    [Fact]
    public async Task Corte_Ya_Cerrado_De_Un_Dia_Anterior_Menciona_La_Fecha()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        await ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), AyerALas20));

        var ex = await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), AyerALas20.AddHours(1))));

        Assert.Contains("10/08/2026", ex.Message);
    }

    // ── AC-02-08: sin llave ni captura, igual que antes ───────────

    [Fact]
    public async Task Sin_IdLocal_Ni_Captura_Se_Comporta_Como_Siempre()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(declarado: 0m));

        Assert.Equal(Hoy, dto.FechaLocal);
        Assert.False(dto.YaExistia);
        Assert.Null(dto.IdLocalOffline);
        Assert.Null(dto.CapturadoEn);
        var guardado = ctx.Db.CashCuts.Single();
        Assert.Null(guardado.IdLocalOffline);
        Assert.Null(guardado.CapturadoEn);
    }

    [Fact]
    public async Task Guid_Empty_Se_Trata_Como_Ausente()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        await ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.Empty));

        Assert.Null(ctx.Db.CashCuts.Single().IdLocalOffline);
        await Assert.ThrowsAsync<AppException>(() =>
            ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.Empty)));
    }

    [Fact]
    public async Task Corte_Anulado_De_Ayer_Permite_El_Corte_Capturado()
    {
        using var ctx = new PedidosTestContext(Mediodia);
        var ana = ctx.AgregarEmpleado("Ana");

        var anterior = await ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), AyerALas20.AddHours(-1)));
        ctx.Db.CashCuts.Single(c => c.Id == anterior.Id).Estado = "ANULADO";
        ctx.Db.SaveChanges();

        var dto = await ctx.CrearCorteService().CerrarAsync(ana, Corte(Guid.NewGuid(), AyerALas20));

        Assert.Equal(Ayer, dto.FechaLocal);
    }

    // ── Andamiaje ─────────────────────────────────────────────────

    private static PostgresException Error23505(string restriccion) =>
        new("duplicate key value violates unique constraint", "ERROR", "ERROR",
            PostgresErrorCodes.UniqueViolation, constraintName: restriccion);

    /// <summary>Lo que guardó la petición que ganó la carrera, desde su propio contexto.</summary>
    private static async Task GuardarCorteGanador(PedidosTestContext ctx, Guid corteId, Guid idLocal, Guid usuarioId)
    {
        using var otra = ctx.NuevoContexto();
        otra.CashCuts.Add(new CashCut
        {
            Id               = corteId,
            UsuarioId        = usuarioId,
            IdLocalOffline   = idLocal,
            FechaLocal       = Hoy,
            FechaHoraCierre  = Mediodia,
            PeriodoInicioUtc = Mediodia.AddHours(-12),
            PeriodoFinUtc    = Mediodia,
            Estado           = "CERRADO"
        });
        await otra.SaveChangesAsync();
    }

    private sealed class ColisionAlGuardarCorte(PostgresException? innerException) : SaveChangesInterceptor
    {
        public Func<Task> OtraPeticion { get; set; } = () => Task.CompletedTask;
        public bool       Disparada    { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var guardaCorteOffline = eventData.Context!.ChangeTracker.Entries<CashCut>()
                .Any(e => e.State == EntityState.Added && e.Entity.IdLocalOffline.HasValue);

            if (Disparada || !guardaCorteOffline)
                return result;

            Disparada = true;
            await OtraPeticion();
            throw new DbUpdateException("Guardado fallido simulado.", innerException);
        }
    }
}
