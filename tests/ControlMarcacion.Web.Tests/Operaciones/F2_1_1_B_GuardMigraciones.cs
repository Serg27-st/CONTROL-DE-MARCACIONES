using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Web.Operaciones;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Operaciones;

/// <summary>
/// F2.1.1-B — Guard de migraciones automáticas al arrancar.
/// </summary>
/// <remarks>
/// La BD real no debe modificarse por el solo hecho de arrancar la Web. El guard requiere
/// <c>Operaciones:AplicarMigracionesAlArranque=true</c> explícito; sin él el preparador
/// lista las pendientes en el log pero no las aplica.
/// </remarks>
public sealed class F2_1_1_B_GuardMigraciones
{
    [Fact]
    public async Task Sin_autorizacion_no_aplica_migraciones_pero_las_pendientes_quedan_pendientes()
    {
        await using var conexion = new SqliteConnection("DataSource=:memory:");
        await conexion.OpenAsync();

        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        await using var contexto = CrearContexto(conexion);
        var preparador = CrearPreparador(contexto, configuracion);

        await preparador.PrepararAsync(CancellationToken.None);

        (await contexto.Database.GetPendingMigrationsAsync())
            .ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Con_autorizacion_explicita_aplica_migraciones_a_base_temporal()
    {
        await using var conexion = new SqliteConnection("DataSource=:memory:");
        await conexion.OpenAsync();

        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Operaciones:AplicarMigracionesAlArranque"] = "true"
            })
            .Build();

        await using var contexto = CrearContexto(conexion);
        var preparador = CrearPreparador(contexto, configuracion);

        await preparador.PrepararAsync(CancellationToken.None);

        (await contexto.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        (await contexto.Database.GetAppliedMigrationsAsync()).ShouldNotBeEmpty();
    }

    private static MarcacionDbContext CrearContexto(SqliteConnection conexion)
    {
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion)
            .ConfigureWarnings(w =>
                w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics
                    .RelationalEventId.PendingModelChangesWarning))
            .Options;
        return new MarcacionDbContext(opciones);
    }

    private static PreparadorAplicacion CrearPreparador(
        MarcacionDbContext contexto, IConfiguration configuracion)
    {
        var serviciosFalsos = new ServiceCollection().BuildServiceProvider();
        var factoria = LoggerFactory.Create(b => { });
        var registro = factoria.CreateLogger<PreparadorAplicacion>();
        return new PreparadorAplicacion(contexto, serviciosFalsos, configuracion, registro);
    }
}
