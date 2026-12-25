using FloreriaBautista.Services.Interfaces;

namespace FloreriaBautista.Services.Scheduler;

/// <summary>
/// Dispara la regla de expiracion (<see cref="InstantSaleExpirer"/>) y una primera vez en cuanto arranca
/// el backend. Dos modos (offline-first-01, consumo del servidor):
/// <list type="bullet">
/// <item>Activo: con solicitudes vivas, una pasada cada 30 s (precision de escalamiento a 2 min y expiracion a 5 min).</item>
/// <item>Reposo: sin solicitudes vivas, no consulta la BD; espera hasta 15 min o la senal
/// <see cref="TrabajoPendiente.VentaInstantanea"/> que emite InstantSaleService al crear una solicitud.</item>
/// </list>
/// Scope-por-pasada, reintento rapido si falla, cancelacion limpia al detener.
/// </summary>
public class InstantSaleExpirerService : BackgroundService
{
    public static readonly TimeSpan IntervaloRevision  = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan IntervaloReintento = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaximoReposo       = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AvisoTrabajoPendiente _aviso;
    private readonly ILogger<InstantSaleExpirerService> _logger;

    public InstantSaleExpirerService(
        IServiceScopeFactory scopeFactory,
        AvisoTrabajoPendiente aviso,
        ILogger<InstantSaleExpirerService> logger)
    {
        _scopeFactory = scopeFactory;
        _aviso        = aviso;
        _logger       = logger;
    }

    /// <summary>Cuanto esperar tras una pasada (separado para poder probarlo sin reloj).</summary>
    public static TimeSpan EsperaTrasPasada(bool ok, bool quedanVivas)
        => !ok ? IntervaloReintento : quedanVivas ? IntervaloRevision : MaximoReposo;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "InstantSaleExpirerService iniciado. Activo cada {Seg}s con solicitudes vivas; en reposo sin ellas (la primera revision, ahora).",
            IntervaloRevision.TotalSeconds);

        var activo = true; // solo para registrar los cambios de modo
        while (!stoppingToken.IsCancellationRequested)
        {
            var (ok, quedanVivas) = await EjecutarPasadaAsync();

            if (ok && activo != quedanVivas)
            {
                activo = quedanVivas;
                _logger.LogInformation(activo
                    ? "Expirador: activo (hay solicitudes vivas)"
                    : "Expirador: reposo (sin solicitudes vivas)");
            }

            try
            {
                var espera = EsperaTrasPasada(ok, quedanVivas);
                if (espera == IntervaloRevision || espera == IntervaloReintento)
                    await Task.Delay(espera, stoppingToken);
                else
                    await _aviso.EsperarAsync(TrabajoPendiente.VentaInstantanea, espera, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("InstantSaleExpirerService detenido.");
    }

    private async Task<(bool Ok, bool QuedanVivas)> EjecutarPasadaAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var expirer     = scope.ServiceProvider.GetRequiredService<IInstantSaleExpirer>();
            var resultado   = await expirer.RevisarPendientesAsync();
            return (true, resultado.QuedanVivas);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error al revisar solicitudes de venta instantanea; se reintentara en {Seg}s.",
                IntervaloReintento.TotalSeconds);
            return (false, true);
        }
    }
}
