using FloreriaBautista.Services.Scheduler;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FloreriaBautista.Tests;

public class ReintentoProgresivoTests
{
    private sealed class LoggerQueCuenta : ILogger
    {
        public List<(LogLevel Nivel, Exception? Ex, string Texto)> Entradas { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entradas.Add((logLevel, exception, formatter(state, exception)));
    }

    [Fact]
    public void La_espera_crece_por_tres_hasta_el_tope()
    {
        var r = new ReintentoProgresivo(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));
        var log = new LoggerQueCuenta();
        var esperas = Enumerable.Range(0, 6).Select(_ => r.RegistrarFallo(log, new Exception("x"), "probar")).ToList();

        Assert.Equal(new[] { 10d, 30d, 90d, 270d, 300d, 300d }, esperas.Select(e => e.TotalSeconds));
    }

    [Fact]
    public void Solo_el_primer_fallo_lleva_la_traza_completa()
    {
        var r = new ReintentoProgresivo(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));
        var log = new LoggerQueCuenta();
        var ex = new InvalidOperationException("fallo transitorio",
            new Exception("53000: Your account or project has exceeded the quota.\nsegunda linea"));

        for (var i = 0; i < 4; i++) r.RegistrarFallo(log, ex, "probar");

        Assert.Equal(LogLevel.Error, log.Entradas[0].Nivel);
        Assert.Same(ex, log.Entradas[0].Ex);
        Assert.All(log.Entradas.Skip(1), e =>
        {
            Assert.Equal(LogLevel.Warning, e.Nivel);
            Assert.Null(e.Ex);
            Assert.Contains("exceeded the quota", e.Texto);
            Assert.DoesNotContain("segunda linea", e.Texto);
        });
    }

    [Fact]
    public void Al_recuperarse_avisa_y_la_espera_vuelve_a_la_base()
    {
        var r = new ReintentoProgresivo(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));
        var log = new LoggerQueCuenta();
        r.RegistrarFallo(log, new Exception("x"), "probar");
        r.RegistrarFallo(log, new Exception("x"), "probar");

        r.RegistrarExito(log, "probar");

        Assert.Equal(0, r.FallosSeguidos);
        Assert.Contains(log.Entradas, e => e.Nivel == LogLevel.Information && e.Texto.Contains("2 fallos"));
        Assert.Equal(TimeSpan.FromSeconds(10), r.RegistrarFallo(log, new Exception("x"), "probar"));
    }

    [Fact]
    public void Exito_sin_fallos_previos_no_escribe_nada()
    {
        var r = new ReintentoProgresivo(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5));
        var log = new LoggerQueCuenta();
        r.RegistrarExito(log, "probar");
        Assert.Empty(log.Entradas);
    }
}
