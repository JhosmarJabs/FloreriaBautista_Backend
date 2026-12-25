using FloreriaBautista.Data;
using FloreriaBautista.Hubs;
using FloreriaBautista.Models.Entities;
using FloreriaBautista.Services.Notifications;
using FloreriaBautista.Services.Realtime;
using FloreriaBautista.Tests.TestHelpers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FloreriaBautista.Tests;

/// <summary>
/// cambio-cuenta-pestanas-avisos-ajenos (REV-009): destinatarios de PedidoNuevoAsync.
/// La notificación guardada PEDIDO_NUEVO es solo para ADMIN y el aviso en vivo de 60 s
/// (solo si el pedido nace de una solicitud aceptada) va únicamente a los grupos admin y responsable.
/// </summary>
public class RealtimeNotifierDestinatariosTests
{
    private sealed class Esc
    {
        public AppDbContext Db = null!;
        public HubRegistrador Hub = null!;
        public RealtimeNotifier Notifier = null!;
        public Guid SoloAdmin, SoloEmpleado, AdminYEmpleado, EmpleadoInactivo;
    }

    private static Esc Crear()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"rt-destinatarios-{Guid.NewGuid()}").Options);

        var rolAdmin = new Role { Id = Guid.NewGuid(), Nombre = "ADMIN" };
        var rolEmp = new Role { Id = Guid.NewGuid(), Nombre = "EMPLEADO" };
        db.Roles.AddRange(rolAdmin, rolEmp);

        Guid NuevoUsuario(string nombre, string estado, params Role[] roles)
        {
            var u = new User { Id = Guid.NewGuid(), Nombre = nombre, Apellido = "Prueba", Estado = estado };
            db.Users.Add(u);
            foreach (var r in roles) db.UserRoles.Add(new UserRole { UserId = u.Id, RoleId = r.Id });
            return u.Id;
        }

        var esc = new Esc
        {
            Db = db,
            SoloAdmin = NuevoUsuario("SoloAdmin", "ACTIVO", rolAdmin),
            SoloEmpleado = NuevoUsuario("SoloEmpleado", "ACTIVO", rolEmp),
            AdminYEmpleado = NuevoUsuario("AdminYEmpleado", "ACTIVO", rolAdmin, rolEmp),
            EmpleadoInactivo = NuevoUsuario("EmpleadoInactivo", "INACTIVO", rolEmp),
        };
        db.SaveChanges();

        esc.Hub = new HubRegistrador();
        esc.Notifier = new RealtimeNotifier(
            esc.Hub,
            new NotificationService(db, NullLogger<NotificationService>.Instance),
            NullLogger<RealtimeNotifier>.Instance,
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new NullWhatsAppNotifier());
        return esc;
    }

    private static PedidoNuevoNotificacion Pedido(bool desdeSolicitud, bool instantanea = false) => new()
    {
        OrderId = Guid.NewGuid(),
        NombreCliente = "Cliente Secreto",
        TipoPedido = "WEB",
        FechaEntrega = "2026-11-20",
        HoraEntrega = "10:00",
        Direccion = "Calle 1",
        Total = 345m,
        Notas = "nota",
        EsInstantanea = instantanea,
        DesdeSolicitudAceptada = desdeSolicitud,
    };

    private static List<Guid> Destinatarios(Esc e, Guid orderId) =>
        e.Db.Notifications.AsNoTracking()
            .Where(n => n.Tipo == "PEDIDO_NUEVO" && n.EntidadId == orderId)
            .Select(n => n.DestinatarioUsuarioId).ToList().Select(g => g!.Value).ToList();

    [Fact]
    public async Task PedidoNormal_PedidoNuevo_SoloAdmin_UnaFilaCadaUno_YSinAvisoEnVivo()
    {
        var e = Crear();
        var p = Pedido(desdeSolicitud: false);

        await e.Notifier.PedidoNuevoAsync(p);

        var dest = Destinatarios(e, p.OrderId);
        Assert.Equal(2, dest.Count);
        Assert.Single(dest, d => d == e.SoloAdmin);
        Assert.Single(dest, d => d == e.AdminYEmpleado);
        Assert.DoesNotContain(e.SoloEmpleado, dest);
        Assert.DoesNotContain(e.EmpleadoInactivo, dest);
        Assert.Empty(e.Hub.Envios);
    }

    [Fact]
    public async Task VentaDeMostrador_EmpleadoNoRecibeAviso_AdminSi()
    {
        var e = Crear();
        var p = Pedido(desdeSolicitud: false, instantanea: true);

        await e.Notifier.PedidoNuevoAsync(p);

        var dest = Destinatarios(e, p.OrderId);
        Assert.DoesNotContain(e.SoloEmpleado, dest);
        Assert.Contains(e.SoloAdmin, dest);
    }

    [Fact]
    public async Task DesdeSolicitudAceptada_AvisoEnVivo_SoloGruposAdminYResponsable()
    {
        var e = Crear();
        var p = Pedido(desdeSolicitud: true);

        await e.Notifier.PedidoNuevoAsync(p);

        var envio = Assert.Single(e.Hub.Envios);
        Assert.Equal("PedidoNuevo", envio.Metodo);
        Assert.Equal(new[] { "admin", "responsable" }, envio.Grupos.OrderBy(g => g).ToArray());
        Assert.DoesNotContain("todos-empleados", envio.Grupos);
        Assert.Same(p, envio.Argumentos[0]);

        // La notificación guardada sigue siendo solo para ADMIN.
        Assert.DoesNotContain(e.SoloEmpleado, Destinatarios(e, p.OrderId));
    }

    private sealed record Envio(string[] Grupos, string Metodo, object?[] Argumentos);

    private sealed class HubRegistrador : IHubContext<VentaInstantaneaHub>
    {
        public List<Envio> Envios { get; } = new();
        public IHubClients Clients => new Clientes(this);
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class Clientes(HubRegistrador padre) : IHubClients
        {
            public IClientProxy All => new Proxy(padre, []);
            public IClientProxy AllExcept(IReadOnlyList<string> e) => new Proxy(padre, []);
            public IClientProxy Client(string id) => new Proxy(padre, []);
            public IClientProxy Clients(IReadOnlyList<string> ids) => new Proxy(padre, []);
            public IClientProxy Group(string g) => new Proxy(padre, [g]);
            public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => new Proxy(padre, [g]);
            public IClientProxy Groups(IReadOnlyList<string> gs) => new Proxy(padre, gs.ToArray());
            public IClientProxy User(string u) => new Proxy(padre, []);
            public IClientProxy Users(IReadOnlyList<string> us) => new Proxy(padre, []);
        }

        private sealed class Proxy(HubRegistrador padre, string[] grupos) : IClientProxy
        {
            public Task SendCoreAsync(string m, object?[] a, CancellationToken ct = default)
            {
                padre.Envios.Add(new Envio(grupos, m, a));
                return Task.CompletedTask;
            }
        }
    }
}
