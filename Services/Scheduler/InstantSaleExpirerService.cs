using FloreriaBautista.Services.Interfaces;

namespace FloreriaBautista.Services.Scheduler;

/// <summary>
/// Dispara la regla de expiracion (<see cref="InstantSaleExpirer"/>) cada 30
/// segundos, y una primera vez en cuanto arranca el backend. Replica exacta
/// del patron <see cref="OrderArchiverService"/>: scope-por-pasada, reintento
/// progresivo si falla, cancelacion limpia al detener.
/// </summary>
public class InstantSaleExpirerService : BackgroundService
{
    private static readonly TimeSpan IntervaloRevision  = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IntervaloReintento = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TopeReintento      = TimeSpan.FromMinutes(5);
    private const string Tarea = "revisar solicitudes de venta instantanea";

    private readonly ReintentoProgresivo _reintento = new(IntervaloReintento, TopeReintento);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InstantSaleExpirerService> _logger;

    public InstantSaleExpirerService(
        IServiceScopeFactory scopeFactory,
        ILogger<InstantSaleExpirerService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger       = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "InstantSaleExpirerService iniciado. Revision cada {Seg}s (la primera, ahora).",
            IntervaloRevision.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            var espera = await EjecutarPasadaAsync();

            try
            {
                await Task.Delay(espera, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("InstantSaleExpirerService detenido.");
    }

    /// <summary>Corre una pasada y devuelve cuánto esperar antes de la siguiente.</summary>
    private async Task<TimeSpan> EjecutarPasadaAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var expirer     = scope.ServiceProvider.GetRequiredService<IInstantSaleExpirer>();
            await expirer.RevisarPendientesAsync();
            _reintento.RegistrarExito(_logger, Tarea);
            return IntervaloRevision;
        }
        catch (Exception ex)
        {
            // Reintento progresivo (10 s, 30 s, 90 s… hasta 5 min) y traza completa solo
            // en el primer fallo de la racha: evita la avalancha de logs con la BD caída.
            return _reintento.RegistrarFallo(_logger, ex, Tarea);
        }
    }
}
