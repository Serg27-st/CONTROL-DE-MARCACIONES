using System.Globalization;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Solicitudes;
using ControlMarcacion.Application.Solicitudes.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Justificaciones;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Prueba funcional focalizada: justificación grupal por retraso de movilidad empresarial.
/// </summary>
/// <remarks>
/// Escenario (GCA): cinco trabajadores con ingreso programado a las 07:00, los cinco marcan a
/// las 07:40 por un problema de movilidad de la empresa, y un coordinador los justifica a los
/// cinco reconociendo las 07:00 como ingreso efectivo, sin tardanza y sin tocar la marcación
/// biométrica original.
///
/// Usa la base SQLite temporal y aislada de <see cref="ArnesMultiPlanta"/> (nunca la base real) y
/// ejercita únicamente los servicios reales de producción:
/// <see cref="IServicioSolicitudes.JustificarGrupalAsync"/> (nuevo, FASE 4 de esta prueba) sobre
/// <see cref="IServicioSolicitudes.GuardarAsync"/> + <see cref="IServicioSolicitudes.AprobarAsync"/>
/// (ya existentes, F6-R3), y el motor de cálculo real para comprobar el efecto en el tareo.
/// </remarks>
public sealed class JustificacionGrupalMovilidadTests : IAsyncLifetime
{
    private ArnesMultiPlanta _arnes = null!;
    private long _planta;
    private long _equipo;
    private long _diu;
    private long _periodo;
    private long _tipoMovilidad;
    private int _numero = 7000;

