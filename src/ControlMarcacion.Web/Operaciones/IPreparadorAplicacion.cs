using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Seguridad;
using Microsoft.EntityFrameworkCore;

namespace ControlMarcacion.Web.Operaciones;

/// <summary>
/// Ejecuta la preparación con efectos de escritura que precede al servicio HTTP normal.
/// </summary>
internal interface IPreparadorAplicacion
{
    Task PrepararAsync(CancellationToken cancelacion);
}

internal sealed partial class PreparadorAplicacion(
    MarcacionDbContext contexto,
    IServiceProvider servicios,
    IConfiguration configuracion,
    ILogger<PreparadorAplicacion> registro) : IPreparadorAplicacion
{
    /// <summary>
    /// Clave de configuración que autoriza la aplicación automática de migraciones al
    /// arrancar. Ausente o <c>false</c> → el arranque no migra y ningún dato persistido
    /// cambia por el solo hecho de levantar la Web. Introducida en F2.1.1 tras detectar
    /// que un <c>dotnet run</c> accidental aplicaba migraciones a la base real.
    /// </summary>
    internal const string ClaveAutoMigracion = "Operaciones:AplicarMigracionesAlArranque";

    public async Task PrepararAsync(CancellationToken cancelacion)
    {
        if (configuracion.GetValue(ClaveAutoMigracion, defaultValue: false))
        {
            await contexto.Database.MigrateAsync(cancelacion).ConfigureAwait(false);
        }
        else
        {
            // Hay migraciones pendientes sin autorización: no se aplican, pero se registra
            // para que el operador lo vea. Si la base no tiene esquema aún (instalador
            // nuevo), es responsabilidad del operador correr la herramienta de migración
            // explícita o habilitar la bandera para una primera instalación.
            var pendientes = await contexto.Database.GetPendingMigrationsAsync(cancelacion)
                .ConfigureAwait(false);

            foreach (var migracion in pendientes)
            {
                MigracionPendienteSinAutorizacion(registro, migracion);
            }
        }

        var correo = configuracion["Seguridad:AdminCorreo"];
        var clave = configuracion["Seguridad:AdminClave"];

        // Compatibilidad operativa para despliegues automatizados: si ambas credenciales
        // externas existen se conserva el bootstrap anterior. En una instalación local
        // normal, la ausencia de ambas ya no es fatal: /estado anuncia SetupRequired y el
        // usuario completa /setup sin que el secreto pase por Inno Setup ni por archivos.
        if (!string.IsNullOrWhiteSpace(correo) || !string.IsNullOrWhiteSpace(clave))
        {
            await InicializadorSeguridad
                .InicializarAsync(servicios, configuracion)
                .ConfigureAwait(false);
        }
    }

    [LoggerMessage(
        EventId = 5000,
        Level = LogLevel.Warning,
        Message = "Migración pendiente sin autorización de auto-migración: {Migracion}. " +
                  "Habilite Operaciones:AplicarMigracionesAlArranque o aplíquela manualmente.")]
    private static partial void MigracionPendienteSinAutorizacion(ILogger registro, string migracion);
}
