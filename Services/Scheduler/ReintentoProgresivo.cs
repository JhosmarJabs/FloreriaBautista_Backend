namespace FloreriaBautista.Services.Scheduler;

/// <summary>
/// Espera y registro de los servicios programados cuando una pasada falla (p. ej. la base
/// rechaza conexiones por cuota de Neon). Sin esto, un servicio que reintenta cada 10 s
/// escribía la traza completa en cada intento (~330 trazas por hora) y el log del
/// contenedor crecía sin límite.
///
/// - La espera crece con cada fallo seguido: base, ×3, ×9… hasta <c>tope</c>.
/// - Solo el primer fallo de una racha lleva la traza completa; los siguientes, una línea.
/// - Al volver a funcionar se registra una línea con cuántos fallos hubo y la espera vuelve a la base.
/// </summary>
public sealed class ReintentoProgresivo
{
    private readonly TimeSpan _base;
    private readonly TimeSpan _tope;

    public int FallosSeguidos { get; private set; }

    public ReintentoProgresivo(TimeSpan baseEspera, TimeSpan tope)
    {
        if (baseEspera <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(baseEspera));
        if (tope < baseEspera) throw new ArgumentOutOfRangeException(nameof(tope));
        _base = baseEspera;
        _tope = tope;
    }

    /// <summary>Espera antes del siguiente intento, según los fallos seguidos que ya hubo.</summary>
    public TimeSpan EsperaActual()
    {
        if (FallosSeguidos <= 1) return _base;
        var factor = Math.Pow(3, FallosSeguidos - 1);
        var ms     = _base.TotalMilliseconds * factor;
        return ms >= _tope.TotalMilliseconds ? _tope : TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>Anota un fallo y lo registra; devuelve la espera antes del siguiente intento.</summary>
    public TimeSpan RegistrarFallo(ILogger logger, Exception ex, string tarea)
    {
        FallosSeguidos++;
        var espera = EsperaActual();
        if (FallosSeguidos == 1)
            logger.LogError(ex, "Error al {Tarea}; se reintentará en {Segundos} s.", tarea, espera.TotalSeconds);
        else
            logger.LogWarning("Sigue fallando {Tarea} ({Fallos} fallos seguidos): {Tipo}: {Mensaje}. Próximo intento en {Segundos} s.",
                tarea, FallosSeguidos, ex.GetType().Name, PrimeraLinea(ex), espera.TotalSeconds);
        return espera;
    }

    /// <summary>Anota que la pasada funcionó; si venía de una racha de fallos, lo registra.</summary>
    public void RegistrarExito(ILogger logger, string tarea)
    {
        if (FallosSeguidos > 0)
            logger.LogInformation("{Tarea} volvió a funcionar tras {Fallos} fallos seguidos.", tarea, FallosSeguidos);
        FallosSeguidos = 0;
    }

    private static string PrimeraLinea(Exception ex)
    {
        var interna = ex;
        while (interna.InnerException is not null) interna = interna.InnerException;
        var texto = interna.Message ?? string.Empty;
        var corte = texto.IndexOfAny(['\r', '\n']);
        return corte >= 0 ? texto[..corte] : texto;
    }
}