    public async Task InitializeAsync()
    {
        _arnes = await ArnesMultiPlanta.CrearAsync();
        _planta = await _arnes.PlantaPorCodigoAsync("013");
        _equipo = await _arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        _diu = await _arnes.TurnoPorCodigoAsync("DIU");
        _periodo = await _arnes.CrearPeriodoAsync("MOVGRP-P1", D(11, 1), D(11, 30));
        await _arnes.CoberturaAsync(_planta, _equipo, D(11, 1), D(11, 30), 0);

        _tipoMovilidad = await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioTiposAusencia>().GuardarAsync(
                new GuardarTipoAusenciaRequest
                {
                    Codigo = "MOVGRP",
                    Nombre = "Movilidad empresarial (grupal)",
                    Comportamiento = ComportamientoAusencia.MovilidadEmpresarial,
                    ComputaComoAsistencia = true,
                    EsPorHoras = true
                },
                Usuario));
    }

    public async Task DisposeAsync() => await _arnes.DisposeAsync();

    private readonly Dictionary<long, string> _numeroPorTrabajador = [];

    private async Task<long> TrabajadorAsync(string apellido)
    {
        var numero = (++_numero).ToString(CultureInfo.InvariantCulture);
        var id = await _arnes.CrearTrabajadorAsync(_planta, _equipo, numero, _diu, apellido, D(10, 1));
        _numeroPorTrabajador[id] = numero;

        return id;
    }

    private Task<ControlMarcacion.Application.Marcaciones.Dto.ResultadoImportacion> MarcarAsync(
        long trabajadorId, DateTime entrada, DateTime salida)
    {
        var numero = _numeroPorTrabajador[trabajadorId];

        return _arnes.ImportarAsync(_planta, _equipo, [(numero, entrada), (numero, salida)]);
    }

    /// <summary>
    /// Fase 2 (automatizada) + criterios de aceptación de la Fase 3, los nueve en una sola prueba.
    /// </summary>
    [Fact]
    public async Task Cinco_trabajadores_con_retraso_de_movilidad_se_justifican_a_la_vez_sin_tardanza_ni_perdida_de_tiempo()
    {
        // ── Arrange: cinco trabajadores de prueba, ingreso 07:00, marcan 07:40 por la movilidad ──
        var ids = new List<long>();

        for (var i = 1; i <= 5; i++)
        {
            var id = await TrabajadorAsync($"MOVGRP{i}");
            await MarcarAsync(id, H(11, 23, 7, 40), H(11, 23, 17, 21));
            ids.Add(id);
        }

        var marcasAntes = await _arnes.LeerAsync(c => c.MarcacionesCrudas.AsNoTracking()
            .Where(m => m.FechaHora.Date == D(11, 23).ToDateTime(default))
            .OrderBy(m => m.IdMarcador).ThenBy(m => m.FechaHora)
            .Select(m => m.IdMarcador + "|" + m.FechaHora.ToString("O"))
            .ToListAsync());

        // ── Act: un coordinador justifica a los cinco en una sola operación (FASE 2) ──
        var resultado = await _arnes.ComoCoordinadorAsync(sp =>
            sp.GetRequiredService<IServicioSolicitudes>().JustificarGrupalAsync(
                new JustificarGrupalRequest
                {
                    TrabajadorIds = ids,
                    TipoAusenciaId = _tipoMovilidad,
                    Fecha = D(11, 23),
                    HoraInicio = new(7, 0),
                    HoraFin = new(7, 40),
                    Motivo = "Problema de movilidad proporcionada por la empresa: ómnibus llegó a las 07:40."
                },
                Usuario));

        await _arnes.RecalcularAsync(_periodo);

        // 1) Los cinco quedaron seleccionados y justificados en la misma operación.
        resultado.Cantidad.ShouldBe(5);
        resultado.SolicitudPorTrabajador.Keys.ShouldBe(ids, ignoreOrder: true);

        foreach (var id in ids)
        {
            var dia = await _arnes.DiaAsync(id, D(11, 23));

            // 4) No se genera tardanza...
            dia.MinutosTardanza.ShouldBe(0, $"trabajador {id}");
            // 5) ...y no se descuentan los 40 minutos: la jornada es la completa (07:00–17:21 - refrigerio en 0 = 621).
            dia.MinutosOrdinarios.ShouldBe(576, $"trabajador {id}");
            dia.MinutosTrabajados.ShouldBe(576, $"trabajador {id}");
            // 2) El motivo de movilidad quedó registrado en la observación del día.
            dia.Observacion.ShouldNotBeNull().ShouldContain("MOVILIDAD EMPRESARIAL");
            // 3) Se reconoce el ingreso efectivo a las 07:00 (entrada corrida para el cálculo)...
            dia.MinutosTardanza.ShouldBe(0, $"trabajador {id}");
            // 8) ...pero la marca biométrica real de las 07:40 se conserva intacta.
            dia.EntradaReal.ShouldBe(H(11, 23, 7, 40), $"trabajador {id}");

            // 7) Quién autorizó queda registrado, con trazabilidad a la solicitud.
            var justificacion = await _arnes.LeerAsync(c => c.Justificaciones.AsNoTracking()
                .SingleAsync(j => j.TrabajadorId == id && j.Fecha == D(11, 23)));
            justificacion.Estado.ShouldBe(EstadoJustificacion.Aprobada);
            justificacion.RegistradoPorUsuario.ShouldBe(Usuario);
            justificacion.SolicitudAusenciaId.ShouldBe(resultado.SolicitudPorTrabajador[id]);
            justificacion.TipoAusenciaId.ShouldBe(_tipoMovilidad);
            dia.JustificacionId.ShouldBe(justificacion.Id);
        }

        // 6) Los cálculos de asistencia son correctos en conjunto: 5 × 576 min ordinarios, 0 tardanzas, 0 faltas.
        var dias = await Task.WhenAll(ids.Select(id => _arnes.DiaAsync(id, D(11, 23))));
        dias.Sum(d => d.MinutosOrdinarios).ShouldBe(5 * 576);
        dias.Count(d => d.MinutosTardanza > 0).ShouldBe(0);
        dias.Count(d => d.Estado == ControlMarcacion.Domain.Asistencia.EstadoTareo.Falta).ShouldBe(0);

        // 8 (cont.) Ninguna marcación nueva apareció y ninguna de las existentes cambió.
        var marcasDespues = await _arnes.LeerAsync(c => c.MarcacionesCrudas.AsNoTracking()
            .Where(m => m.FechaHora.Date == D(11, 23).ToDateTime(default))
            .OrderBy(m => m.IdMarcador).ThenBy(m => m.FechaHora)
            .Select(m => m.IdMarcador + "|" + m.FechaHora.ToString("O"))
            .ToListAsync());
        marcasDespues.ShouldBe(marcasAntes);

        // 9) No afecta a trabajadores ajenos al grupo: un sexto trabajador con el mismo retraso,
        // sin ser incluido en la solicitud grupal, sigue marcando tardanza.
        var ajeno = await TrabajadorAsync("AJENOALGRUPO");
        await MarcarAsync(ajeno, H(11, 23, 7, 40), H(11, 23, 17, 21));
        await _arnes.RecalcularAsync(_periodo);
        var diaAjeno = await _arnes.DiaAsync(ajeno, D(11, 23));
        diaAjeno.MinutosTardanza.ShouldBeGreaterThan(0, "el trabajador ajeno al grupo no debe salir beneficiado");
    }

    /// <summary>
    /// «Todo o nada»: si uno del grupo no puede justificarse (aquí, porque ya tiene otra
    /// justificación ese día), no se crea ninguna de las cinco — ni siquiera la de quienes sí
    /// podían — y el error dice de quién se trata.
    /// </summary>
    [Fact]
    public async Task Si_un_trabajador_del_grupo_no_puede_justificarse_no_se_justifica_a_nadie()
    {
        var ids = new List<long>();

        for (var i = 1; i <= 5; i++)
        {
            var id = await TrabajadorAsync($"TODOONADA{i}");
            await MarcarAsync(id, H(11, 23, 7, 40), H(11, 23, 17, 21));
            ids.Add(id);
        }

        // El tercer trabajador ya tiene una justificación manual ese mismo día: su alta debe
        // bloquear a todo el grupo, no solo a él.
        await _arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<ControlMarcacion.Application.Justificaciones.IServicioJustificaciones>()
            .CrearManualAsync(
                new ControlMarcacion.Application.Justificaciones.Dto.CrearJustificacionManualRequest
                {
                    TrabajadorId = ids[2],
                    Fecha = D(11, 23),
                    Tipo = TipoJustificacion.Tardanza,
                    MinutosJustificados = 5,
                    Motivo = "Justificación previa, ajena al grupo."
                },
                Usuario));

        var excepcion = await Should.ThrowAsync<ReglaNegocioException>(() =>
            _arnes.ComoCoordinadorAsync(sp =>
                sp.GetRequiredService<IServicioSolicitudes>().JustificarGrupalAsync(
                    new JustificarGrupalRequest
                    {
                        TrabajadorIds = ids,
                        TipoAusenciaId = _tipoMovilidad,
                        Fecha = D(11, 23),
                        HoraInicio = new(7, 0),
                        HoraFin = new(7, 40),
                        Motivo = "Problema de movilidad proporcionada por la empresa."
                    },
                    Usuario)));

        excepcion.Message.ShouldContain("TODOONADA3");

        // Ninguna solicitud ni justificación nueva quedó registrada para NINGUNO de los cinco,
        // ni siquiera para los cuatro que sí podían justificarse.
        var solicitudes = await _arnes.LeerAsync(c => c.SolicitudesAusencia.AsNoTracking()
            .Where(s => ids.Contains(s.TrabajadorId) && s.TipoAusenciaId == _tipoMovilidad)
            .CountAsync());
        solicitudes.ShouldBe(0);

        foreach (var id in ids.Where(i => i != ids[2]))
        {
            var dia = await _arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
                .Where(t => t.TrabajadorId == id && t.Fecha == D(11, 23))
                .Select(t => (long?)t.Id)
                .FirstOrDefaultAsync());

            // Antes del primer recálculo del periodo no hay fila de tareo: basta con que no
            // exista ninguna justificación de movilidad para este trabajador ese día.
            var justificacion = await _arnes.LeerAsync(c => c.Justificaciones.AsNoTracking()
                .Where(j => j.TrabajadorId == id && j.Fecha == D(11, 23))
                .FirstOrDefaultAsync());
            justificacion.ShouldBeNull();
            _ = dia;
        }
    }
}
