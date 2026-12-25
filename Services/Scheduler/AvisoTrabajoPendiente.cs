namespace FloreriaBautista.Services.Scheduler;

/// <summary>Tipos de trabajo que despiertan a una tarea en segundo plano que está en reposo.</summary>
public enum TrabajoPendiente
{
    VentaInstantanea,
    WhatsApp
}

/// <summary>
/// Señal en memoria «hay trabajo pendiente» (singleton, un solo proceso). Las tareas en segundo plano
/// esperan con <see cref="EsperarAsync"/> en vez de consultar la BD cada pocos segundos; quien crea el
/// trabajo llama a <see cref="Avisar"/>. Una señal emitida mientras nadie espera no se pierde: queda
/// marcada hasta la siguiente espera (varias señales seguidas se juntan en una).
/// </summary>
public class AvisoTrabajoPendiente
{
    private readonly SemaphoreSlim[] _senales =
        Enum.GetValues<TrabajoPendiente>().Select(_ => new SemaphoreSlim(0, 1)).ToArray();

    public void Avisar(TrabajoPendiente tipo)
    {
        var s = _senales[(int)tipo];
        try { s.Release(); }
        catch (SemaphoreFullException) { /* ya estaba marcada */ }
    }

    /// <summary>Espera la señal hasta <paramref name="maximo"/>. Devuelve true si llegó la señal, false si venció el tiempo.</summary>
    public Task<bool> EsperarAsync(TrabajoPendiente tipo, TimeSpan maximo, CancellationToken ct)
        => _senales[(int)tipo].WaitAsync(maximo, ct);
}
