# Consumo del servidor: qué lo despierta y cómo medirlo

Tarea `offline-first-01-diagnostico-consumo`. Describe qué mantiene despiertos al backend (Render) y a la base de
datos (Neon), qué se cambió para que descansen y qué debe mirar el responsable en los paneles. No contiene secretos.

## 1. Qué despierta al servidor

| Origen | Frecuencia | Despierta a | Cambio de esta tarea |
|---|---|---|---|
| Workflow `keep-alive.yml` (GitHub Actions) | cada 5 min | Backend de producción | Solo de **6:03 a 22:58** (hora de Ciudad de México, UTC-6). Fuera de esa ventana Render duerme el servicio. Se quitó el ping a la instancia de revisión (`floreria-review`) |
| Una persona usa la app, el panel o el sitio | cuando ocurre | Backend (y Neon al consultar) | Sin cambio. De noche la primera petición espera ~1 min el arranque |
| Panel web abierto (SignalR) | conexión viva | Backend | Sin cambio (decisión del 2026-10-14) |
| Testers de Google Play | cuando prueban | Backend de producción **y** `floreria-review` | Sin cambio; lo evalúa la tarea 05 |
| Monitor de WhatsApp | cada 60 s | Evolution (otro workspace) | Sin cambio de frecuencia (mantiene viva la sesión); **ya no abre la base** salvo cambio de estado o cada 15 min |

## 2. Tareas internas del backend (solo corren mientras la instancia está despierta)

| Servicio | Antes | Ahora |
|---|---|---|
| `InstantSaleExpirerService` | consulta la base cada 30 s (3 a 5 consultas por vuelta), siempre | **Activo** (cada 30 s) solo con solicitudes `PENDIENTE` o `ACEPTADA` con reserva vigente. **Reposo** sin ellas: una vuelta cada 15 min o al instante cuando se crea una solicitud (señal) |
| `WhatsAppDispatcherService` | consulta la cola cada 10 s con WhatsApp conectado | **Activo** (cada 10 s) mientras encuentra mensajes. **Reposo** con la cola vacía o WhatsApp sin conexión: una vuelta cada 10 min o al instante cuando se encola un aviso o WhatsApp pasa a CONECTADO (señal) |
| `WhatsAppMonitorService` | lee y escribe `whatsapp_settings` cada 60 s | Con WhatsApp CONECTADO y estable, no abre la base: guarda la verificación en memoria y escribe una vez cada 15 min. Cambio de estado, número distinto, desconexión o gracia de arranque escriben en la primera vuelta, igual que antes |
| `BackupSchedulerService` | verifica la hora cada minuto en memoria | Sin cambio. Respaldo 00:00 UTC (18:00 CDMX) y mantenimiento 01:00 UTC (19:00 CDMX): caen dentro de la ventana del keep-alive |
| `OrderArchiverService` | 1 h | Sin cambio |
| `AuthTokenCleanupService` | 6 h | Sin cambio |
| `PredictiveModelsSchedulerService` | 24 h | Sin cambio |

La señal «hay trabajo pendiente» (`AvisoTrabajoPendiente`) es en memoria de un solo proceso (Render corre una
instancia). Un reinicio no pierde trabajo: cada servicio hace una vuelta completa al arrancar.

El panel de WhatsApp muestra la «última verificación» del monitor tomada de memoria cuando es más reciente que la
guardada en la base.

## 3. Registro para medir

Los servicios escriben una línea `Information` **solo al cambiar de modo**:

- `Expirador: reposo (sin solicitudes vivas)` / `Expirador: activo (hay solicitudes vivas)`
- `Despachador WhatsApp: reposo (cola vacía o WhatsApp sin conexión)` / `Despachador WhatsApp: activo (hay mensajes por enviar)`

El monitor registra a nivel `Debug` las vueltas que no tocaron la base (`WhatsApp: estado ... sin cambios`).

## 4. Qué debe verificar el responsable (el sistema no tiene acceso a estos paneles)

Antes de publicar y una semana después, anotar:

1. **Render, por workspace:** horas de instancia gastadas en el mes de `floreriabautista-backend` y de `floreria-review`, y
   en qué workspace está cada uno. Si están en el mismo, suman la bolsa gratuita (~750 h por workspace).
2. **Neon (rama de producción y rama `play-review`):** horas de cómputo del mes, cuántas veces se suspendió el cómputo y el
   tiempo de suspensión por inactividad configurado.
3. **Render → Cron Jobs:** si existe un Cron Job `whatsapp-cron`. Si existe, despierta al backend cada 5 min, también de noche.
4. **GitHub → Actions → «Keep Backend Awake»:** que el último cambio llegó a `master` (los workflows programados solo corren
   desde la rama por defecto) y que las ejecuciones ocurren solo entre 6:03 y 22:58 hora de Ciudad de México.
5. **Hora del respaldo y del mantenimiento:** si se cambió en `SchedulerSettings` (base de datos) o en `BACKUP_HORA` /
   `MANT_HORA`, deben quedar entre las 12:00 y las 04:59 UTC. Fuera de esa ventana el servidor duerme a esa hora y el
   respaldo no corre.
6. El secreto `REVIEW_PING_URL` de GitHub ya no se usa; puede borrarse (no es obligatorio).

## 5. Hipótesis pendientes de medir (sin cambio de código)

- El pool de Npgsql mantiene conexiones ociosas hasta 300 s. Verificar en la documentación de Neon si una conexión ociosa
  impide la suspensión del cómputo. Si es así, se planifica aparte bajar `Connection Idle Lifetime`.
