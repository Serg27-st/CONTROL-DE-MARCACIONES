using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Catalogos;

public sealed class SustitucionesTemporalesCuadrillaTests : IDisposable
{
    private const long Diu = 1;
    private const long Noc = 2;
    private readonly SqliteConnection conexion = new("Data Source=:memory:;Foreign Keys=True");
    private readonly MarcacionDbContext contexto;
    private readonly ServicioCuadrillas servicio;

    public SustitucionesTemporalesCuadrillaTests()
    {
        conexion.Open();
        contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();
        servicio = new ServicioCuadrillas(contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Theory]
    [InlineData(25, 28, 1)]
    [InlineData(21, 25, 2)]
    [InlineData(24, 25, 2)]
    [InlineData(23, 27, 0)]
    [InlineData(21, 29, 1)]
    public async Task Formas_de_solape_conservan_fase_y_una_vigencia(int desde, int hasta, int porciones)
    {
        var id = await CuadrillaAsync();
        await TemporalAsync(id, 23, 27);
        var inicial = await VigenciasAsync(id);
        var resultado = await SustituirAsync(id, desde, hasta);
        resultado.Conservados.Count.ShouldBe(porciones);
        var filas = await VigenciasAsync(id);
        var original = filas.Single(p => p.Id == inicial[1].Id);
        original.Activo.ShouldBeFalse();
        original.FechaInicio.ShouldBe(Fecha(23));
        original.FechaFin.ShouldBe(Fecha(27));
        original.ProgramacionOrigenId.ShouldBe(inicial[0].Id);
        var retorno = filas.Single(p => p.Id == resultado.Retornos.Single().ProgramacionId);
        retorno.FechaInicio.ShouldBe(Fecha(Math.Max(hasta, 27) + 1));
        retorno.FechaAncla.ShouldBe(Fecha(16));
        retorno.TramoEn(Fecha(32)).DiaDentroDelTramo.ShouldBe(2);
        for (var dia = 16; dia <= 33; dia++)
        {
            var vigente = filas.Single(p => p.EstaVigenteEn(Fecha(dia)));
            var esperado = dia >= desde && dia <= hasta || dia is < 23 or > 27 ? Noc : Diu;
            vigente.TurnoEn(Fecha(dia)).ShouldBe(esperado);
        }
    }

    [Fact]
    public async Task Sustitucion_multiple_y_repetida_conserva_procedencia_completa()
    {
        var id = await CuadrillaAsync();
        await TemporalAsync(id, 23, 24);
        await TemporalAsync(id, 27, 28);
        var originales = (await VigenciasAsync(id)).Where(p => p.TipoVigencia == TipoVigenciaProgramacionCuadrilla.Temporal)
            .Select(p => p.Id).ToList();
        var primera = await SustituirAsync(id, 24, 27);
        var fuentes = await contexto.DerivacionesProgramacionCuadrilla.AsNoTracking()
            .Where(d => d.ResultanteId == primera.Reemplazo.ProgramacionId).Select(d => d.FuenteId).ToListAsync();
        originales.ShouldAllBe(idOriginal => fuentes.Contains(idOriginal));
        var segunda = await SustituirAsync(id, 23, 28, Diu);
        var vigencias = await VigenciasAsync(id);
        vigencias.Single(p => p.EstaVigenteEn(Fecha(25))).Id.ShouldBe(segunda.Reemplazo.ProgramacionId);
        vigencias.Single(p => p.EstaVigenteEn(Fecha(29))).FechaAncla.ShouldBe(Fecha(16));
        (await contexto.SustitucionesTemporalesCuadrilla.CountAsync()).ShouldBe(2);
        vigencias.Where(p => originales.Contains(p.Id)).ShouldAllBe(p => !p.Activo);
        for (var dia = 16; dia < 36; dia++)
        {
            vigencias.Count(p => p.EstaVigenteEn(Fecha(dia))).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Solapes_sin_confirmacion_sin_alcance_o_con_futuro_independiente_no_escriben()
    {
        var id = await CuadrillaAsync(hasta: 29);
        await servicio.ProgramarAsync(Solicitud(id, 30, null, Diu), "futuro");
        await TemporalAsync(id, 23, 27);
        var antes = (await VigenciasAsync(id)).Select(p => (p.Id, p.Activo, p.FechaFin)).ToList();
        var solicitud = Solicitud(id, 25, 28, Noc);
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.SustituirTemporalAsync(solicitud, false, "prueba"));
        await Should.ThrowAsync<ReglaNegocioException>(() => servicio.ProgramarAsync(solicitud, "prueba"));
        await Should.ThrowAsync<RecursoNoEncontradoException>(() => new ServicioCuadrillas(contexto, new AlcanceDePlantas(3))
            .SustituirTemporalAsync(solicitud, true, "prueba"));
        await Should.ThrowAsync<ReglaNegocioException>(() => SustituirAsync(id, 25, 30));
        (await VigenciasAsync(id)).Select(p => (p.Id, p.Activo, p.FechaFin)).ShouldBe(antes);
        (await contexto.SustitucionesTemporalesCuadrilla.CountAsync()).ShouldBe(0);
        await SustituirAsync(id, 25, 28);
        var despues = await VigenciasAsync(id);
        despues.Single(p => p.EstaVigenteEn(Fecha(30))).Id.ShouldBe(antes[^1].Id);
        despues.Single(p => p.EstaVigenteEn(Fecha(29))).FechaFin.ShouldBe(Fecha(29));
    }

    [Fact]
    public async Task Finita_legada_de_fin_nulo_no_se_prolonga_al_reconstruir_retorno()
    {
        var id = await CuadrillaAsync(finitaLegada: true);
        await servicio.ProgramarAsync(Solicitud(id, 23, 26, Diu) with
        {
            Modalidad = ModalidadProgramacionCuadrilla.Finita
        }, "temporal");
        var resultado = await servicio.SustituirTemporalAsync(Solicitud(id, 25, 28, Noc) with
        {
            Modalidad = ModalidadProgramacionCuadrilla.Finita
        }, true, "prueba");
        resultado.Retornos.Single().Hasta.ShouldBe(Fecha(29));
        var vigencias = await VigenciasAsync(id);
        vigencias.Single(p => p.EstaVigenteEn(Fecha(29))).TurnoEn(Fecha(29)).ShouldBe(Noc);
        vigencias.ShouldNotContain(p => p.EstaVigenteEn(Fecha(30)));
    }

    [Fact]
    public async Task Reporte_y_detector_marcan_solo_los_dias_efectivos_y_respetan_excepcion_y_reversion()
    {
        var id = await CuadrillaAsync();
        await TemporalAsync(id, 23, 27);
        var periodo = new Periodo { Codigo = "C2D", Nombre = "Noviembre", FechaInicio = Fecha(1), FechaFin = Fecha(30) };
        var integrante = TrabajadorDe(id, "00000125");
        var excepcion = TrabajadorDe(id, "00000126");
        integrante.AbrirVinculo("prueba");
        excepcion.AbrirVinculo("prueba");
        excepcion.AsignacionesTurno.Single().FechaFin = Fecha(22);
        excepcion.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = Diu, FechaInicio = Fecha(23), FechaFin = Fecha(28) });
        contexto.AddRange(periodo, integrante, excepcion);
        await contexto.SaveChangesAsync();
        for (var dia = 22; dia <= 29; dia++)
        {
            AgregarTareo(periodo.Id, integrante.Id, dia, d => d is >= 23 and <= 27 ? Diu : Noc);
            AgregarTareo(periodo.Id, excepcion.Id, dia, d => d <= 22 ? Noc : d <= 28 ? Diu : null);
        }

        await contexto.SaveChangesAsync();
        var detector = new DetectorTareosAfectados(contexto);
        var reportes = new ServicioReportes(contexto, new AlcanceSinRestriccion());
        await SustituirAsync(id, 25, 28);
        var afectados = await detector.DetectarAsync(Fecha(23), Fecha(28), [integrante.Id, excepcion.Id], default);
        afectados.Dias.Select(a => (a.TrabajadorId, a.Fecha)).ShouldBe(
            Enumerable.Range(25, 3).Select(d => (integrante.Id, Fecha(d))));
        foreach (var dia in new[] { 23, 24, 25, 26, 27, 28 })
        {
            var metadatos = await reportes.ObtenerMetadatosAsync(new FiltroReporte
            {
                Alcance = AlcanceReporte.Dia, Desde = Fecha(dia)
            }, "prueba", default);
            metadatos.Calculo.Desactualizado.ShouldBe(dia is >= 25 and <= 27);
        }

        await SustituirAsync(id, 25, 27, Diu);
        (await detector.DetectarAsync(Fecha(23), Fecha(28), [integrante.Id], default)).Hay.ShouldBeFalse();
    }

