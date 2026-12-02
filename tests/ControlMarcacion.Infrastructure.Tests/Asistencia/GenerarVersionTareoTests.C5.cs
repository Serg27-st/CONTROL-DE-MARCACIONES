using ClosedXML.Excel;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Normativa;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Reportes;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

public sealed partial class GenerarVersionTareoTests
{
    [Fact]
    public async Task C5_movilidad_Tumi_congela_tres_soles_por_trabajador_y_doce_en_total()
    {
        var personas = new List<ControlMarcacion.Domain.Personal.Trabajador>();
        for (var i = 0; i < 4; i++)
        {
            var persona = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
            personas.Add(persona);
            await MarcarAsync(persona.Id, H(11, 4 + i, 7, 0), H(11, 4 + i, 17, 30));
        }

        await RecalcularAsync(_noviembre);
        var filtro = FiltroC4(_noviembre);
        var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
        var actual = await reportes.TareoFinalAsync(filtro);
        actual.Tareo.ShouldAllBe(f => f.MontoMovilidad == 3m);
        actual.MontoMovilidadTotal.ShouldBe(12m);

        var version = await GenerarAsync(_noviembre);
        var congelada = await LeerAsync(version.Id);
        congelada.Trabajadores.ShouldAllBe(t => t.MontoMovilidad == 3m);
        congelada.MontoMovilidadTotal.ShouldBe(12m);
        congelada.IntegridadVerificada().ShouldBeTrue();

        var metadatos = await reportes.ObtenerMetadatosAsync(filtro, "coordinador");
        var trabajo = new ExportadorReportesExcel().ExportarTareoFinal(metadatos, actual);
        var historico = (await Exportacion().ExportarVersionAsync(version.Id, "coordinador")).Contenido;
        using var libroTrabajo = new XLWorkbook(new MemoryStream(trabajo));
        using var libroHistorico = new XLWorkbook(new MemoryStream(historico));
        libroHistorico.Worksheets.Select(h => h.Name).ShouldBe(libroTrabajo.Worksheets.Select(h => h.Name));
        for (var fila = 7; fila <= 10; fila++)
        {
            libroHistorico.Worksheet("Tareo").Cell(fila, 34).GetValue<decimal>().ShouldBe(3m);
            libroHistorico.Worksheet("Tareo").Cell(fila, 34).Value
                .ShouldBe(libroTrabajo.Worksheet("Tareo").Cell(fila, 34).Value);
        }
        libroHistorico.Worksheet("Tareo").Cell(11, 34).GetValue<decimal>().ShouldBe(12m);
        libroHistorico.Worksheet("Tareo").Cell(11, 34).Value
            .ShouldBe(libroTrabajo.Worksheet("Tareo").Cell(11, 34).Value);
    }

