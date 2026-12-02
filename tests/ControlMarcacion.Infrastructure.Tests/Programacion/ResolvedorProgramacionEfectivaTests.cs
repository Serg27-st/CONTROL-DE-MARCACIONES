using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Programacion.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Programacion;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Programacion;

public sealed class ResolvedorProgramacionEfectivaTests : IDisposable
{
    private const long Diu = 1;
    private const long Noc = 2;
    private static readonly DateOnly Ancla = new(2026, 11, 16);
    private readonly SqliteConnection conexion = new($"Data Source=B3B-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=True;Pooling=False");
    private readonly MarcacionDbContext contexto;
    private readonly ResolvedorProgramacionEfectiva selector;

    public ResolvedorProgramacionEfectivaTests()
    {
        conexion.Open();
        contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();
        selector = new ResolvedorProgramacionEfectiva(contexto);
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Fact]
    public async Task B3B_Preparacion_reconoce_excepcion_retorno_nocturno_y_descanso()
    {
        var cuadrillas = new ServicioCuadrillas(contexto, new AlcanceSinRestriccion());
        var id = await cuadrillas.GuardarAsync(new GuardarCuadrillaRequest
        {
            Codigo = "PREP", Nombre = "Preparación B3B", PlantaId = 1
        }, "prueba");
        await cuadrillas.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = Ancla, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = Noc, Dias = 6 },
                new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        }, "prueba");
        var trabajador = await CrearAsync(Ancla, cuadrillaId: id);
        var viernes = Ancla.AddDays(4);
        contexto.ExcepcionesTurno.Add(CrearExcepcion(trabajador, viernes, viernes, Diu));
        await contexto.SaveChangesAsync();

        var validador = new ValidadorPreparacionTareo(contexto, new AlcanceSinRestriccion());
        var dias = (await validador.EvaluarIntervaloAsync(trabajador.Id, viernes, viernes.AddDays(2))).Dias;
        dias.Select(d => d.TurnoId).ShouldBe(new long?[] { Diu, Noc, null });
        dias.Where(d => d.EsDescansoProgramado).ShouldHaveSingleItem().Fecha.ShouldBe(viernes.AddDays(2));
        var sabado = await selector.ResolverAsync(trabajador.Id, viernes.AddDays(1), 1);
        DateOnly.FromDateTime(sabado.SalidaPrevista!.Value).ShouldBe(viernes.AddDays(2));
        sabado.DiaDentroDelTramo.ShouldBe(5);
        trabajador.AsignacionesTurno.ShouldHaveSingleItem().FechaFin.ShouldBeNull();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task B3B_Importacion_rechaza_huella_si_cambia_excepcion_o_version_en_otra_conexion(
        bool cambiaExcepcion, bool diaSiguiente)
    {
        var trabajador = await CrearAsync(Ancla, turnoId: diaSiguiente ? Noc : Diu);
        var fecha = Ancla.AddDays(1);
        var empresa = await contexto.Empresas.SingleAsync(e => e.Id == trabajador.EmpresaId);
        var planta = await contexto.Plantas.SingleAsync(p => p.Id == trabajador.PlantaId);
        var conciliador = new ConciliadorProgramacion(contexto,
            new ValidadorPreparacionTareo(contexto, new AlcanceSinRestriccion()));
        EntradaProgramacion[] entradas =
        [
            new(1, "DNI", trabajador.NumeroDocumento, empresa.Codigo, planta.Codigo,
                null, null, fecha, diaSiguiente ? "NOC" : "DIU", null, null, null, null,
                diaSiguiente, TipoDiaProgramacion.Trabajo, "FIJO")
        ];
        var antes = await conciliador.PrevisualizarAsync(entradas, "prueba B3B", [planta.Id]);
        antes.PuedeConfirmar.ShouldBeTrue();
        var versionId = (await selector.ResolverAsync(trabajador.Id, fecha, planta.Id)).VersionTurnoId;
        await using var otro = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion.ConnectionString).Options);
        if (cambiaExcepcion)
        {
            // Mismo turno y mismos parámetros. La autorización nueva invalida la previsualización.
            var diaExcepcion = diaSiguiente ? fecha.AddDays(1) : fecha;
            otro.ExcepcionesTurno.Add(CrearExcepcion(trabajador, diaExcepcion, diaExcepcion, Diu));
            await otro.SaveChangesAsync();
        }
        else
        {
            await otro.VersionesTurno.Where(v => v.Id == versionId)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.MinutosTolerancia, v => v.MinutosTolerancia + 1));
        }

        var despues = await conciliador.PrevisualizarAsync(entradas, "prueba B3B", [planta.Id]);
        despues.PuedeConfirmar.ShouldBeTrue();
        despues.Filas.Single().Accion.ShouldBe(antes.Filas.Single().Accion);
        despues.Huella.ShouldNotBe(antes.Huella);
        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            conciliador.ConfirmarAsync(entradas, "prueba B3B", antes.Huella, "prueba", [planta.Id]));
        error.Message.ShouldContain("cambiaron después");
        (await contexto.AsignacionesTurno.CountAsync(a => a.TrabajadorId == trabajador.Id)).ShouldBe(1);
        (await contexto.Cuadrillas.CountAsync(c => c.Codigo.StartsWith("IMP-"))).ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Excepcion_sobre_ciclo_o_temporal_conserva_la_membresia_y_la_fase(bool temporal)
    {
        var cuadrillas = new ServicioCuadrillas(contexto, new AlcanceSinRestriccion());
        var id = await cuadrillas.GuardarAsync(new GuardarCuadrillaRequest
        {
            Codigo = "B2", Nombre = "Cuadrilla B2", PlantaId = 1
        }, "prueba");
        var habitual = new ProgramarCuadrillaRequest
        {
            CuadrillaId = id, Desde = Ancla, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            Tramos = [new TramoProgramadoRequest { TurnoId = temporal ? Diu : Noc, Dias = 6 },
                new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
        };
        await cuadrillas.ProgramarAsync(habitual, "prueba");
        if (temporal)
        {
            await cuadrillas.ProgramarAsync(habitual with
            {
                Desde = Ancla.AddDays(7), Hasta = Ancla.AddDays(12), TipoVigencia = TipoVigenciaProgramacionCuadrilla.Temporal,
                Tramos = [habitual.Tramos[0] with { TurnoId = Noc }, habitual.Tramos[1]]
            }, "prueba");
        }

        var trabajador = await CrearAsync(Ancla, cuadrillaId: id);
        var membresia = trabajador.AsignacionesTurno.Single();
        var diaExcepcion = Ancla.AddDays(8);
        var excepcion = CrearExcepcion(trabajador, diaExcepcion, diaExcepcion, Diu);
        contexto.ExcepcionesTurno.Add(excepcion);
        await contexto.SaveChangesAsync();

        var antes = await selector.ResolverAsync(trabajador.Id, diaExcepcion.AddDays(-1), 1);
        var durante = await selector.ResolverAsync(trabajador.Id, diaExcepcion, 1);
        var despues = await selector.ResolverAsync(trabajador.Id, diaExcepcion.AddDays(1), 1);
        antes.TurnoId.ShouldBe(Noc);
        antes.Vigencia!.Hasta.ShouldBe(diaExcepcion.AddDays(-1));
        durante.Origen.ShouldBe(OrigenProgramacionEfectiva.Excepcion);
        durante.ExcepcionId.ShouldBe(excepcion.Id);
        durante.TurnoId.ShouldBe(Diu);
        durante.Vigencia.ShouldBe(new VigenciaProgramacionEfectiva(diaExcepcion, diaExcepcion));
        durante.AsignacionBase.ShouldBe(new AsignacionBaseProgramacion(membresia.Id, null, id, Ancla, null));
        despues.TurnoId.ShouldBe(Noc);
        despues.TipoVigenciaCuadrilla.ShouldBe(temporal ? TipoVigenciaProgramacionCuadrilla.Temporal : TipoVigenciaProgramacionCuadrilla.Habitual);
        despues.DiaDentroDelTramo.ShouldBe(2);
        despues.FechaJornada.ShouldBe(diaExcepcion.AddDays(1));
        DateOnly.FromDateTime(despues.SalidaPrevista!.Value).ShouldBe(diaExcepcion.AddDays(2));
        var domingo = await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(13), 1);
        domingo.Estado.ShouldBe(EstadoProgramacionDiaria.DescansoProgramado);
        domingo.EsDescanso.ShouldBeTrue();
        domingo.Turno.ShouldBeNull();
        var persistida = await contexto.AsignacionesTurno.AsNoTracking().SingleAsync(a => a.TrabajadorId == trabajador.Id);
        persistida.Id.ShouldBe(membresia.Id);
        persistida.FechaFin.ShouldBeNull();
        (await contexto.ProgramacionesCuadrilla.AsNoTracking().Where(p => p.CuadrillaId == id).ToListAsync())
            .ShouldAllBe(p => p.FechaAncla == Ancla);
    }

    [Fact]
    public async Task Excepcion_superpone_turno_fijo_y_devuelve_version_historica_y_descanso()
    {
        var noviembre = new DateOnly(2026, 11, 1);
        var trabajador = await CrearAsync(noviembre, turnoId: Diu);
        var antiguas = await selector.ResolverAsync(trabajador.Id, noviembre.AddDays(4), 1);
        var actual = await selector.ResolverAsync(trabajador.Id, noviembre.AddDays(5), 1);
        antiguas.VersionTurnoId.ShouldNotBe(actual.VersionTurnoId);
        antiguas.Turno!.HoraFin.ShouldBe(new TimeOnly(17, 22));
        actual.Turno!.HoraFin.ShouldBe(new TimeOnly(17, 21));
        actual.Turno.MinutosRefrigerio.ShouldBe(45);
        var fecha = noviembre.AddDays(7);
        var excepcion = CrearExcepcion(trabajador, fecha, fecha.AddDays(1), Noc);
        contexto.ExcepcionesTurno.Add(excepcion);
        await contexto.SaveChangesAsync();
        var domingo = await selector.ResolverAsync(trabajador.Id, fecha, 1);
        domingo.TurnoId.ShouldBe(Noc);
        domingo.EsDescanso.ShouldBeTrue();
        domingo.AsignacionBase!.TurnoId.ShouldBe(Diu);
        (await selector.ResolverAsync(trabajador.Id, fecha.AddDays(1), 1)).ExcepcionId.ShouldBe(excepcion.Id);
        var posterior = await selector.ResolverAsync(trabajador.Id, fecha.AddDays(2), 1);
        posterior.Origen.ShouldBe(OrigenProgramacionEfectiva.TurnoFijo);
        posterior.TurnoId.ShouldBe(Diu);
        posterior.Vigencia!.Desde.ShouldBe(fecha.AddDays(2));
    }

    [Fact]
    public async Task Distingue_planta_y_vinculo_historicos_y_detecta_ambiguedad_sin_exponer_asignacion()
    {
        var trabajador = await CrearAsync(Ancla, turnoId: Diu);
        var vinculo = trabajador.PeriodosLaborales.Single();
        vinculo.AsignacionesPlanta.Single().FechaFin = Ancla.AddDays(2);
        vinculo.AsignacionesPlanta.Add(new AsignacionPlanta { PlantaId = 2, FechaInicio = Ancla.AddDays(3) });
        trabajador.PlantaId = 2;
        contexto.ExcepcionesTurno.Add(CrearExcepcion(trabajador, Ancla.AddDays(1), Ancla.AddDays(2), Noc));
        await contexto.SaveChangesAsync();

        (await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(-1), 1)).Estado.ShouldBe(EstadoProgramacionDiaria.SinProgramacion);
        var historica = await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(2), 1);
        historica.PeriodoLaboralId.ShouldBe(vinculo.Id);
        historica.TurnoId.ShouldBe(Noc);
        var otraPlanta = await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(2), 2);
        otraPlanta.Estado.ShouldBe(EstadoProgramacionDiaria.SinProgramacion);
        otraPlanta.ExcepcionId.ShouldBeNull();
        otraPlanta.AsignacionBase.ShouldBeNull();
        var trasladado = await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(3), 2);
        trasladado.TurnoId.ShouldBe(Diu);
        trasladado.ExcepcionId.ShouldBeNull();
        vinculo.AsignacionesPlanta.Add(new AsignacionPlanta { PlantaId = 1, FechaInicio = Ancla.AddDays(3), FechaFin = Ancla.AddDays(3) });
        await contexto.SaveChangesAsync();
        var ambiguo = await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(3), 2);
        ambiguo.Estado.ShouldBe(EstadoProgramacionDiaria.ErrorConfiguracion);
        ambiguo.AsignacionBase.ShouldBeNull();
    }

    [Fact]
    public async Task Diagnostica_version_ausente_asignacion_ambigua_y_salida_en_fecha_maxima()
    {
        var inicial = new DateOnly(1999, 12, 30);
        var trabajador = await CrearAsync(inicial, turnoId: Noc);
        var sinVersion = await selector.ResolverAsync(trabajador.Id, inicial, 1);
        sinVersion.Estado.ShouldBe(EstadoProgramacionDiaria.ErrorConfiguracion);
        sinVersion.Diagnostico!.ShouldContain("no tiene versión");
        var ultima = await selector.ResolverAsync(trabajador.Id, DateOnly.MaxValue, 1);
        ultima.Estado.ShouldBe(EstadoProgramacionDiaria.ErrorConfiguracion);
        ultima.Diagnostico!.ShouldContain("salida nocturna");
        contexto.AsignacionesTurno.Add(new AsignacionTurno { TrabajadorId = trabajador.Id,
            TurnoId = Diu, FechaInicio = Ancla, FechaFin = Ancla });
        await contexto.SaveChangesAsync();
        var ambiguo = await selector.ResolverAsync(trabajador.Id, Ancla, 1);
        ambiguo.Estado.ShouldBe(EstadoProgramacionDiaria.ErrorConfiguracion);
        ambiguo.Diagnostico!.ShouldContain("base solapadas");
    }

    [Fact]
    public async Task Reingreso_en_la_misma_planta_no_reactiva_excepcion_del_vinculo_anterior()
    {
        var trabajador = await CrearAsync(Ancla, turnoId: Diu);
        var anterior = trabajador.PeriodosLaborales.Single();
        var excepcion = CrearExcepcion(trabajador, Ancla.AddDays(1), Ancla.AddDays(7), Noc);
        contexto.ExcepcionesTurno.Add(excepcion);
        await contexto.SaveChangesAsync();

        anterior.FechaCese = Ancla.AddDays(2);
        anterior.AsignacionesPlanta.Single().FechaFin = anterior.FechaCese;
        await contexto.SaveChangesAsync();
        var reingreso = Ancla.AddDays(4);
        var nuevo = new PeriodoLaboral { EmpresaId = 1, FechaIngreso = reingreso };
        nuevo.AsignacionesPlanta.Add(new AsignacionPlanta { PlantaId = 1, FechaInicio = reingreso });
        trabajador.PeriodosLaborales.Add(nuevo);
        await contexto.SaveChangesAsync();

        (await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(2), 1)).ExcepcionId.ShouldBe(excepcion.Id);
        (await selector.ResolverAsync(trabajador.Id, Ancla.AddDays(3), 1)).PeriodoLaboralId.ShouldBeNull();
        var actual = await selector.ResolverAsync(trabajador.Id, reingreso, 1);
        actual.PeriodoLaboralId.ShouldBe(nuevo.Id);
        actual.ExcepcionId.ShouldBeNull();
        actual.TurnoId.ShouldBe(Diu);
    }

    private async Task<Trabajador> CrearAsync(DateOnly ingreso, long? turnoId = null, long? cuadrillaId = null)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = "70000002", Nombres = "Prueba", ApellidoPaterno = "Selector",
            ApellidoMaterno = "B2", Sexo = Sexo.Masculino, EmpresaId = 1, PlantaId = 1, PuestoId = 1,
            TipoPlanilla = TipoPlanilla.Obrero, FechaIngreso = ingreso,
            AsignacionesTurno = [new AsignacionTurno { FechaInicio = ingreso, TurnoId = turnoId, CuadrillaId = cuadrillaId }]
        };
        trabajador.AbrirVinculo("prueba");
        contexto.Add(trabajador);
        await contexto.SaveChangesAsync();
        return trabajador;
    }

    internal static ExcepcionTurno CrearExcepcion(Trabajador trabajador, DateOnly desde, DateOnly hasta, long turno) => new()
    {
        TrabajadorId = trabajador.Id, PeriodoLaboralId = trabajador.PeriodosLaborales.Single().Id,
        PlantaId = 1, FechaInicio = desde, FechaFin = hasta, TurnoId = turno,
        AutorizadoPorUsuario = "coordinador", AutorizadoEn = new DateTime(2026, 11, 15, 10, 0, 0),
        MotivoAutorizacion = "Cobertura de prueba", CreadoPor = "coordinador"
    };
}
