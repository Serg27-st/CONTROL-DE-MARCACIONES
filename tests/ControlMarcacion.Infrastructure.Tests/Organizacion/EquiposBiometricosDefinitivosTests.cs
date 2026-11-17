using ControlMarcacion.Application.Comun;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Organizacion;

/// <summary>
/// Siembra inicial de los cinco aparatos ZKTeco (INTRACAN-01, DETERGENTES-01, TUMI-01,
/// PLANTA1-AL, PLANTA1-MZ) y su reconocimiento por el importador: unicidad del código,
/// vinculación por <c>PlantaId</c> correcto, serie en NULL y convivencia de los dos
/// relojes de Planta 1.
/// </summary>
public sealed class EquiposBiometricosDefinitivosTests : IDisposable
{
    private static readonly string[] CodigosEquiposPlanta1 = ["PLANTA1-AL", "PLANTA1-MZ"];

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;

    public EquiposBiometricosDefinitivosTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion)
            .AddInterceptors(new InterceptorAuditoria(new UsuarioQa()))
            .Options);
        contexto.Database.EnsureCreated();
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    private sealed class UsuarioQa : IProveedorUsuarioActual
    {
        public string Usuario => "qa";
    }

    // EBD-01 ----------------------------------------------------------

    [Fact]
    public async Task EBD_01_fresh_install_trae_los_cinco_equipos_con_su_unidad()
    {
        var equipos = await contexto.EquiposMarcador.AsNoTracking()
            .ToDictionaryAsync(e => e.Codigo);

        equipos["INTRACAN-01"].PlantaId.ShouldBe(2L);    // 010
        equipos["DETERGENTES-01"].PlantaId.ShouldBe(1L); // 013
        equipos["TUMI-01"].PlantaId.ShouldBe(4L);        // 025
        equipos["PLANTA1-AL"].PlantaId.ShouldBe(3L);     // 027
        equipos["PLANTA1-MZ"].PlantaId.ShouldBe(3L);     // 027

        foreach (var e in equipos.Values)
        {
            e.Activo.ShouldBeTrue();
            e.Serie.ShouldBeNull("La serie se aprende del primer archivo cargado, no se siembra.");
        }
    }

    // EBD-02 ----------------------------------------------------------

    [Fact]
    public async Task EBD_02_codigos_son_unicos_global_y_dos_relojes_conviven_en_planta_1()
    {
        var codigos = await contexto.EquiposMarcador.AsNoTracking()
            .Select(e => e.Codigo)
            .ToListAsync();
        codigos.Distinct().Count().ShouldBe(codigos.Count);

        var p01 = await contexto.EquiposMarcador.AsNoTracking()
            .Where(e => e.PlantaId == 3L)
            .Select(e => e.Codigo)
            .OrderBy(c => c)
            .ToListAsync();
        p01.ShouldBe(CodigosEquiposPlanta1);
    }

    // EBD-03 ----------------------------------------------------------

    [Fact]
    public async Task EBD_03_reseed_no_duplica_ni_falla_por_codigo_unico()
    {
        // EnsureCreated es idempotente: llamarlo una segunda vez no rompe ni duplica.
        var antes = await contexto.EquiposMarcador.CountAsync();
        contexto.Database.EnsureCreated();
        (await contexto.EquiposMarcador.CountAsync()).ShouldBe(antes);
    }

    // EBD-04 ----------------------------------------------------------

    [Fact]
    public async Task EBD_04_todos_los_equipos_resuelven_a_una_planta_activa()
    {
        var huerfanos = await contexto.EquiposMarcador.AsNoTracking()
            .Where(e => !contexto.Plantas.Any(p => p.Id == e.PlantaId && p.Activo))
            .CountAsync();
        huerfanos.ShouldBe(0);
    }
}