    [Fact]
    public async Task C5_cambio_de_tarifa_crea_nueva_version_sin_alterar_movilidad_ni_huellas_anteriores()
    {
        var persona = await TrabajadorAsync(PlantaP01, true, (_diu, D(7, 1), null));
        await MarcarAsync(persona.Id, H(11, 4, 7, 0), H(11, 4, 17, 30));
        await RecalcularAsync(_noviembre);

        var v1 = await GenerarAsync(_noviembre);
        var fotoV1 = await LeerAsync(v1.Id);
        CeldaOficial((await Exportacion().ExportarVersionAsync(v1.Id, "coordinador")).Contenido, "AH7")
            .ShouldBe(3m);

        var tarifa = await _contexto.ParametrosLegales.SingleAsync(p =>
            p.Tipo == TipoParametroLegal.ValorMovilidadDiaria && p.VigenteHasta == null);
        tarifa.Valor = 5m;
        await _contexto.SaveChangesAsync();

        var v2 = await GenerarAsync(_noviembre, motivo: "Cambio posterior de tarifa");
        v2.Numero.ShouldBe(2);
        v2.HuellaContenido.ShouldNotBe(v1.HuellaContenido);
        v2.HuellaSnapshot.ShouldNotBe(v1.HuellaSnapshot);
        CeldaOficial((await Exportacion().ExportarVersionAsync(v2.Id, "coordinador")).Contenido, "AH7")
            .ShouldBe(5m);

        var v1Despues = await LeerAsync(v1.Id);
        v1Despues.HuellaContenido.ShouldBe(fotoV1.HuellaContenido);
        v1Despues.HuellaSnapshot.ShouldBe(fotoV1.HuellaSnapshot);
        v1Despues.Trabajadores.ShouldHaveSingleItem().MontoMovilidad.ShouldBe(3m);
        v1Despues.MontoMovilidadTotal.ShouldBe(3m);
        v1Despues.IntegridadVerificada().ShouldBeTrue();
        (await LeerAsync(v2.Id)).IntegridadVerificada().ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C5_F5_distingue_programacion_ambigua_de_ausencia_legitima_de_horario(bool solapada)
    {
        var inicio = D(11, 16);
        var fecha = inicio.AddDays(1);
        var (persona, grupo, cuadrillas) = await CuadrillaC4Async(inicio);
        if (solapada)
        {
            await cuadrillas.ProgramarAsync(RotacionC4(grupo, inicio, _diu), "coordinador");
            // Dos ciclos activos distintos simulan un solape legado fuera del servicio C1.
            _contexto.ProgramacionesCuadrilla.Add(new ProgramacionCuadrilla
            {
                CuadrillaId = grupo, FechaInicio = fecha, FechaFin = fecha, FechaAncla = fecha,
                Tramos = [new TramoRotacion { Orden = 1, TurnoId = _noc, Dias = 1 }]
            });
            await _contexto.SaveChangesAsync();
        }

        await RecalcularAsync(_noviembre);
        var dia = (await DiasC4Async(persona))[fecha];
        dia.Estado.ShouldBe(EstadoTareo.SinHorario);
        ContextoProgramacionTareo.Leer(dia.ContextoProgramacionJson)!.Propio.Estado.ShouldBe(
            solapada ? EstadoProgramacionDiaria.ErrorConfiguracion : EstadoProgramacionDiaria.SinProgramacion);
        var detector = await _calculo.DetectarAfectadosAsync(_noviembre);
        detector.Hay.ShouldBeFalse();

        if (solapada)
        {
            (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarOReutilizarAsync(_noviembre)))
                .Message.ShouldContain("indeterminada");
            detector.VigenciaIndeterminada.ShouldBeTrue();
            var reportes = new ServicioReportes(_contexto, new AlcanceSinRestriccion());
            var meta = await reportes.ObtenerMetadatosAsync(FiltroC4(_noviembre), "coordinador");
            meta.Calculo.VigenciaIndeterminada.ShouldBeTrue();
            meta.Calculo.Advertencia!.ShouldContain("programación ambigua");
            (await Should.ThrowAsync<ReglaNegocioException>(() => new ServicioPeriodos(_contexto)
                .CerrarAsync(_noviembre, "coordinador"))).Message.ShouldContain("indeterminada");
            (await ContarAsync("version_tareo")).ShouldBe(0);
            (await _contexto.Periodos.AsNoTracking().SingleAsync(p => p.Id == _noviembre)).Estado.ShouldBe(EstadoPeriodo.Abierto);

            var legado = await _contexto.ProgramacionesCuadrilla.SingleAsync(p => p.CuadrillaId == grupo && p.FechaInicio == fecha);
            legado.Activo = false;
            await _contexto.SaveChangesAsync();
            (await _calculo.DetectarAfectadosAsync(_noviembre)).Hay.ShouldBeTrue();
            await RecalcularAsync(_noviembre);
        }
        else
        {
            detector.VigenciaIndeterminada.ShouldBeFalse();
        }

        (await GenerarAsync(_noviembre)).Numero.ShouldBe(1);
    }

