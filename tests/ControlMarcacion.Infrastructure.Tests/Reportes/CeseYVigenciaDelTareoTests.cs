using System.Globalization;
using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Reportes;

/// <summary>
/// F5-C3.2: un cese registrado <b>después</b> del periodo no cambia ningún día de ese periodo y ya no lo deja
/// «desactualizado»; un cese que sí alcanza el rango, o cualquier otra modificación de la vigencia, sigue avisando.
/// </summary>
/// <remarks>
/// <para>
/// El control de <c>EstadoCalculoTareo</c> mira cuándo se tocó cada fila de vigencia (vínculo, planta, ID de marcador,
/// ficha). Un cese posterior al rango las toca todas aunque ningún día del rango dependa de ello. La corrección solo
/// descarta una fila cuando la <b>bitácora demuestra</b> que lo único que cambió fue el fin de su vigencia y que las dos
/// fechas, la anterior y la nueva, caen después del último día del rango; por eso estas pruebas llevan el interceptor
/// de auditoría real. Periodos 26→25 sobre SQLite temporal; la prueba central compara además el tareo recalculado: si
/// recalcular no cambia ni un minuto, el aviso era de verdad un falso positivo.
/// </para>
/// </remarks>
public sealed class CeseYVigenciaDelTareoTests : IDisposable
{
    private const long PlantaP01 = 3;
    private static readonly DateOnly IngresoBase = new(2020, 1, 1);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-f5c32-{Guid.NewGuid():N}.db");

    private readonly MarcacionDbContext _contexto;
    private readonly ServicioCalculoTareo _calculo;
    private readonly long _diu;
    private readonly long _equipo;
    private readonly long _p1;
    private readonly long _p2;
    private int _documento = 66000000;
    private int _marcador = 900;

    public CeseYVigenciaDelTareoTests()
    {
        _contexto = NuevoContexto(conAuditoria: true);
        _contexto.Database.EnsureCreated();
        _diu = _contexto.Turnos.First(t => t.Codigo == "DIU").Id;

        var equipo = new EquipoMarcador { Codigo = "P01-C", Nombre = "Planta 1", PlantaId = PlantaP01, Activo = true };
        _contexto.EquiposMarcador.Add(equipo);
        var p1 = new Periodo { Codigo = "CE-1", Nombre = "CE-1", FechaInicio = D(10, 26), FechaFin = D(11, 25), Estado = EstadoPeriodo.Abierto };
        var p2 = new Periodo { Codigo = "CE-2", Nombre = "CE-2", FechaInicio = D(11, 26), FechaFin = D(12, 25), Estado = EstadoPeriodo.Abierto };
        _contexto.Periodos.AddRange(p1, p2);
        _contexto.SaveChanges();
        _equipo = equipo.Id;
        _p1 = p1.Id;
        _p2 = p2.Id;

        _calculo = new ServicioCalculoTareo(
            _contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(),
            NullLogger<ServicioCalculoTareo>.Instance);
    }

    public void Dispose()
    {
        _contexto.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
        {
            if (File.Exists(ruta))
            {
                File.Delete(ruta);
            }
        }
    }

    private MarcacionDbContext NuevoContexto(bool conAuditoria)
    {
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={_ruta}");
        if (conAuditoria)
        {
            opciones.AddInterceptors(new InterceptorAuditoria(new UsuarioDePrueba()));
        }

        return new MarcacionDbContext(opciones.Options);
    }

    private sealed class UsuarioDePrueba : IProveedorUsuarioActual
    {
        public string Usuario => "f5-c3.2";
    }

    private static DateOnly D(int mes, int dia) => new(2026, mes, dia);

    private static DateTime H(int mes, int dia, int hora, int minuto) => new(2026, mes, dia, hora, minuto, 0);

    private Task<ResultadoRecalculo> RecalcularAsync(long periodoId) =>
        _calculo.RecalcularPeriodoAsync(periodoId, "test", CancellationToken.None);

