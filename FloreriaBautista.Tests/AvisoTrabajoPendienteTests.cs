using FloreriaBautista.Services.Scheduler;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>offline-first-01 (paso 2): la señal en memoria «hay trabajo pendiente».</summary>
public class AvisoTrabajoPendienteTests
{
    private static readonly TimeSpan Ya = TimeSpan.Zero;

    [Fact]
    public async Task Senal_Emitida_Antes_De_Esperar_No_Se_Pierde()
    {
        var aviso = new AvisoTrabajoPendiente();
        aviso.Avisar(TrabajoPendiente.WhatsApp);

        Assert.True(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    [Fact]
    public async Task Sin_Senal_La_Espera_Vence_Y_Devuelve_False()
    {
        var aviso = new AvisoTrabajoPendiente();

        Assert.False(await aviso.EsperarAsync(TrabajoPendiente.VentaInstantanea, TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }

    [Fact]
    public async Task Varias_Senales_Seguidas_Se_Juntan_En_Una()
    {
        var aviso = new AvisoTrabajoPendiente();
        aviso.Avisar(TrabajoPendiente.WhatsApp);
        aviso.Avisar(TrabajoPendiente.WhatsApp);
        aviso.Avisar(TrabajoPendiente.WhatsApp);

        Assert.True(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, Ya, CancellationToken.None));
        Assert.False(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, Ya, CancellationToken.None));
    }

    [Fact]
    public async Task Cada_Tipo_Tiene_Su_Propia_Senal()
    {
        var aviso = new AvisoTrabajoPendiente();
        aviso.Avisar(TrabajoPendiente.VentaInstantanea);

        Assert.False(await aviso.EsperarAsync(TrabajoPendiente.WhatsApp, Ya, CancellationToken.None));
        Assert.True(await aviso.EsperarAsync(TrabajoPendiente.VentaInstantanea, Ya, CancellationToken.None));
    }

    [Fact]
    public async Task Senal_Que_Llega_Durante_La_Espera_La_Despierta_De_Inmediato()
    {
        var aviso = new AvisoTrabajoPendiente();
        var espera = aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.False(espera.IsCompleted);

        aviso.Avisar(TrabajoPendiente.WhatsApp);

        Assert.True(await espera.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Cancelar_La_Espera_Lanza_OperationCanceled()
    {
        var aviso = new AvisoTrabajoPendiente();
        using var cts = new CancellationTokenSource();
        var espera = aviso.EsperarAsync(TrabajoPendiente.WhatsApp, TimeSpan.FromMinutes(10), cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => espera);
    }
}
