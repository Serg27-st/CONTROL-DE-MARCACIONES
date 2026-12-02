using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Marcaciones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Personal;

public sealed class PeriodoLaboralFase3EBCuadrillasTests : IDisposable
{
    private const long EmpresaId = 1;
    private const long PlantaUno = 2;
    private const long PlantaDos = 3;
    private const long PuestoId = 1;
    private static readonly DateOnly Inicio = new(2026, 1, 1);
    private static readonly DateOnly AntesDelCambio = new(2026, 6, 15);
    private static readonly DateOnly Cambio = new(2026, 7, 1);
    private static readonly DateOnly DespuesDelCambio = new(2026, 8, 15);

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;
    private readonly long cuadrillaId;

    public PeriodoLaboralFase3EBCuadrillasTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(conexion).Options);
        contexto.Database.EnsureCreated();

        var cuadrilla = new Cuadrilla
        {
            Codigo = "3EB-CUA",
            Nombre = "Cuadrilla histórica 3E-B",
            PlantaId = PlantaUno
        };
        contexto.Cuadrillas.Add(cuadrilla);
        contexto.SaveChanges();
        cuadrillaId = cuadrilla.Id;
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Fact]
    public async Task PL3EB_INT_01_traslado_posterior_no_oculta_integrante_de_planta_historica()
    {
        var trabajador = CrearTrabajador("41300311", Inicio, PlantaUno);
        trabajador.CambiarPlanta(PlantaDos, Cambio, "tester");
        AsignarCuadrilla(trabajador);
        await contexto.SaveChangesAsync();

        var consulta = new ConsultaTrabajadores(contexto, new AlcanceDePlantas(PlantaUno));
        var integrantes = await consulta.IntegrantesDeCuadrillaAsync(cuadrillaId, AntesDelCambio);

        integrantes.Select(i => i.TrabajadorId).ShouldBe([trabajador.Id]);
    }

    [Fact]
    public async Task PL3EB_INT_02_despues_del_traslado_se_requiere_acceso_a_trabajador_y_cuadrilla()
    {
        var trabajador = CrearTrabajador("41300312", Inicio, PlantaUno);
        trabajador.CambiarPlanta(PlantaDos, Cambio, "tester");
        AsignarCuadrilla(trabajador);
        await contexto.SaveChangesAsync();

        var consultaNueva = new ConsultaTrabajadores(contexto, new AlcanceDePlantas(PlantaDos));
        var consultaAntigua = new ConsultaTrabajadores(contexto, new AlcanceDePlantas(PlantaUno));

        (await consultaNueva.IntegrantesDeCuadrillaAsync(cuadrillaId, DespuesDelCambio))
            .ShouldBeEmpty();
        (await consultaAntigua.IntegrantesDeCuadrillaAsync(cuadrillaId, DespuesDelCambio))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task PL3EB_CAN_01_cesado_actual_es_candidato_cuando_tenia_vinculo_en_fecha()
    {
        var trabajador = CrearTrabajador("41300313", Inicio, PlantaUno);
        trabajador.DarDeBaja(
            new DateOnly(2026, 12, 31), MotivoCese.RenunciaVoluntaria, null, "tester");
        await contexto.SaveChangesAsync();

        var candidatos = await new ConsultaTrabajadores(contexto, new AlcanceSinRestriccion())
            .CandidatosParaCuadrillaAsync(cuadrillaId, PlantaUno, AntesDelCambio);

        candidatos.Select(c => c.TrabajadorId).ShouldContain(trabajador.Id);
    }

    [Fact]
    public async Task PL3EB_CAN_02_activo_actual_no_es_candidato_antes_de_su_ingreso()
    {
        var trabajador = CrearTrabajador(
            "41300314", new DateOnly(2026, 7, 1), PlantaUno);
        await contexto.SaveChangesAsync();

        var candidatos = await new ConsultaTrabajadores(contexto, new AlcanceSinRestriccion())
            .CandidatosParaCuadrillaAsync(cuadrillaId, PlantaUno, AntesDelCambio);

        candidatos.Select(c => c.TrabajadorId).ShouldNotContain(trabajador.Id);
    }

    [Fact]
    public async Task PL3EB_CAN_03_traslado_posterior_conserva_candidatura_en_planta_historica()
    {
        var trabajador = CrearTrabajador("41300315", Inicio, PlantaUno);
        trabajador.CambiarPlanta(PlantaDos, Cambio, "tester");
        await contexto.SaveChangesAsync();

        var consulta = new ConsultaTrabajadores(contexto, new AlcanceSinRestriccion());
        var antiguos = await consulta.CandidatosParaCuadrillaAsync(
            cuadrillaId, PlantaUno, AntesDelCambio);
        var actualesEnPlantaAntigua = await consulta.CandidatosParaCuadrillaAsync(
            cuadrillaId, PlantaUno, DespuesDelCambio);

        antiguos.Select(c => c.TrabajadorId).ShouldContain(trabajador.Id);
        actualesEnPlantaAntigua.Select(c => c.TrabajadorId).ShouldNotContain(trabajador.Id);
    }

    [Fact]
    public async Task Incorporacion_retroactiva_termina_antes_del_traslado_y_preserva_el_turno_fijo_posterior()
    {
        var trabajador = CrearTrabajador("41300321", Inicio, PlantaUno);
        trabajador.CambiarPlanta(1, Cambio, "tester");
        trabajador.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = 1, FechaInicio = Inicio });
        await contexto.SaveChangesAsync();

        (await Servicio().AsignarCuadrillaAsync(Sumar(AntesDelCambio, trabajador.Id), "tester")).ShouldBe(1);

        var filas = await AsignacionesAsync(trabajador.Id);
        filas.Count.ShouldBe(3);
        filas[0].FechaFin.ShouldBe(AntesDelCambio.AddDays(-1));
        filas[1].CuadrillaId.ShouldBe(cuadrillaId);
        filas[1].FechaFin.ShouldBe(Cambio.AddDays(-1));
        filas[2].FechaInicio.ShouldBe(Cambio);
        filas[2].TurnoId.ShouldBe(1);
    }

    [Fact]
    public async Task Incorporacion_futura_cambio_y_retiro_por_ficha_conservan_los_tramos_previos()
    {
        var trabajador = CrearTrabajador("41300322", Inicio, PlantaUno);
        var destino = new Cuadrilla { Codigo = "C1C-D", Nombre = "Destino", PlantaId = PlantaUno };
        contexto.Cuadrillas.Add(destino);
        await contexto.SaveChangesAsync();
        var desde = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
        var cambio = desde.AddDays(4);
        var retiro = cambio.AddDays(3);

        (await Servicio().AsignarCuadrillaAsync(Sumar(desde, trabajador.Id), "tester")).ShouldBe(1);
        (await Servicio().AsignarCuadrillaAsync(
            Sumar(cambio, trabajador.Id) with { CuadrillaId = destino.Id }, "tester")).ShouldBe(1);
        await Servicio().ActualizarAsync(Ficha(trabajador, PlantaUno) with
        {
            TurnoId = 1, TurnoVigenteDesde = retiro
        }, "tester");

        var filas = await AsignacionesAsync(trabajador.Id);
        filas.Count.ShouldBe(3);
        filas[0].FechaInicio.ShouldBe(desde);
        filas[0].FechaFin.ShouldBe(cambio.AddDays(-1));
        filas[1].CuadrillaId.ShouldBe(destino.Id);
        filas[1].FechaFin.ShouldBe(retiro.AddDays(-1));
        filas[2].FechaInicio.ShouldBe(retiro);
        filas[2].TurnoId.ShouldBe(1);
    }

    [Fact]
    public async Task Excepcion_individual_rechaza_lote_entero_y_la_consulta_muestra_el_turno_de_ese_dia()
    {
        var primero = CrearTrabajador("41300323", Inicio, PlantaUno);
        var segundo = CrearTrabajador("41300324", Inicio, PlantaUno);
        segundo.AsignacionesTurno.Add(new AsignacionTurno
        {
            TurnoId = 1, FechaInicio = AntesDelCambio, FechaFin = AntesDelCambio
        });
        segundo.AsignacionesTurno.Add(new AsignacionTurno { TurnoId = 2, FechaInicio = Cambio });
        await contexto.SaveChangesAsync();

        var candidatos = await new ConsultaTrabajadores(contexto, new AlcanceSinRestriccion())
            .CandidatosParaCuadrillaAsync(cuadrillaId, PlantaUno, AntesDelCambio);
        candidatos.Single(c => c.TrabajadorId == segundo.Id).AsignacionActual.ShouldBe("Turno DIU");

        var error = await Should.ThrowAsync<ReglaNegocioException>(() => Servicio().AsignarCuadrillaAsync(
            Sumar(AntesDelCambio, primero.Id, segundo.Id), "tester"));
        error.Message.ShouldContain("asignación individual");
        (await contexto.SaveChangesAsync()).ShouldBe(0);
        (await AsignacionesAsync(primero.Id)).ShouldBeEmpty();
        var filas = await AsignacionesAsync(segundo.Id);
        filas.Count.ShouldBe(2);
        filas[0].TurnoId.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Traslado_trunca_membresia_o_requiere_F5_si_el_periodo_esta_cerrado(bool cerrado)
    {
        var trabajador = CrearTrabajador("41300325", Inicio, PlantaUno);
        AsignarCuadrilla(trabajador);
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        if (cerrado)
        {
            contexto.Periodos.Add(new Periodo
            {
                Codigo = "C1C-CERR", Nombre = "Cerrado de prueba", FechaInicio = hoy,
                FechaFin = hoy, Estado = EstadoPeriodo.Cerrado
            });
        }

        await contexto.SaveChangesAsync();
        if (cerrado)
        {
            var error = await Should.ThrowAsync<ReglaNegocioException>(
                () => Servicio().ActualizarAsync(Ficha(trabajador, 1), "tester"));
            error.Message.ShouldContain("F5");
            (await contexto.SaveChangesAsync()).ShouldBe(0);
        }
        else
        {
            await Servicio().ActualizarAsync(Ficha(trabajador, 1), "tester");
        }

        var guardado = await new TrabajadorRepository(contexto).ObtenerPorIdAsync(trabajador.Id);
        guardado!.PlantaEn(hoy.AddDays(-1)).ShouldBe(PlantaUno);
        guardado.PlantaEn(hoy).ShouldBe(cerrado ? PlantaUno : 1);
        var fila = (await AsignacionesAsync(trabajador.Id)).Single();
        fila.FechaInicio.ShouldBe(Inicio);
        fila.FechaFin.ShouldBe(cerrado ? null : hoy.AddDays(-1));
    }

    [Fact]
    public async Task Traslado_con_membresia_incompatible_futura_conserva_la_ficha_y_requiere_reasignacion()
    {
        var trabajador = CrearTrabajador("41300328", Inicio, PlantaUno);
        var futuro = DateOnly.FromDateTime(DateTime.Today).AddDays(7);
        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = cuadrillaId, FechaInicio = futuro, FechaFin = futuro.AddDays(3)
        });
        await contexto.SaveChangesAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(
            () => Servicio().ActualizarAsync(Ficha(trabajador, 1), "tester"));
        error.Message.ShouldContain("membresía incompatible");
        (await contexto.SaveChangesAsync()).ShouldBe(0);
        var guardado = await new TrabajadorRepository(contexto).ObtenerPorIdAsync(trabajador.Id);
        guardado!.PlantaEn(futuro).ShouldBe(PlantaUno);
        (await AsignacionesAsync(trabajador.Id)).Single().FechaInicio.ShouldBe(futuro);
    }

    [Fact]
    public async Task Fecha_de_ingreso_posterior_no_deja_membresias_fuera_del_vinculo()
    {
        var trabajador = CrearTrabajador("41300329", Inicio, PlantaUno);
        AsignarCuadrilla(trabajador);
        await contexto.SaveChangesAsync();

        var error = await Should.ThrowAsync<ReglaNegocioException>(() =>
            Servicio().ActualizarAsync(Ficha(trabajador, PlantaUno) with { FechaIngreso = Cambio }, "tester"));
        error.Message.ShouldContain("fuera del vínculo");
        (await contexto.SaveChangesAsync()).ShouldBe(0);
        (await contexto.PeriodosLaborales.AsNoTracking().SingleAsync(p => p.TrabajadorId == trabajador.Id))
            .FechaIngreso.ShouldBe(Inicio);
        (await AsignacionesAsync(trabajador.Id)).Single().FechaInicio.ShouldBe(Inicio);
    }

    [Fact]
    public async Task Una_membresia_totalmente_futura_bloquea_la_baja_por_ambas_rutas()
    {
        var trabajador = CrearTrabajador("41300330", Inicio, PlantaUno);
        var futuro = DateOnly.FromDateTime(DateTime.Today).AddDays(7);
        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = cuadrillaId, FechaInicio = futuro, FechaFin = futuro.AddDays(2)
        });
        await contexto.SaveChangesAsync();

        var cuadrillas = new ServicioCuadrillas(contexto, new AlcanceSinRestriccion());
        await Should.ThrowAsync<ReglaNegocioException>(() => cuadrillas.CambiarEstadoAsync(cuadrillaId, false, "tester"));
        await Should.ThrowAsync<ReglaNegocioException>(() => cuadrillas.GuardarAsync(new GuardarCuadrillaRequest
        {
            Id = cuadrillaId, Codigo = "3EB-CUA", Nombre = "Cuadrilla histórica 3E-B", PlantaId = PlantaUno, Activo = false
        }, "tester"));

        (await contexto.Cuadrillas.AsNoTracking().SingleAsync(c => c.Id == cuadrillaId)).Activo.ShouldBeTrue();
        (await AsignacionesAsync(trabajador.Id)).Single().FechaFin.ShouldBe(futuro.AddDays(2));
    }

    [Fact]
    public async Task Cese_cierra_membresia_acotada_y_el_reingreso_no_la_reabre()
    {
        var trabajador = CrearTrabajador("41300326", Inicio, PlantaUno);
        AsignarCuadrilla(trabajador);
        trabajador.AsignacionesTurno.Single().FechaFin = DespuesDelCambio;
        await contexto.SaveChangesAsync();

        await Servicio().DarDeBajaAsync(new BajaTrabajadorRequest
        {
            TrabajadorId = trabajador.Id, FechaCese = Cambio, Motivo = MotivoCese.RenunciaVoluntaria
        }, "tester");
        await Servicio().ReingresarAsync(new ReingresarTrabajadorRequest
        {
            TrabajadorId = trabajador.Id, FechaIngreso = DespuesDelCambio, EmpresaId = EmpresaId, PlantaId = 1
        }, "tester");

        var guardado = await new TrabajadorRepository(contexto).ObtenerPorIdAsync(trabajador.Id);
        guardado!.PlantaEn(Cambio).ShouldBe(PlantaUno);
        guardado.PlantaEn(Cambio.AddDays(1)).ShouldBeNull();
        guardado.PlantaEn(DespuesDelCambio).ShouldBe(1);
        (await AsignacionesAsync(trabajador.Id)).Single().FechaFin.ShouldBe(Cambio);
    }

    [Fact]
    public async Task Salida_nocturna_en_la_fecha_del_traslado_sigue_en_la_jornada_de_inicio()
    {
        var trabajador = CrearTrabajador("41300327", Inicio, PlantaUno);
        AsignarCuadrilla(trabajador);
        var traslado = DateOnly.FromDateTime(DateTime.Today);
        var jornada = traslado.AddDays(-1);
        var periodo = new Periodo { Codigo = "C1C-NOC", Nombre = "Cruce", FechaInicio = jornada, FechaFin = traslado };
        contexto.Periodos.Add(periodo);
        trabajador.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            EquipoId = 10, IdMarcador = "527", FechaInicio = Inicio
        });
        var version = await contexto.VersionesTurno.AsNoTracking().SingleAsync(v =>
            v.TurnoId == 2 && v.FechaInicio <= jornada && (v.FechaFin == null || v.FechaFin >= jornada));
        var entrada = jornada.ToDateTime(version.HoraInicio);
        var salida = traslado.ToDateTime(version.HoraFin);
        var carga = new ImportacionMarcador
        {
            EquipoId = 10, NombreArchivo = "c1c.txt", HashContenido = new string('b', 64),
            CargadoPorUsuario = "tester", FechaCarga = salida, FilasLeidas = 2, FilasInsertadas = 2
        };
        contexto.Importaciones.Add(carga);
        await contexto.SaveChangesAsync();
        contexto.AddRange(
            new MarcacionCruda { EquipoId = 10, IdMarcador = "527", FechaHora = entrada, ImportacionId = carga.Id },
            new MarcacionCruda { EquipoId = 10, IdMarcador = "527", FechaHora = salida, ImportacionId = carga.Id });
        await contexto.SaveChangesAsync();
        await new ServicioCuadrillas(contexto, new AlcanceSinRestriccion()).ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = cuadrillaId, Desde = jornada, Tramos = [new TramoProgramadoRequest { TurnoId = 2, Dias = 2 }]
        }, "tester");
        await Servicio().ActualizarAsync(Ficha(trabajador, 1), "tester");

        var tareo = new ServicioCalculoTareo(
            contexto, new AlcanceSinRestriccion(), CoberturaDePrueba.TodoCargado(), NullLogger<ServicioCalculoTareo>.Instance);
        await tareo.RecalcularPeriodoAsync(periodo.Id, "tester");
        var dias = await contexto.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == trabajador.Id && t.PeriodoId == periodo.Id).ToListAsync();
        dias.Single(t => t.Fecha == jornada).SalidaReal.ShouldBe(salida);
        dias.Single(t => t.Fecha == traslado).EntradaReal.ShouldBeNull();
    }

    private ServicioTrabajadores Servicio()
    {
        var alcance = new AlcanceSinRestriccion();
        return new ServicioTrabajadores(
            new TrabajadorRepository(contexto), new ConsultaTrabajadores(contexto, alcance),
            new ConsultaCatalogos(contexto, alcance), alcance, new ServicioMarcadores(contexto),
            new ServicioPeriodos(contexto));
    }

    private AsignarCuadrillaRequest Sumar(DateOnly desde, params long[] ids) => new()
    {
        CuadrillaId = cuadrillaId, Desde = desde, TrabajadorIds = ids
    };

    private Task<List<AsignacionTurno>> AsignacionesAsync(long id) =>
        contexto.AsignacionesTurno.AsNoTracking().Where(a => a.TrabajadorId == id)
            .OrderBy(a => a.FechaInicio).ToListAsync();

    private static GuardarTrabajadorRequest Ficha(Trabajador trabajador, long planta) => new()
    {
        Id = trabajador.Id, TipoDocumentoId = trabajador.TipoDocumentoId, NumeroDocumento = trabajador.NumeroDocumento,
        ApellidoPaterno = trabajador.ApellidoPaterno, ApellidoMaterno = trabajador.ApellidoMaterno,
        Nombres = trabajador.Nombres, Sexo = trabajador.Sexo, EmpresaId = trabajador.EmpresaId, PlantaId = planta,
        FechaIngreso = trabajador.FechaIngreso, PuestoId = trabajador.PuestoId, TipoPlanilla = trabajador.TipoPlanilla
    };

    private Trabajador CrearTrabajador(string documento, DateOnly ingreso, long plantaId)
    {
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1,
            NumeroDocumento = documento,
            ApellidoPaterno = "HISTORICO",
            ApellidoMaterno = "CUADRILLA",
            Nombres = documento,
            Sexo = Sexo.Femenino,
            EmpresaId = EmpresaId,
            TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = plantaId,
            PuestoId = PuestoId,
            FechaIngreso = ingreso,
            CreadoPor = "tester"
        };
        trabajador.AbrirVinculo("tester");
        contexto.Trabajadores.Add(trabajador);
        return trabajador;
    }

    private void AsignarCuadrilla(Trabajador trabajador) =>
        trabajador.AsignacionesTurno.Add(new AsignacionTurno
        {
            CuadrillaId = cuadrillaId,
            FechaInicio = Inicio,
            CreadoPor = "tester"
        });
}