    private async Task<EstadoCalculoTareo> EstadoAsync(long periodoId) =>
        (await new ServicioReportes(_contexto, new AlcanceSinRestriccion()).ObtenerMetadatosAsync(
            new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodoId }, "prueba", CancellationToken.None)).Calculo;

    private static ServicioTrabajadores Fichas(MarcacionDbContext contexto)
    {
        var alcance = new AlcanceSinRestriccion();
        return new ServicioTrabajadores(
            new TrabajadorRepository(contexto),
            new ConsultaTrabajadores(contexto, alcance),
            new ConsultaCatalogos(contexto, new AlcanceSinRestriccion()),
            alcance,
            new ServicioMarcadores(contexto),
            new ServicioPeriodos(contexto));
    }

    private Task CesarAsync(Trabajador trabajador, DateOnly fecha, MarcacionDbContext? contexto = null) =>
        Fichas(contexto ?? _contexto).DarDeBajaAsync(
            new BajaTrabajadorRequest { TrabajadorId = trabajador.Id, FechaCese = fecha, Motivo = MotivoCese.RenunciaVoluntaria },
            "coordinador", CancellationToken.None);

    /// <summary>Todos los resultados del periodo, sin la marca de cuándo se calcularon.</summary>
    private async Task<string> HuellaAsync(long periodoId) =>
        string.Join("\n", (await _contexto.TareosDiarios.AsNoTracking().Where(t => t.PeriodoId == periodoId)
            .OrderBy(t => t.TrabajadorId).ThenBy(t => t.Fecha)
            .Select(t => new
            {
                t.TrabajadorId, t.Fecha, t.TurnoId, t.Estado, t.MinutosTrabajados, t.MinutosOrdinarios, t.MinutosExtra25,
                t.MinutosExtra35, t.MinutosNocturnos, t.MinutosTardanza, t.RequiereValidacion, t.Observacion
            }).ToListAsync()).Select(f => f.ToString()));

    private async Task<Trabajador> TrabajadorConTareoAsync()
    {
        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var t = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "CESE",
            ApellidoMaterno = $"F5C32-{documento}", Nombres = "PRUEBA", Sexo = Sexo.Masculino, EmpresaId = 2,
            TipoPlanilla = TipoPlanilla.Obrero, PlantaId = PlantaP01, PuestoId = 1, FechaIngreso = IngresoBase
        };
        t.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = _diu, FechaInicio = D(7, 1) });
        t.AbrirVinculo("test");
        _contexto.Trabajadores.Add(t);
        await _contexto.SaveChangesAsync();

        var numero = (++_marcador).ToString(CultureInfo.InvariantCulture);
        _contexto.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            TrabajadorId = t.Id, EquipoId = _equipo, IdMarcador = numero, FechaInicio = IngresoBase
        });
        var carga = new ImportacionMarcador
        {
            NombreArchivo = "f5c32.txt", EquipoId = _equipo,
            HashContenido = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            FechaCarga = new DateTime(2027, 1, 5, 9, 0, 0), CargadoPorUsuario = "test", FilasLeidas = 6, FilasInsertadas = 6
        };
        _contexto.Importaciones.Add(carga);
        await _contexto.SaveChangesAsync();

        foreach (var momento in new[]
        {
            H(10, 27, 7, 0), H(10, 27, 19, 0), H(11, 10, 7, 0), H(11, 10, 19, 0),
            H(11, 25, 7, 0), H(11, 25, 19, 0), H(11, 27, 7, 0), H(11, 27, 19, 0), H(12, 8, 7, 0), H(12, 8, 19, 0)
        })
        {
            _contexto.MarcacionesCrudas.Add(new MarcacionCruda
            {
                EquipoId = _equipo, IdMarcador = numero, FechaHora = momento, ImportacionId = carga.Id
            });
        }

        await _contexto.SaveChangesAsync();
        await RecalcularAsync(_p1);
        await RecalcularAsync(_p2);
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();
        (await EstadoAsync(_p2)).EstaAlDia.ShouldBeTrue();
        await Task.Delay(50);
        return t;
    }

    // ═════════════════ lo que deja de avisar: un cese posterior al rango ═════════════════

    [Fact]
    public async Task Un_cese_posterior_al_periodo_ya_no_desactualiza_y_recalcular_no_cambia_ninguna_cifra()
    {
        var t = await TrabajadorConTareoAsync();
        var antesP1 = await HuellaAsync(_p1);
        var antesP2 = await HuellaAsync(_p2);

        // Cese el 5/12: cae dentro de P2 (26/11–25/12) y después del último día de P1 (25/11).
        await CesarAsync(t, D(12, 5));

        var p1 = await EstadoAsync(_p1);
        p1.Desactualizado.ShouldBeFalse("ningún día de P1 depende de un cese del 5/12");
        p1.EstaAlDia.ShouldBeTrue();

        // La prueba de que era falso positivo: recalcular P1 no cambia ni un minuto.
        await RecalcularAsync(_p1);
        (await HuellaAsync(_p1)).ShouldBe(antesP1);

        // P2 sí lo contiene: avisa, y recalcular sí cambia sus días (los posteriores al cese).
        (await EstadoAsync(_p2)).Desactualizado.ShouldBeTrue();
        await RecalcularAsync(_p2);
        (await HuellaAsync(_p2)).ShouldNotBe(antesP2);
        (await EstadoAsync(_p2)).EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task Un_cese_el_primer_dia_del_periodo_siguiente_tampoco_toca_el_anterior()
    {
        var t = await TrabajadorConTareoAsync();
        var antesP1 = await HuellaAsync(_p1);

        // El 26/11 sigue vigente: el último día de P1 y su continuidad nocturna no cambian.
        await CesarAsync(t, D(11, 26));

        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();
        await RecalcularAsync(_p1);
        (await HuellaAsync(_p1)).ShouldBe(antesP1);
        (await EstadoAsync(_p2)).Desactualizado.ShouldBeTrue();
    }

    // ═════════════════ lo que sigue avisando ═════════════════

    [Fact]
    public async Task Un_cese_dentro_del_periodo_sigue_desactualizando_y_recalcular_cambia_sus_dias()
    {
        var t = await TrabajadorConTareoAsync();
        var antes = await HuellaAsync(_p1);

        await CesarAsync(t, D(11, 12));

        var estado = await EstadoAsync(_p1);
        estado.Desactualizado.ShouldBeTrue();
        await RecalcularAsync(_p1);
        (await HuellaAsync(_p1)).ShouldNotBe(antes, "los días posteriores al cese cambian: el aviso era legítimo");
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task Un_cese_el_ultimo_dia_del_periodo_sigue_desactualizando()
    {
        var t = await TrabajadorConTareoAsync();

        await CesarAsync(t, D(11, 25));

        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue("el cese cae dentro del rango (su último día)");
    }

    [Fact]
    public async Task Mover_un_cese_de_fuera_a_dentro_del_periodo_sigue_desactualizando()
    {
        var t = await TrabajadorConTareoAsync();
        await CesarAsync(t, D(12, 5));
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();

        // Corrección posterior del cese: del 5/12 al 10/11. La fecha anterior estaba fuera, la nueva está dentro.
        await Task.Delay(50);
        var vinculo = await _contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == t.Id);
        vinculo.FechaCese = D(11, 10);
        await _contexto.SaveChangesAsync();

        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue("la nueva fecha de cese cae dentro del periodo");
    }

    [Fact]
    public async Task Cambiar_el_ingreso_del_vinculo_sigue_desactualizando_aunque_tambien_se_haya_registrado_un_cese_posterior()
    {
        var t = await TrabajadorConTareoAsync();
        await CesarAsync(t, D(12, 5));
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();

        await Task.Delay(50);
        var vinculo = await _contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == t.Id);
        vinculo.FechaIngreso = D(11, 3);
        await _contexto.SaveChangesAsync();

        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue("cambiar el ingreso no es un movimiento del fin de vigencia");
    }

    [Fact]
    public async Task Un_cese_registrado_sin_rastro_en_la_bitacora_no_se_descarta()
    {
        var t = await TrabajadorConTareoAsync();

        // Mismo cese posterior, pero por un contexto SIN el interceptor de auditoría: nada demuestra qué cambió.
        await using (var sinBitacora = NuevoContexto(conAuditoria: false))
        {
            await CesarAsync(t, D(12, 5), sinBitacora);
        }

        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue("sin prueba en la bitácora se conserva el aviso: ante la duda, recalcular");
    }

    [Fact]
    public async Task Los_cambios_reales_de_marcaciones_siguen_desactualizando_junto_a_un_cese_posterior()
    {
        var t = await TrabajadorConTareoAsync();
        await CesarAsync(t, D(12, 5));
        (await EstadoAsync(_p1)).EstaAlDia.ShouldBeTrue();

        // Una marca tardía del 26/10 (primer día de P1) sí cambia el tareo.
        await Task.Delay(50);
        var numero = await _contexto.AsignacionesMarcador.Where(a => a.TrabajadorId == t.Id).Select(a => a.IdMarcador).FirstAsync();
        var carga = await _contexto.Importaciones.FirstAsync();
        _contexto.MarcacionesCrudas.Add(new MarcacionCruda
        {
            EquipoId = _equipo, IdMarcador = numero, FechaHora = H(10, 26, 7, 0), ImportacionId = carga.Id
        });
        await _contexto.SaveChangesAsync();

        (await EstadoAsync(_p1)).Desactualizado.ShouldBeTrue();
    }
}