    [Fact]
    public async Task C5_generar_no_reutiliza_tareo_indeterminado_pero_permite_descargar_la_version_sellada()
    {
        var sabado = D(11, 21);
        var persona = await PrepararSabadoHe100Async(sabado, _noviembre, H(11, 22, 5, 21));
        var v1 = await GenerarAsync(_noviembre);
        await _contexto.TareosDiarios.Where(t => t.TrabajadorId == persona && t.Fecha == sabado)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ContextoProgramacionJson, (string?)null));
        _contexto.ChangeTracker.Clear();
        var calculo = (await new ServicioReportes(_contexto, new AlcanceSinRestriccion())
            .ObtenerMetadatosAsync(FiltroC4(_noviembre), "coordinador")).Calculo;
        calculo.VigenciaIndeterminada.ShouldBeTrue();
        calculo.Desactualizado.ShouldBeFalse();
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarOReutilizarAsync(_noviembre)))
            .Message.ShouldContain("indeterminada");
        (await ContarAsync("version_tareo")).ShouldBe(1);

        var archivo = await Exportacion().ExportarVersionAsync(v1.Id, "coordinador");
        HorasExportadasHe100(archivo.Contenido, "AE7", "AF7", "AG7", "AL7").ShouldBe((2m, 3m, 4.60m, 4.60m));
        (await LeerAsync(v1.Id)).HuellaSnapshot.ShouldBe(v1.HuellaSnapshot);
        await RecalcularAsync(_noviembre);
        (await GenerarOReutilizarAsync(_noviembre)).Version.Id.ShouldBe(v1.Id);
    }

    [Fact]
    public async Task C5_sustitucion_parcial_con_excepcion_emite_v2_y_conserva_exportacion_v1()
    {
        var inicio = D(11, 16);
        var (persona, grupo, cuadrillas) = await CuadrillaC4Async(inicio);
        await cuadrillas.ProgramarAsync(RotacionC4(grupo, inicio, _diu), "coordinador");
        var alcance = new AlcanceSinRestriccion();
        var solicitudes = new ServicioSolicitudes(_contexto, alcance);
        var solicitud = await solicitudes.GuardarCambioTurnoAsync(new GuardarCambioTurnoRequest
        {
            TrabajadorId = persona, FechaEfectiva = D(11, 26), TurnoId = _noc, Motivo = "Cobertura nocturna individual"
        }, "solicitante");
        await solicitudes.ResolverCambioTurnoAsync(solicitud, true, "Autorización individual", "coordinador");
        await cuadrillas.ProgramarAsync(RotacionC4(grupo, D(11, 23), _noc, D(11, 27)), "coordinador");
        await MarcarAsync(persona, H(11, 23, 19, 0), H(11, 24, 5, 21), H(11, 24, 19, 0), H(11, 25, 5, 21),
            H(11, 25, 7, 0), H(11, 25, 17, 21),
            H(11, 26, 19, 0), H(11, 27, 5, 21), H(11, 27, 7, 0), H(11, 27, 17, 21));
        await RecalcularAsync(_noviembre);
        var v1 = await GenerarAsync(_noviembre);
        var excelV1 = await Exportacion().ExportarVersionAsync(v1.Id, "coordinador");
        var ordinariosV1 = CeldaOficial(excelV1.Contenido, "AD7");

        await cuadrillas.SustituirTemporalAsync(RotacionC4(grupo, D(11, 25), _diu, D(11, 28)), true, "coordinador");
        var afectados = (await _calculo.DetectarAfectadosAsync(_noviembre)).Dias;
        afectados.ShouldContain(d => d.Fecha == D(11, 25) && d.TurnoVigente == _diu);
        afectados.ShouldNotContain(d => d.Fecha == D(11, 26) && !d.PorContinuidadNocturna);
        (await Should.ThrowAsync<ReglaNegocioException>(() => GenerarOReutilizarAsync(_noviembre)))
            .Message.ShouldContain("no está al día");
        (await ContarAsync("version_tareo")).ShouldBe(1);

        await RecalcularAsync(_noviembre);
        var dias = await DiasC4Async(persona);
        var excepcion = ContextoProgramacionTareo.Leer(dias[D(11, 26)].ContextoProgramacionJson)!.Propio;
        excepcion.SolicitudOrigenId.ShouldBe(solicitud);
        excepcion.CuadrillaId.ShouldBe(grupo);
        dias[D(11, 26)].SalidaReal.ShouldBe(H(11, 27, 5, 21));
        dias[D(11, 27)].EntradaReal.ShouldBe(H(11, 27, 7, 0));
        dias[D(11, 29)].EsDescansoProgramado.ShouldBeTrue();
        var retorno = ContextoProgramacionTareo.Leer(dias[D(11, 30)].ContextoProgramacionJson)!.Propio;
        retorno.TurnoId.ShouldBe(_diu);
        retorno.DiaDentroDelTramo.ShouldBe(0);

        var reportes = new ServicioReportes(_contexto, alcance);
        var filtro = FiltroC4(_noviembre);
        var metadatos = await reportes.ObtenerMetadatosAsync(filtro, "coordinador");
        metadatos.Calculo.EstaAlDia.ShouldBeTrue();
        var final = await reportes.TareoFinalAsync(filtro);
        var total = (await _calculo.LiquidarPeriodoAsync(_noviembre))!.MinutosOrdinarios;
        total.ShouldBe(2880);
        final.Tareo.ShouldHaveSingleItem().MinutosOrdinarios.ShouldBe(total);
        CeldaOficial(new ExportadorReportesExcel().ExportarTareoFinal(metadatos, final), "AD7").ShouldBe(48m);

        var v2 = (await GenerarOReutilizarAsync(_noviembre, "Sustitución parcial autorizada")).Version;
        v2.Numero.ShouldBe(2);
        v2.Motivo.ShouldBe("Sustitución parcial autorizada");
        (await GenerarOReutilizarAsync(_noviembre)).Version.Id.ShouldBe(v2.Id);
        await new ServicioPeriodos(_contexto).CerrarAsync(_noviembre, "coordinador");
        var guardada = await LeerAsync(v1.Id);
        guardada.IntegridadVerificada().ShouldBeTrue();
        guardada.HuellaContenido.ShouldBe(v1.HuellaContenido);
        guardada.HuellaSnapshot.ShouldBe(v1.HuellaSnapshot);
        guardada.Trabajadores.ShouldHaveSingleItem().TrabajadorId.ShouldBe(persona);
        guardada.Dias.Single(d => d.Fecha == D(11, 25)).TurnoId.ShouldBe(_noc);
        var despuesV1 = await Exportacion().ExportarVersionAsync(v1.Id, "coordinador");
        var excelV2 = await Exportacion().ExportarVersionAsync(v2.Id, "coordinador");
        despuesV1.NombreArchivo.ShouldEndWith("_v1.xlsx");
        excelV2.NombreArchivo.ShouldEndWith("_v2.xlsx");
        CeldaOficial(despuesV1.Contenido, "AD7").ShouldBe(ordinariosV1);
        CeldaOficial(excelV2.Contenido, "AD7").ShouldBe(48m);
    }

    private static decimal CeldaOficial(byte[] contenido, string celda)
    {
        using var libro = new XLWorkbook(new MemoryStream(contenido));
        return libro.Worksheet(1).Cell(celda).GetValue<decimal>();
    }
}
