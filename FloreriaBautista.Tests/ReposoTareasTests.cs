using System.Reflection;
using FloreriaBautista.Controllers.Admin;
using FloreriaBautista.Data;
using FloreriaBautista.Hubs;
using FloreriaBautista.Models.DTOs.InstantSales;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services.Audit;
using FloreriaBautista.Services.Interfaces;
using FloreriaBautista.Services.Notifications;
using FloreriaBautista.Services.Scheduler;
using FloreriaBautista.Services.WhatsApp;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// offline-first-01 (pasos 3 a 6): el expirador de venta instantánea y el despachador de WhatsApp reposan sin
/// trabajo y despiertan con la señal; el monitor de WhatsApp no escribe en la BD con el estado estable.
/// Todo en memoria (EF InMemory, Evolution y SignalR simulados). Usa la colección «WhatsAppEnv» porque
/// <see cref="WhatsAppConfig"/> lee variables de entorno al construirse.
/// </summary>
[Collection("WhatsAppEnv")]
public class ReposoTareasTests
{
    private static readonly Guid ClienteId = Guid.NewGuid();
    private static readonly DateTime Ahora = new(2026, 11, 25, 15, 0, 0, DateTimeKind.Utc);

    // ── Infraestructura de prueba ─────────────────────────────────

    private static AppDbContext NuevaBd(string? nombre = null) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(nombre ?? $"reposo-{Guid.NewGuid()}").Options);

    private sealed class RegistroLogs<T> : ILogger<T>
    {
        public readonly List<string> Mensajes = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (Mensajes) Mensajes.Add(formatter(state, exception));
        }
        public int Contar(string texto) { lock (Mensajes) return Mensajes.Count(m => m.Contains(texto)); }
    }

    private static async Task Hasta(Func<bool> condicion, int maxMs = 5000)
    {
        var fin = DateTime.UtcNow.AddMilliseconds(maxMs);
        while (!condicion() && DateTime.UtcNow < fin) await Task.Delay(20);
        Assert.True(condicion(), "No se cumplió la condición a tiempo.");
    }

    // ── Expirador: ¿quedan solicitudes vivas? ─────────────────────

    private static SolicitudVentaInstantanea Solicitud(string estado, DateTime? reservaExpiraEn = null, Guid? orderId = null) => new()
    {
        Id = Guid.NewGuid(), CustomerId = ClienteId, ProductId = Guid.NewGuid(), Cantidad = 1,
        Estado = estado, CreadaEn = Ahora, ReservaExpiraEn = reservaExpiraEn, OrderId = orderId
    };

    [Fact]
    public async Task Sin_Solicitudes_No_Quedan_Vivas()
    {
        using var db = NuevaBd();
        Assert.False(await InstantSaleExpirer.ExistenSolicitudesVivasAsync(db, Ahora));
    }

    [Fact]
    public async Task Solicitud_Pendiente_Esta_Viva()
    {
        using var db = NuevaBd();
        db.SolicitudesVentaInstantanea.Add(Solicitud("PENDIENTE"));
        db.SaveChanges();
        Assert.True(await InstantSaleExpirer.ExistenSolicitudesVivasAsync(db, Ahora));
    }

    [Fact]
    public async Task Aceptada_Con_Reserva_Vigente_Y_Sin_Pedido_Esta_Viva()
    {
        using var db = NuevaBd();
        db.SolicitudesVentaInstantanea.Add(Solicitud("ACEPTADA", reservaExpiraEn: Ahora.AddMinutes(5)));
        db.SaveChanges();
        Assert.True(await InstantSaleExpirer.ExistenSolicitudesVivasAsync(db, Ahora));
    }

    [Fact]
    public async Task Aceptada_Vencida_Con_Pedido_O_Sin_Reserva_No_Esta_Viva()
    {
        using var db = NuevaBd();
        db.SolicitudesVentaInstantanea.AddRange(
            Solicitud("ACEPTADA", reservaExpiraEn: Ahora.AddMinutes(-1)),                          // reserva vencida
            Solicitud("ACEPTADA", reservaExpiraEn: Ahora.AddMinutes(5), orderId: Guid.NewGuid()),  // ya es pedido
            Solicitud("ACEPTADA"),                                                                  // sin reserva: la regla 3 no la toca
            Solicitud("EXPIRADA"), Solicitud("RECHAZADA"));
        db.SaveChanges();
        Assert.False(await InstantSaleExpirer.ExistenSolicitudesVivasAsync(db, Ahora));
    }

    [Fact]
    public void Espera_Tras_Pasada_Es_30s_Con_Vivas_Reposo_De_15_Min_Sin_Ellas_Y_10s_Tras_Error()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), InstantSaleExpirerService.EsperaTrasPasada(ok: true, quedanVivas: true));
        Assert.Equal(TimeSpan.FromMinutes(15), InstantSaleExpirerService.EsperaTrasPasada(ok: true, quedanVivas: false));
        Assert.Equal(TimeSpan.FromSeconds(10), InstantSaleExpirerService.EsperaTrasPasada(ok: false, quedanVivas: false));
        Assert.Equal(TimeSpan.FromSeconds(10), InstantSaleExpirerService.EsperaTrasPasada(ok: false, quedanVivas: true));
    }

    // ── Expirador: servicio en reposo y despertar con la señal ────

    private sealed class ExpiradorFalso : IInstantSaleExpirer
    {
        public int Pasadas;
        public bool QuedanVivas;
        public Task<ExpiracionResultDto> RevisarPendientesAsync(Guid? usuarioId = null)
        {
            Interlocked.Increment(ref Pasadas);
            return Task.FromResult(new ExpiracionResultDto { QuedanVivas = QuedanVivas });
        }
    }

    [Fact]
    public async Task Servicio_Del_Expirador_Reposa_Sin_Vivas_Y_Despierta_Con_La_Senal()
    {
        var falso = new ExpiradorFalso { QuedanVivas = false };
        var aviso = new AvisoTrabajoPendiente();
        var logs = new RegistroLogs<InstantSaleExpirerService>();
        var servicios = new ServiceCollection().AddSingleton<IInstantSaleExpirer>(falso).BuildServiceProvider();
        var svc = new InstantSaleExpirerService(servicios.GetRequiredService<IServiceScopeFactory>(), aviso, logs);

        await svc.StartAsync(CancellationToken.None);
        try
        {
            await Hasta(() => Volatile.Read(ref falso.Pasadas) == 1);
            await Task.Delay(500);
            Assert.Equal(1, Volatile.Read(ref falso.Pasadas));          // reposo: no vuelve a revisar solo
            Assert.Equal(1, logs.Contar("Expirador: reposo"));           // el cambio de modo se registra una vez

            aviso.Avisar(TrabajoPendiente.VentaInstantanea);             // llega una solicitud nueva
            await Hasta(() => Volatile.Read(ref falso.Pasadas) == 2);    // despierta de inmediato (≤ 30 s exigidos)
            Assert.Equal(1, logs.Contar("Expirador: reposo"));           // sigue sin vivas: no repite el registro
        }
        finally { await svc.StopAsync(CancellationToken.None); }
    }

    // ── Despachador de WhatsApp ───────────────────────────────────

    private sealed class EvolucionFalsa : IEvolutionClient
    {
        public readonly List<string> Enviados = new();
        public int Total { get { lock (Enviados) return Enviados.Count; } }
        public Task<EvolutionResultado<bool>> EnviarTextoAsync(string numero, string texto, CancellationToken ct = default)
        { lock (Enviados) Enviados.Add(texto); return Task.FromResult(EvolutionResultado<bool>.Ok(true)); }
        public Task<EvolutionResultado<bool>> CrearInstanciaSiNoExisteAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<string>> ObtenerEstadoAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<EvolutionInstancia>> ObtenerInstanciaAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<EvolutionQr>> ConectarAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<bool>> DesconectarAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<bool>> ReiniciarInstanciaAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<bool>> ConfigurarWebhookAsync(string url, string token, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EvolutionResultado<bool>> VerificarNumeroAsync(string numero, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static WhatsAppConfig ConfigConEvolution()
    {
        var url = Environment.GetEnvironmentVariable("EVOLUTION_API_URL");
        var key = Environment.GetEnvironmentVariable("EVOLUTION_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("EVOLUTION_API_URL", "http://127.0.0.1:9");
            Environment.SetEnvironmentVariable("EVOLUTION_API_KEY", "clave-de-prueba-no-real");
            return new WhatsAppConfig();
        }
        finally
        {
            Environment.SetEnvironmentVariable("EVOLUTION_API_URL", url);
            Environment.SetEnvironmentVariable("EVOLUTION_API_KEY", key);
        }
    }

    private static WhatsAppDispatcherService CrearDespachador(IServiceProvider servicios, WhatsAppEstadoActual estado,
        AvisoTrabajoPendiente aviso, ILogger<WhatsAppDispatcherService> logs)
    {
        var svc = new WhatsAppDispatcherService(servicios.GetRequiredService<IServiceScopeFactory>(),
            ConfigConEvolution(), estado, aviso, logs);
        // La limpieza diaria usa ExecuteDelete, que EF InMemory no soporta: se marca como ya hecha hoy.
        typeof(WhatsAppDispatcherService).GetField("_ultimaLimpieza", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(svc, DateTime.UtcNow);
        return svc;
    }

    private static Guid EncolarMensaje(AppDbContext db, string texto)
    {
        var dest = new WhatsAppRecipient { Nombre = "Admin", Telefono = "520000000000" };
        db.WhatsAppRecipients.Add(dest);
        var m = new WhatsAppMessage { RecipientId = dest.Id, TipoEvento = "PRUEBA", Texto = texto, Estado = "PENDIENTE" };
        db.WhatsAppMessages.Add(m);
        db.SaveChanges();
        return m.Id;
    }

    [Fact]
    public async Task Despachador_Reposa_Con_Cola_Vacia_Y_Envia_En_Segundos_Al_Recibir_La_Senal()
    {
        var nombreBd = $"despachador-{Guid.NewGuid()}";
        var evo = new EvolucionFalsa();
        var servicios = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(nombreBd))
            .AddSingleton<IEvolutionClient>(evo)
            .BuildServiceProvider();
        var aviso = new AvisoTrabajoPendiente();
        var estado = new WhatsAppEstadoActual { Estado = WhatsAppConstantes.Conectado };
        var logs = new RegistroLogs<WhatsAppDispatcherService>();
        var svc = CrearDespachador(servicios, estado, aviso, logs);

        await svc.StartAsync(CancellationToken.None);
        try
        {
            await Hasta(() => logs.Contar("Despachador WhatsApp: reposo") == 1);               // cola vacía: pasa a reposo

            // Un mensaje entra a la cola SIN señal: el servicio sigue dormido (no consulta la tabla).
            Guid msgId;
            using (var ambito = servicios.CreateScope())
                msgId = EncolarMensaje(ambito.ServiceProvider.GetRequiredService<AppDbContext>(), "hola");
            await Task.Delay(600);
            Assert.Equal(0, evo.Total);

            // Con la señal (la que emite EncolarAsync) sale de inmediato (AC-01-07: ≤ 15 s).
            aviso.Avisar(TrabajoPendiente.WhatsApp);
            await Hasta(() => evo.Total == 1);
            await Hasta(() =>
            {
                using var ambito = servicios.CreateScope();
                var db2 = ambito.ServiceProvider.GetRequiredService<AppDbContext>();
                return db2.WhatsAppMessages.AsNoTracking().Single(x => x.Id == msgId).Estado == "ENVIADO";
            });
        }
        finally { await svc.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Despachador_Sin_Conexion_Reposa_Y_La_Senal_Del_Monitor_Lo_Despierta()
    {
        var evo = new EvolucionFalsa();
        var nombreBd = $"despachador-{Guid.NewGuid()}";
        var servicios = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(nombreBd))
            .AddSingleton<IEvolutionClient>(evo)
            .BuildServiceProvider();
        var aviso = new AvisoTrabajoPendiente();
        var estado = new WhatsAppEstadoActual { Estado = WhatsAppConstantes.Desconectado };
        var logs = new RegistroLogs<WhatsAppDispatcherService>();
        var svc = CrearDespachador(servicios, estado, aviso, logs);

        using (var ambito = servicios.CreateScope())
            EncolarMensaje(ambito.ServiceProvider.GetRequiredService<AppDbContext>(), "acumulado");

        await svc.StartAsync(CancellationToken.None);
        try
        {
            await Hasta(() => logs.Contar("Despachador WhatsApp: reposo") == 1);
            Assert.Equal(0, evo.Total);                                  // desconectado: nada sale

            estado.Estado = WhatsAppConstantes.Conectado;                // el monitor lo detecta...
            aviso.Avisar(TrabajoPendiente.WhatsApp);                     // ...y avisa (AC-01-11)
            await Hasta(() => evo.Total == 1);
        }
        finally { await svc.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Encolar_Un_Aviso_Emite_La_Senal_Del_Despachador()
    {
        var nombreBd = $"notifier-{Guid.NewGuid()}";
        var servicios = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(nombreBd))
            .BuildServiceProvider();
        using (var ambito = servicios.CreateScope())
        {
            var db = ambito.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WhatsAppSettings.Add(new WhatsAppSettings { Id = 1, Habilitado = true, EstadoConexion = WhatsAppConstantes.Conectado });
            db.WhatsAppRecipients.Add(new WhatsAppRecipient { Nombre = "Admin", Telefono = "520000000000", Activo = true });
            db.SaveChanges();
        }
        var aviso = new AvisoTrabajoPendiente();
        var notifier = new WhatsAppNotifier(servicios.GetRequiredService<IServiceScopeFactory>(),
            ConfigConEvolution(), aviso, NullLogger<WhatsAppNotifier>.Instance);

        var n = await notifier.EncolarAsync(WhatsAppConstantes.EventoPrueba, "texto");

        Assert.Equal(1, n);
        Assert.True(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task Encolar_Sin_Destinatarios_No_Emite_Senal()
    {
        var nombreBd = $"notifier-{Guid.NewGuid()}";
        var servicios = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(nombreBd))
            .BuildServiceProvider();
        using (var ambito = servicios.CreateScope())
        {
            var db = ambito.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WhatsAppSettings.Add(new WhatsAppSettings { Id = 1, Habilitado = true });
            db.SaveChanges();
        }
        var aviso = new AvisoTrabajoPendiente();
        var notifier = new WhatsAppNotifier(servicios.GetRequiredService<IServiceScopeFactory>(),
            ConfigConEvolution(), aviso, NullLogger<WhatsAppNotifier>.Instance);

        Assert.Equal(0, await notifier.EncolarAsync(WhatsAppConstantes.EventoPrueba, "texto"));
        Assert.False(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.Zero, CancellationToken.None));
    }

    // ── Monitor de WhatsApp: sin escrituras repetidas ─────────────

    private sealed class HubMudo : IHubContext<VentaInstantaneaHub>
    {
        public IHubClients Clients => new Clientes();
        public IGroupManager Groups => throw new NotSupportedException();
        private sealed class Clientes : IHubClients
        {
            public IClientProxy All => new Proxy();
            public IClientProxy AllExcept(IReadOnlyList<string> e) => new Proxy();
            public IClientProxy Client(string id) => new Proxy();
            public IClientProxy Clients(IReadOnlyList<string> ids) => new Proxy();
            public IClientProxy Group(string g) => new Proxy();
            public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new Proxy();
            public IClientProxy Groups(IReadOnlyList<string> gs) => new Proxy();
            public IClientProxy User(string u) => new Proxy();
            public IClientProxy Users(IReadOnlyList<string> us) => new Proxy();
        }
        private sealed class Proxy : IClientProxy
        {
            public Task SendCoreAsync(string m, object?[] a, CancellationToken ct = default) => Task.CompletedTask;
        }
    }

    private sealed class EscMonitor
    {
        public AppDbContext Db = null!;
        public WhatsAppEstadoActual Estado = null!;
        public AvisoTrabajoPendiente Aviso = null!;
        public WhatsAppConnectionMonitor Monitor = null!;
        public WhatsAppSettings Settings => Db.WhatsAppSettings.AsNoTracking().Single();
        public Task Llamar(string estado, string? numero = "520000000000") => Monitor.RegistrarEstadoAsync(estado, "monitor", numero);
    }

    private static EscMonitor CrearMonitor(string estadoGuardado = WhatsAppConstantes.Conectado)
    {
        var db = NuevaBd();
        db.WhatsAppSettings.Add(new WhatsAppSettings
        {
            Id = 1, EstadoConexion = estadoGuardado, Habilitado = true, NumeroVinculado = "520000000000"
        });
        db.SaveChanges();
        var estado = new WhatsAppEstadoActual { ArrancoEn = DateTime.UtcNow.AddHours(-1) };
        var aviso = new AvisoTrabajoPendiente();
        var monitor = new WhatsAppConnectionMonitor(db,
            new NotificationService(db, NullLogger<NotificationService>.Instance),
            new HubMudo(), estado, NullLogger<WhatsAppConnectionMonitor>.Instance, aviso);
        return new EscMonitor { Db = db, Estado = estado, Aviso = aviso, Monitor = monitor };
    }

    [Fact]
    public async Task Monitor_Conectado_Estable_No_Escribe_En_La_Bd_Antes_De_15_Min()
    {
        var m = CrearMonitor();
        await m.Llamar(WhatsAppConstantes.Conectado);                    // primera vuelta: persiste
        var primera = m.Settings.UltimaVerificacionEn;
        Assert.NotNull(primera);
        Assert.NotNull(m.Estado.UltimaPersistenciaEn);

        m.Estado.UltimaPersistenciaEn = DateTime.UtcNow.AddMinutes(-14); // simula 14 min desde la última escritura
        await Task.Delay(30);
        await m.Llamar(WhatsAppConstantes.Conectado);

        Assert.Equal(primera, m.Settings.UltimaVerificacionEn);          // la BD no cambió (AC-01-08)
        Assert.True(m.Estado.UltimaVerificacionEn > primera);            // la verificación quedó en memoria
    }

    [Fact]
    public async Task Monitor_Conectado_Estable_Escribe_Una_Vez_A_Los_15_Min()
    {
        var m = CrearMonitor();
        await m.Llamar(WhatsAppConstantes.Conectado);
        var primera = m.Settings.UltimaVerificacionEn;

        m.Estado.UltimaPersistenciaEn = DateTime.UtcNow.AddMinutes(-15).AddSeconds(-1);
        await Task.Delay(30);
        await m.Llamar(WhatsAppConstantes.Conectado);

        Assert.True(m.Settings.UltimaVerificacionEn > primera);          // escribió
        Assert.True(DateTime.UtcNow - m.Estado.UltimaPersistenciaEn!.Value < TimeSpan.FromMinutes(1)); // y reinició el conteo
    }

    [Fact]
    public async Task Monitor_Primera_Vuelta_Tras_Arrancar_Siempre_Persiste()
    {
        var m = CrearMonitor();
        m.Estado.Estado = WhatsAppConstantes.Conectado;                  // lo dejó el despachador al leer la BD
        Assert.Null(m.Estado.UltimaPersistenciaEn);

        await m.Llamar(WhatsAppConstantes.Conectado);

        Assert.NotNull(m.Settings.UltimaVerificacionEn);
    }

    [Fact]
    public async Task Monitor_Desconexion_Escribe_En_La_Bd_En_La_Primera_Vuelta_Y_Conserva_Las_Reglas_De_Gracia()
    {
        var m = CrearMonitor();
        await m.Llamar(WhatsAppConstantes.Conectado);
        m.Estado.UltimaPersistenciaEn = DateTime.UtcNow.AddMinutes(-1);  // reciente: sin el cambio se omitiría

        await m.Llamar(WhatsAppConstantes.Desconectado, numero: null);   // Evolution reporta `close` (AC-01-09)

        var s = m.Settings;
        Assert.Equal(WhatsAppConstantes.Desconectado, s.EstadoConexion);
        Assert.NotNull(s.DesconectadoDesde);                             // la caída queda registrada
        Assert.False(s.AvisoDesconexionEnviado);                         // el aviso espera los 3 min de gracia
        Assert.Equal(WhatsAppConstantes.Desconectado, m.Estado.Estado);

        // Pasada la gracia, el aviso al admin sale como antes.
        var rastreada = m.Db.WhatsAppSettings.Single();
        rastreada.DesconectadoDesde = DateTime.UtcNow.AddMinutes(-4);
        m.Db.SaveChanges();
        await m.Llamar(WhatsAppConstantes.Desconectado, numero: null);
        Assert.True(m.Settings.AvisoDesconexionEnviado);
    }

    [Fact]
    public async Task Monitor_Cambio_De_Numero_Vinculado_Escribe_En_La_Bd()
    {
        var m = CrearMonitor();
        await m.Llamar(WhatsAppConstantes.Conectado, "520000000000");
        m.Estado.UltimaPersistenciaEn = DateTime.UtcNow.AddMinutes(-1);

        await m.Llamar(WhatsAppConstantes.Conectado, "529999999999");

        Assert.Equal("529999999999", m.Settings.NumeroVinculado);
    }

    [Fact]
    public async Task Monitor_Al_Pasar_A_Conectado_Avisa_Al_Despachador_Y_No_Repite_Si_Sigue_Conectado()
    {
        var m = CrearMonitor(WhatsAppConstantes.Desconectado);

        await m.Llamar(WhatsAppConstantes.Conectado);                    // DESCONECTADO → CONECTADO (AC-01-11)
        Assert.True(await m.Aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.Zero, CancellationToken.None));

        await m.Llamar(WhatsAppConstantes.Conectado);                    // estable: sin señal
        Assert.False(await m.Aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.Zero, CancellationToken.None));
    }

    private sealed class FabricaHttpFalsa : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Panel_De_WhatsApp_Muestra_La_Ultima_Verificacion_De_Memoria_Si_Es_Mas_Reciente_Que_La_De_La_Bd()
    {
        var m = CrearMonitor();
        var vieja = DateTime.UtcNow.AddMinutes(-10);
        var rastreada = m.Db.WhatsAppSettings.Single();
        rastreada.UltimaVerificacionEn = vieja;
        m.Db.SaveChanges();
        var reciente = DateTime.UtcNow.AddSeconds(-20);
        m.Estado.UltimaVerificacionEn = reciente;                        // el monitor verificó sin escribir en la BD

        var versiones = new WhatsAppVersionProvider(new FabricaHttpFalsa(),
            new MemoryCache(new MemoryCacheOptions()), NullLogger<WhatsAppVersionProvider>.Instance);
        var controlador = new AdminWhatsAppController(m.Db, new EvolucionFalsa(), new NullWhatsAppNotifier(), m.Monitor,
            versiones, ConfigConEvolution(), m.Estado, new AuditService(m.Db, NullLogger<AuditService>.Instance));

        var ok = Assert.IsType<OkObjectResult>(await controlador.Estado());
        var dto = Assert.IsType<FloreriaBautista.Models.DTOs.Common.ApiResponseDto<FloreriaBautista.Models.DTOs.WhatsApp.WhatsAppEstadoDto>>(ok.Value);
        Assert.Equal(reciente, dto.Data!.UltimaVerificacionEn);          // AC-01-10: menos de 2 min de antigüedad
    }
}
