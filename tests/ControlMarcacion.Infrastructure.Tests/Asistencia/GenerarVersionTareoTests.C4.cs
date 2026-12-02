using ClosedXML.Excel;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Justificaciones.Dto;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Justificaciones;
using ControlMarcacion.Domain.Normativa;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Domain.Reportes;
using ControlMarcacion.Domain.Solicitudes;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

public sealed partial class GenerarVersionTareoTests
{
    [Theory]
    [InlineData(false, 180, 276)]
    [InlineData(true, 135, 321)]
    public async Task C4_plantilla_versiones_jornada_nocturna_e_incidencias_llegan_al_tareo_y_reportes(
        bool conVentanaRefrigerio, int extra35, int extra100)
    {
        var (persona, grupo, servicio) = await CuadrillaC4Async(D(10, 19));
        if (conVentanaRefrigerio)
        {
            var noche = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _noc && v.FechaFin == null);
            noche.HoraInicioRefrigerio = new TimeOnly(21, 30);
            noche.HoraFinRefrigerio = new TimeOnly(22, 15);
            await _contexto.SaveChangesAsync();
        }
        await servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = grupo, Desde = D(10, 19), Modalidad = ModalidadProgramacionCuadrilla.Automatica,
            PlantillaSemanal = new PlantillaSemanalCuadrillaRequest(_diu, _noc, DayOfWeek.Sunday)
        }, "coordinador");
        await MarcarAsync(persona, H(10, 27, 7, 0), H(10, 27, 17, 22),
            H(11, 14, 19, 0), H(11, 15, 5, 21), H(11, 16, 7, 12), H(11, 16, 17, 21));
        await RecalcularAsync(_octubre);
        await RecalcularAsync(_noviembre);

        var dias = await DiasC4Async(persona);
        var anterior = dias[D(10, 27)];
        anterior.TurnoId.ShouldBe(_diu);
        anterior.MinutosOrdinarios.ShouldBe(622);
        var versionAnterior = ContextoProgramacionTareo.Leer(anterior.ContextoProgramacionJson)!.Propio.VersionId;
        versionAnterior.ShouldBe(1L);
        dias[D(11, 2)].TurnoId.ShouldBe(_noc);
        dias[D(11, 9)].TurnoId.ShouldBe(_noc);
        var sabado = dias[D(11, 14)];
        sabado.EntradaReal.ShouldBe(H(11, 14, 19, 0));
        sabado.SalidaReal.ShouldBe(H(11, 15, 5, 21));
        sabado.MinutosTrabajados.ShouldBe(576);
        sabado.MinutosOrdinarios.ShouldBe(0);
        sabado.MinutosExtra25.ShouldBe(120);
        sabado.MinutosExtra35.ShouldBe(extra35);
        var domingo = dias[D(11, 15)];
        domingo.EsDescansoProgramado.ShouldBeTrue();
        domingo.Estado.ShouldBe(EstadoTareo.Descanso);
        domingo.MinutosTrabajados.ShouldBe(0);
        domingo.EntradaReal.ShouldBeNull();
        var lunes = dias[D(11, 16)];
        lunes.TurnoId.ShouldBe(_diu);
        ContextoProgramacionTareo.Leer(lunes.ContextoProgramacionJson)!.Propio.VersionId.ShouldBe(6L);
        lunes.MinutosOrdinarios.ShouldBe(564);
        lunes.MinutosTardanza.ShouldBe(12);
        dias[D(11, 17)].Estado.ShouldBe(EstadoTareo.Falta);

        var justificaciones = new ServicioJustificaciones(_contexto, new AlcanceSinRestriccion());
        var movilidad = await justificaciones.CrearManualAsync(new CrearJustificacionManualRequest
        {
            TrabajadorId = persona, Fecha = D(11, 16), Tipo = TipoJustificacion.Tardanza,
            MinutosJustificados = 7, Motivo = "Demora de movilidad acreditada"
        }, "solicitante");
        var ausencia = await justificaciones.CrearManualAsync(new CrearJustificacionManualRequest
        {
            TrabajadorId = persona, Fecha = D(11, 17), Tipo = TipoJustificacion.Ausencia,
            TipoAusenciaId = 4, Motivo = "Licencia autorizada sin goce"
        }, "solicitante");
        await justificaciones.ResolverAsync(movilidad, true, "Sustento verificado", "coordinador");
        await justificaciones.ResolverAsync(ausencia, true, "Sustento verificado", "coordinador");

        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var filtro = FiltroC4(_noviembre);
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.Desactualizado.ShouldBeTrue();
        await RecalcularAsync(_noviembre);
        dias = await DiasC4Async(persona);
        dias[D(11, 16)].MinutosTardanza.ShouldBe(5);
        dias[D(11, 16)].JustificacionId.ShouldBe(movilidad);
        dias[D(11, 17)].Estado.ShouldBe(EstadoTareo.AusenciaJustificada);
        dias[D(11, 17)].JustificacionId.ShouldBe(ausencia);
        dias[D(11, 18)].Estado.ShouldBe(EstadoTareo.Falta);

        var resumen = (await reportes.ResumenTareoAsync(filtro)).ShouldHaveSingleItem();
        resumen.DiasAusenciaJustificada.ShouldBe(1);
        resumen.MinutosTardanzaAcumulados.ShouldBe(5);
        resumen.MinutosExtra25.ShouldBe(120);
        resumen.MinutosExtra35.ShouldBe(extra35);
        var liquidacion = (await _calculo.LiquidarPeriodoAsync(_noviembre))!;
        liquidacion.Conceptos.Single(c => c.Concepto == ConceptoSobretasa.DescansoSemanalTrabajado)
            .Minutos.ShouldBe(extra100);
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task C4_mismo_turno_en_sabado_cambia_liquidacion_si_la_excepcion_sale_del_regimen_rotativo()
    {
        var (persona, grupo, servicio) = await CuadrillaC4Async(D(11, 16));
        var configuracion = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _noc && v.FechaFin == null);
        configuracion.DiasAplicables = DiasSemana.Todos;
        await _contexto.SaveChangesAsync();
        await servicio.ProgramarAsync(RotacionC4(grupo, D(11, 16), _noc), "coordinador");
        var sabado = D(11, 21);
        await MarcarAsync(persona, H(11, 21, 19, 0), H(11, 22, 5, 21));
        await RecalcularAsync(_noviembre);
        (await DiasC4Async(persona))[sabado].MinutosOrdinarios.ShouldBe(576);
        var filtro = FiltroC4(_noviembre);
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.EstaAlDia.ShouldBeTrue();

        // Emula una excepción autorizada aún pendiente de recálculo, como puede leerla F5.
        var vinculo = await _contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == persona);
        _contexto.ExcepcionesTurno.Add(new ExcepcionTurno
        {
            TrabajadorId = persona, PeriodoLaboralId = vinculo.Id, PlantaId = PlantaP01,
            FechaInicio = sabado, FechaFin = sabado, TurnoId = _noc, AutorizadoPorUsuario = "coordinador",
            AutorizadoEn = DateTime.UtcNow, MotivoAutorizacion = "Cobertura nocturna", CreadoPor = "prueba"
        });
        await _contexto.SaveChangesAsync();

        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.Desactualizado.ShouldBeTrue();
        (await _calculo.DetectarAfectadosAsync(_noviembre)).Dias.ShouldContain(d => d.Fecha == sabado && d.TurnoVigente == _noc);
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync(_noviembre))).Message.ShouldContain("no está al día");
        await RecalcularAsync(_noviembre);
        var resultado = (await DiasC4Async(persona))[sabado];
        resultado.TurnoId.ShouldBe(_noc);
        resultado.MinutosOrdinarios.ShouldBe(0);
        resultado.MinutosExtra25.ShouldBe(120);
        resultado.MinutosExtra35.ShouldBe(180);
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.EstaAlDia.ShouldBeTrue();
    }

    [Fact]
    public async Task C4_sustitucion_recalcula_solo_cambios_efectivos_y_preserva_excepcion_y_fase()
    {
        var ancla = D(11, 16);
        var (persona, grupo, servicio) = await CuadrillaC4Async(ancla);
        await servicio.ProgramarAsync(RotacionC4(grupo, ancla, _noc), "coordinador");
        await servicio.ProgramarAsync(RotacionC4(grupo, D(11, 23), _diu), "coordinador");
        var solicitudes = new ServicioSolicitudes(_contexto, new AlcanceSinRestriccion());
        var solicitud = await solicitudes.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = persona, FechaEfectiva = D(11, 26), TurnoId = _noc, Motivo = "Cobertura nocturna individual"
        }, "solicitante");
        await solicitudes.ResolverCambioTurnoAsync(solicitud, true, null, "coordinador");
        await servicio.ProgramarAsync(RotacionC4(grupo, D(11, 23), _noc, D(11, 27)), "coordinador");
        await MarcarAsync(persona, H(11, 23, 19, 0), H(11, 24, 5, 21), H(11, 24, 19, 0), H(11, 25, 5, 21),
            H(11, 25, 7, 0), H(11, 25, 17, 21), H(11, 26, 19, 0), H(11, 27, 5, 21),
            H(11, 27, 7, 0), H(11, 27, 17, 21));
        await RecalcularAsync(_noviembre);
        var antes = await DiasC4Async(persona);
        antes[D(11, 20)].TurnoId.ShouldBe(_noc);
        antes[D(11, 25)].TurnoId.ShouldBe(_noc);
        await servicio.SustituirTemporalAsync(RotacionC4(grupo, D(11, 25), _diu, D(11, 28)), true, "coordinador");

        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var filtro = FiltroC4(_noviembre);
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.Desactualizado.ShouldBeTrue();
        var afectados = (await _calculo.DetectarAfectadosAsync(_noviembre)).Dias;
        afectados.ShouldContain(d => d.Fecha == D(11, 25) && d.TurnoVigente == _diu);
        afectados.ShouldContain(d => d.Fecha == D(11, 27) && d.TurnoVigente == _diu);
        afectados.ShouldNotContain(d => d.Fecha == D(11, 23));
        afectados.ShouldNotContain(d => d.Fecha == D(11, 26) && !d.PorContinuidadNocturna);
        afectados.ShouldContain(d => d.Fecha == D(11, 28) && d.PorContinuidadNocturna
            && d.TurnoCalculado == _diu && d.TurnoVigente == _diu);
        await RecalcularAsync(_noviembre);
        var despues = await DiasC4Async(persona);
        despues[D(11, 23)].SalidaReal.ShouldBe(antes[D(11, 23)].SalidaReal);
        despues[D(11, 24)].SalidaReal.ShouldBe(H(11, 25, 5, 21));
        despues[D(11, 25)].EntradaReal.ShouldBe(H(11, 25, 7, 0));
        despues[D(11, 25)].MinutosOrdinarios.ShouldBe(576);
        despues[D(11, 26)].TurnoId.ShouldBe(_noc);
        despues[D(11, 26)].SalidaReal.ShouldBe(H(11, 27, 5, 21));
        despues[D(11, 27)].EntradaReal.ShouldBe(H(11, 27, 7, 0));
        despues[D(11, 27)].MinutosOrdinarios.ShouldBe(576);
        despues[D(11, 29)].EsDescansoProgramado.ShouldBeTrue();
        var retorno = ContextoProgramacionTareo.Leer(despues[D(11, 30)].ContextoProgramacionJson)!.Propio;
        retorno.TurnoId.ShouldBe(_diu);
        var faseHabitual = ContextoProgramacionTareo.Leer(antes[D(11, 30)].ContextoProgramacionJson)!.Propio;
        faseHabitual.DiaDentroDelTramo.ShouldBe(0);
        retorno.DiaDentroDelTramo.ShouldBe(faseHabitual.DiaDentroDelTramo);
        (await reportes.ObtenerMetadatosAsync(filtro, "coordinador")).Calculo.EstaAlDia.ShouldBeTrue();
    }

    private async Task<(long Persona, long Grupo, ServicioCuadrillas Servicio)> CuadrillaC4Async(DateOnly desde)
    {
        var trabajador = await TrabajadorAsync(PlantaP01, true);
        var servicio = new ServicioCuadrillas(_contexto, new AlcanceSinRestriccion());
        var id = await servicio.GuardarAsync(new GuardarCuadrillaRequest
            { PlantaId = PlantaP01, Codigo = "C4", Nombre = "Cuadrilla de validación" }, "coordinador");
        _contexto.AsignacionesTurno.Add(new AsignacionTurno { TrabajadorId = trabajador.Id, CuadrillaId = id, FechaInicio = desde });
        await _contexto.SaveChangesAsync();
        return (trabajador.Id, id, servicio);
    }

    [Fact]
    public async Task C4_finita_expira_sin_repetirse_y_su_ultima_jornada_conserva_salida_D_mas_uno()
    {
        var (persona, grupo, servicio) = await CuadrillaC4Async(D(11, 18));
        await servicio.ProgramarAsync(new ProgramarCuadrillaRequest
        {
            CuadrillaId = grupo, Desde = D(11, 18), Modalidad = ModalidadProgramacionCuadrilla.Finita,
            Tramos = [new TramoProgramadoRequest { TurnoId = _diu, Dias = 1 },
                new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 },
                new TramoProgramadoRequest { TurnoId = _noc, Dias = 1 }]
        }, "coordinador");
        await MarcarAsync(persona, H(11, 18, 7, 0), H(11, 18, 17, 21), H(11, 20, 19, 0), H(11, 21, 5, 21));
        await RecalcularAsync(_noviembre);
        var dias = await DiasC4Async(persona);
        dias[D(11, 18)].MinutosOrdinarios.ShouldBe(576);
        dias[D(11, 19)].EsDescansoProgramado.ShouldBeTrue();
        dias[D(11, 20)].MinutosOrdinarios.ShouldBe(576);
        dias[D(11, 20)].SalidaReal.ShouldBe(H(11, 21, 5, 21));
        dias[D(11, 21)].TurnoId.ShouldBeNull();
        dias[D(11, 21)].EntradaReal.ShouldBeNull();
        dias[D(11, 23)].TurnoId.ShouldBeNull();
    }

    [Theory]
    [InlineData(11, false, 180, 276, 7L)]
    [InlineData(11, true, 135, 321, 7L)]
    [InlineData(10, false, 180, 322, 2L)]
    public async Task C4_tareo_final_proyecta_HE100_de_sabado_nocturno(int mes, bool conVentana, int extra35, int extra100,
        long versionEsperada)
    {
        if (conVentana)
        {
            var versionNoc = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _noc && v.FechaFin == null);
            versionNoc.HoraInicioRefrigerio = new TimeOnly(21, 30);
            versionNoc.HoraFinRefrigerio = new TimeOnly(22, 15);
            await _contexto.SaveChangesAsync();
        }
        var historico = mes == 10;
        var periodo = historico ? _octubre : _noviembre;
        var fecha = D(mes, historico ? 31 : 21);
        var domingo = fecha.AddDays(1);
        var salida = domingo.ToDateTime(new TimeOnly(5, historico ? 22 : 21));
        var persona = await PrepararSabadoHe100Async(fecha, periodo, salida);
        if (historico)
        {
            await RecalcularAsync(_noviembre);
        }
        var dias = await DiasC4Async(persona);
        var sabado = dias[fecha];
        sabado.TurnoId.ShouldBe(_noc);
        ContextoProgramacionTareo.Leer(sabado.ContextoProgramacionJson)!.Propio.VersionId.ShouldBe(versionEsperada);
        sabado.EntradaReal.ShouldBe(fecha.ToDateTime(new TimeOnly(19, 0)));
        sabado.SalidaReal.ShouldBe(salida);
        sabado.MinutosTrabajados.ShouldBe(historico ? 622 : 576);
        sabado.MinutosOrdinarios.ShouldBe(0);
        dias[domingo].EsDescansoProgramado.ShouldBeTrue();
        dias[domingo].EntradaReal.ShouldBeNull();
        var conceptos = (await _calculo.LiquidarPeriodoAsync(periodo))!.Conceptos;
        conceptos.Single(c => c.Concepto == ConceptoSobretasa.HoraExtraPrimerasDos).Minutos.ShouldBe(120);
        conceptos.Single(c => c.Concepto == ConceptoSobretasa.HoraExtraAdicionales).Minutos.ShouldBe(extra35);
        conceptos.Single(c => c.Concepto == ConceptoSobretasa.DescansoSemanalTrabajado).Minutos.ShouldBe(extra100);

        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var filtro = FiltroC4(periodo);
        var final = await reportes.TareoFinalAsync(filtro);
        var fila = final.Tareo.ShouldHaveSingleItem();
        (fila.MinutosExtra25, fila.MinutosExtra35, fila.MinutosNoLaborable, fila.MinutosNoLaborableNocturnos)
            .ShouldBe((120, extra35, extra100, extra100));
        var esperado = (2m, FilaTareoFinalDto.MinutosAHoras(extra35), FilaTareoFinalDto.MinutosAHoras(extra100));
        var metadatos = await reportes.ObtenerMetadatosAsync(filtro, "coordinador");
        var vivo = new ExportadorReportesExcel().ExportarTareoFinal(metadatos, final);
        HorasExportadasHe100(vivo, "AE7", "AF7", "AG7", "AL7").ShouldBe((esperado.Item1, esperado.Item2, esperado.Item3, esperado.Item3));

        var version = await GenerarAsync(periodo);
        var exportado = await Exportacion().ExportarVersionAsync(version.Id, "coordinador");
        HorasExportadasHe100(exportado.Contenido, "AE7", "AF7", "AG7", "AL7")
            .ShouldBe((esperado.Item1, esperado.Item2, esperado.Item3, esperado.Item3));
        await RecalcularAsync(periodo);
        (await GenerarOReutilizarAsync(periodo)).Version.Id.ShouldBe(version.Id);
        (await _versiones.VerificarIntegridadAsync(version.Id)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C4_HE100_conserva_version_legada_y_solo_corrige_abiertos(bool cerrado)
    {
        await PrepararSabadoHe100Async(D(11, 21), _noviembre, H(11, 22, 5, 21));
        await using var semilla = NuevoContexto(new SellarComoVersionLegada());
        var servicioLegado = new ServicioVersionesTareo(semilla, new AlcanceSinRestriccion());
        var creada = await servicioLegado.GenerarVersionAsync(Pedido(PlantaP01, _noviembre), "coordinador");
        if (cerrado)
        {
            var periodo = await _contexto.Periodos.SingleAsync(p => p.Id == _noviembre);
            periodo.Estado = EstadoPeriodo.Cerrado;
        }
        await _contexto.SaveChangesAsync();

        var resultado = await GenerarOReutilizarAsync(_noviembre, "Corrección proyección HE100");
        resultado.Version.Numero.ShouldBe(cerrado ? 1 : 2);
        resultado.Version.HuellaContenido.ShouldBe(creada.HuellaContenido);
        if (cerrado)
        {
            resultado.Version.Id.ShouldBe(creada.Id);
            await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync(_noviembre));
        }
        var archivo = await Exportacion().ExportarVersionAsync(resultado.Version.Id, "coordinador");
        var he100 = cerrado ? 0m : 4.60m;
        HorasExportadasHe100(archivo.Contenido, "AE7", "AF7", "AG7", "AL7").ShouldBe((2m, 3m, he100, he100));
        var anterior = await Exportacion().ExportarVersionAsync(creada.Id, "coordinador");
        HorasExportadasHe100(anterior.Contenido, "AE7", "AF7", "AG7", "AL7").ShouldBe((2m, 3m, 0m, 0m));
        (await LeerAsync(creada.Id)).HuellaSnapshot.ShouldBe(creada.HuellaSnapshot);
    }

    [Fact]
    public async Task C4_cierre_integral_concilia_regimen_marcas_HE100_y_versiones_selladas()
    {
        var inicio = D(11, 16);
        var sabado = D(11, 21);
        var lunes = D(11, 23);
        var martes = D(11, 24);
        var (persona, grupo, cuadrillas) = await CuadrillaC4Async(inicio);
        var versionNoc = await _contexto.VersionesTurno.SingleAsync(v => v.TurnoId == _noc && v.FechaFin == null);
        versionNoc.DiasAplicables = DiasSemana.Todos;
        await _contexto.SaveChangesAsync();
        await cuadrillas.ProgramarAsync(RotacionC4(grupo, inicio, _noc), "coordinador");
        await MarcarAsync(persona, H(11, 21, 19, 0), H(11, 22, 5, 21), H(11, 23, 19, 0), H(11, 24, 5, 21),
            H(11, 24, 7, 0), H(11, 24, 17, 21));
        await RecalcularAsync(_noviembre);

        var v1 = await GenerarAsync(_noviembre);
        (await LeerAsync(v1.Id)).Dias.Single(d => d.Fecha == sabado).MinutosOrdinarios.ShouldBe(576);
        var xlsxV1 = await Exportacion().ExportarVersionAsync(v1.Id, "coordinador");
        var cifrasV1 = HorasExportadasHe100(xlsxV1.Contenido, "AE7", "AF7", "AG7", "AL7");
        cifrasV1.Item3.ShouldBe(0m);

        // Estado autorizado que puede quedar tras cambios de la programación colectiva.
        var vinculo = await _contexto.PeriodosLaborales.SingleAsync(p => p.TrabajadorId == persona);
        _contexto.ExcepcionesTurno.Add(new ExcepcionTurno
        {
            TrabajadorId = persona, PeriodoLaboralId = vinculo.Id, PlantaId = PlantaP01,
            FechaInicio = sabado, FechaFin = sabado, TurnoId = _noc, AutorizadoPorUsuario = "coordinador",
            AutorizadoEn = DateTime.UtcNow, MotivoAutorizacion = "Cobertura nocturna", CreadoPor = "prueba"
        });
        await _contexto.SaveChangesAsync();
        await cuadrillas.ProgramarAsync(RotacionC4(grupo, martes, _diu), "coordinador");

        var afectados = (await _calculo.DetectarAfectadosAsync(_noviembre)).Dias;
        afectados.ShouldContain(d => d.Fecha == sabado && d.TurnoCalculado == _noc && d.TurnoVigente == _noc);
        afectados.ShouldContain(d => d.Fecha == martes && d.TurnoVigente == _diu);
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarAsync(_noviembre))).Message.ShouldContain("no está al día");
        await RecalcularAsync(_noviembre);

        var dias = await DiasC4Async(persona);
        (dias[sabado].MinutosTrabajados, dias[sabado].MinutosOrdinarios,
            dias[sabado].MinutosExtra25, dias[sabado].MinutosExtra35).ShouldBe((576, 0, 120, 180));
        dias[sabado].SalidaReal.ShouldBe(H(11, 22, 5, 21));
        dias[sabado.AddDays(1)].EntradaReal.ShouldBeNull();
        dias[lunes].SalidaReal.ShouldBe(H(11, 24, 5, 21));
        dias[martes].EntradaReal.ShouldBe(H(11, 24, 7, 0));
        (dias[lunes].MinutosOrdinarios, dias[martes].MinutosOrdinarios).ShouldBe((576, 576));

        var liquidacion = (await _calculo.LiquidarPeriodoAsync(_noviembre))!;
        var concepto100 = liquidacion.Conceptos.Single(c => c.Concepto == ConceptoSobretasa.DescansoSemanalTrabajado);
        concepto100.Minutos.ShouldBe(276);
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var filtro = FiltroC4(_noviembre);
        var metadatos = await reportes.ObtenerMetadatosAsync(filtro, "coordinador");
        metadatos.Calculo.EstaAlDia.ShouldBeTrue();
        var final = await reportes.TareoFinalAsync(filtro);
        var fila = final.Tareo.ShouldHaveSingleItem();
        (fila.MinutosOrdinarios, fila.MinutosExtra25, fila.MinutosExtra35, fila.MinutosNoLaborable)
            .ShouldBe((liquidacion.MinutosOrdinarios, 120, 180, concepto100.Minutos));
        var xlsx = new ExportadorReportesExcel().ExportarTareoFinal(metadatos, final);
        var cifras = HorasExportadasHe100(xlsx, "AE7", "AF7", "AG7", "AL7");
        cifras.ShouldBe((2m, 3m, 4.60m, 4.60m));

        var v2 = await GenerarAsync(_noviembre);
        v2.Numero.ShouldBe(2);
        v2.HuellaContenido.ShouldNotBe(v1.HuellaContenido);
        var periodo = await _contexto.Periodos.SingleAsync(p => p.Id == _noviembre);
        periodo.Estado = EstadoPeriodo.Cerrado;
        await _contexto.SaveChangesAsync();
        (await GenerarOReutilizarAsync(_noviembre)).Version.Id.ShouldBe(v2.Id);
        foreach (var (version, esperadas) in new[] { (v1, cifrasV1), (v2, cifras) })
        {
            var guardada = await LeerAsync(version.Id);
            guardada.IntegridadVerificada().ShouldBeTrue();
            guardada.HuellaContenido.ShouldBe(version.HuellaContenido);
            guardada.HuellaSnapshot.ShouldBe(version.HuellaSnapshot);
            var archivo = await Exportacion().ExportarVersionAsync(version.Id, "coordinador");
            HorasExportadasHe100(archivo.Contenido, "AE7", "AF7", "AG7", "AL7").ShouldBe(esperadas);
        }
    }

    private sealed class SellarComoVersionLegada : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Reproduce el sello previo al cambio durante la primera inserción del fixture.
            foreach (var entrada in eventData.Context!.ChangeTracker.Entries<VersionTareo>().Where(e => e.State == EntityState.Added))
            {
                entrada.Property(v => v.VersionMotor).CurrentValue = ServicioVersionesTareo.VersionMotorNoVersionado;
                entrada.Property(v => v.HuellaSnapshot).CurrentValue = HuellaSnapshotVersion.De(entrada.Entity).Valor;
            }
            return ValueTask.FromResult(result);
        }
    }

    private async Task<long> PrepararSabadoHe100Async(DateOnly fecha, long periodo, DateTime salida)
    {
        var inicio = fecha.AddDays(-5);
        var (persona, grupo, servicio) = await CuadrillaC4Async(inicio);
        await servicio.ProgramarAsync(RotacionC4(grupo, inicio, _noc), "coordinador");
        await MarcarAsync(persona, fecha.ToDateTime(new TimeOnly(19, 0)), salida);
        await RecalcularAsync(periodo);
        return persona;
    }

    private static (decimal, decimal, decimal, decimal) HorasExportadasHe100(byte[] contenido,
        string he25, string he35, string he100, string he100Nocturnas)
    {
        using var libro = new XLWorkbook(new MemoryStream(contenido));
        var hoja = libro.Worksheet(1);
        return (hoja.Cell(he25).GetValue<decimal>(), hoja.Cell(he35).GetValue<decimal>(),
            hoja.Cell(he100).GetValue<decimal>(), hoja.Cell(he100Nocturnas).GetValue<decimal>());
    }

    private Task<Dictionary<DateOnly, TareoDiario>> DiasC4Async(long trabajadorId) => _contexto.TareosDiarios.AsNoTracking()
        .Where(t => t.TrabajadorId == trabajadorId).ToDictionaryAsync(t => t.Fecha);

    private static FiltroReporte FiltroC4(long periodo) => new()
        { PeriodoId = periodo, PlantaId = PlantaP01, Alcance = AlcanceReporte.Periodo };

    private static ProgramarCuadrillaRequest RotacionC4(long grupo, DateOnly desde, long turno, DateOnly? hasta = null) => new()
    {
        CuadrillaId = grupo, Desde = desde, Hasta = hasta, Modalidad = ModalidadProgramacionCuadrilla.Automatica,
        TipoVigencia = hasta is null ? TipoVigenciaProgramacionCuadrilla.Habitual : TipoVigenciaProgramacionCuadrilla.Temporal,
        Tramos = [new TramoProgramadoRequest { TurnoId = turno, Dias = 6 },
            new TramoProgramadoRequest { Tipo = TipoTramoRotacion.Descanso, Dias = 1 }]
    };
}