    [Fact]
    public async Task Versiones_del_mismo_NOC_distinguen_continuidad_en_D_mas_uno()
    {
        var id = await CuadrillaAsync(habitual: Diu);
        await TemporalAsync(id, 23, 27);
        var turno = await contexto.Turnos.SingleAsync(t => t.Id == Noc);
        var versiones = await contexto.VersionesTurno.Where(v => v.TurnoId == Noc).ToListAsync();
        var corta = versiones.Single(v => v.EstaVigenteEn(Fecha(25)));
        corta.FechaFin = Fecha(26);
        corta.HoraFin = new TimeOnly(0, 15);
        var larga = VersionTurno.De(turno, Fecha(27), "versión");
        larga.HoraFin = new TimeOnly(5, 21);
        contexto.VersionesTurno.Add(larga);
        var periodo = new Periodo { Codigo = "C2DN", Nombre = "Noviembre", FechaInicio = Fecha(1), FechaFin = Fecha(30) };
        var integrante = TrabajadorDe(id, "00000225");
        integrante.AbrirVinculo("prueba");
        contexto.AddRange(periodo, integrante);
        await contexto.SaveChangesAsync();
        for (var dia = 23; dia <= 29; dia++)
        {
            AgregarTareo(periodo.Id, integrante.Id, dia, _ => Diu);
        }

        await contexto.SaveChangesAsync();
        await servicio.SustituirTemporalAsync(Solicitud(id, 25, 27, Noc) with
        {
            Fase = DecisionFaseRotacion.Reiniciar,
            Tramos = [new TramoProgramadoRequest { TurnoId = Noc, Dias = 1 },
                new TramoProgramadoRequest { TurnoId = Diu, Dias = 1 },
                new TramoProgramadoRequest { TurnoId = Noc, Dias = 1 }]
        }, true, "sustitución");

        var impactos = await contexto.ImpactosSustitucionCuadrilla.AsNoTracking().OrderBy(i => i.Desde).ToListAsync();
        impactos.Select(i => (i.Desde, i.PorContinuidad)).ShouldBe(
            [(Fecha(25), false), (Fecha(27), false), (Fecha(28), true)]);
        impactos[0].Despues.ShouldNotBe(impactos[1].Despues);
        var afectados = await new DetectorTareosAfectados(contexto).DetectarAsync(Fecha(24), Fecha(28), [integrante.Id], default);
        afectados.Dias.Select(i => (i.Fecha, i.PorContinuidadNocturna)).ShouldBe(
            [(Fecha(25), false), (Fecha(27), false), (Fecha(28), true)]);
    }

    private async Task<long> CuadrillaAsync(int? hasta = null, bool finitaLegada = false, long habitual = Noc)
    {
        var id = await servicio.GuardarAsync(new GuardarCuadrillaRequest
        {
            Codigo = "C2D", Nombre = "Sustituciones", PlantaId = 1
        }, "prueba");
        if (finitaLegada)
        {
            contexto.ProgramacionesCuadrilla.Add(new ProgramacionCuadrilla
            {
                CuadrillaId = id, FechaAncla = Fecha(16), FechaInicio = Fecha(16),
                Tramos = [new TramoRotacion { Orden = 1, TurnoId = Noc, Dias = 14 }]
            });
            await contexto.SaveChangesAsync();
        }
        else
        {
            await servicio.ProgramarAsync(Solicitud(id, 16, null, habitual) with
            {
                Hasta = hasta is int fin ? Fecha(fin) : null
            }, "habitual");
        }

        return id;
    }

    private Task TemporalAsync(long id, int desde, int hasta) => servicio.ProgramarAsync(Solicitud(id, desde, hasta, Diu), "temporal");

    private Task<ResultadoSustitucionTemporalDto> SustituirAsync(long id, int desde, int hasta, long turno = Noc) =>
        servicio.SustituirTemporalAsync(Solicitud(id, desde, hasta, turno), true, "sustitución");

    private Task<List<ProgramacionCuadrilla>> VigenciasAsync(long id) => contexto.ProgramacionesCuadrilla.AsNoTracking()
        .Where(p => p.CuadrillaId == id).Include(p => p.Tramos).OrderBy(p => p.FechaInicio).ToListAsync();

    private static ProgramarCuadrillaRequest Solicitud(long id, int desde, int? hasta, long turno) => new()
    {
        CuadrillaId = id, Desde = Fecha(desde), Hasta = hasta is int fin ? Fecha(fin) : null,
        TipoVigencia = hasta is null ? TipoVigenciaProgramacionCuadrilla.Habitual : TipoVigenciaProgramacionCuadrilla.Temporal,
        Modalidad = ModalidadProgramacionCuadrilla.Automatica,
        Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 14 }]
    };

    private static Trabajador TrabajadorDe(long id, string documento) => new()
    {
        TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "Cuadrilla",
        ApellidoMaterno = "Prueba", Nombres = "Operario", Sexo = Sexo.Masculino,
        EmpresaId = 1, PlantaId = 1, PuestoId = 1, FechaIngreso = Fecha(1), TipoPlanilla = TipoPlanilla.Obrero,
        AsignacionesTurno = [new AsignacionTurno { CuadrillaId = id, FechaInicio = Fecha(1) }]
    };

    private void AgregarTareo(long periodo, long trabajador, int dia, Func<int, long?> turno) =>
        contexto.TareosDiarios.Add(new TareoDiario
        {
            PeriodoId = periodo, TrabajadorId = trabajador, Fecha = Fecha(dia), TurnoId = turno(dia),
            ContextoVecinosCapturado = true, TurnoDiaAnteriorId = turno(dia - 1), TurnoDiaSiguienteId = turno(dia + 1),
            CalculadoEn = DateTime.Now
        });

    private static DateOnly Fecha(int dia) => new DateOnly(2026, 11, 1).AddDays(dia - 1);
}
