using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Application.Reportes;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Reportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Acciones del flujo completo (cálculo, versión final, Excel de trabajo y Excel final) sobre el arnés, siempre a
/// través de los servicios registrados en producción y con el alcance de plantas del usuario que actúa.
/// </summary>
internal static class ArnesAcciones
{
    public static Task<ResultadoRecalculo> RecalcularAsync(
        this ArnesMultiPlanta arnes, long periodoId, IReadOnlyCollection<long>? comoPlantas = null) =>
        arnes.ComoAsync(comoPlantas, sp =>
            sp.GetRequiredService<IServicioCalculoTareo>().RecalcularPeriodoAsync(periodoId, ArnesMultiPlanta.Usuario));

    public static Task<TareoDiario> DiaAsync(this ArnesMultiPlanta arnes, long trabajadorId, DateOnly fecha) =>
        arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .SingleAsync(t => t.TrabajadorId == trabajadorId && t.Fecha == fecha));

    public static Task<List<TareoDiario>> DiasAsync(this ArnesMultiPlanta arnes, long trabajadorId, long? periodoId = null) =>
        arnes.LeerAsync(c => c.TareosDiarios.AsNoTracking()
            .Where(t => t.TrabajadorId == trabajadorId && (periodoId == null || t.PeriodoId == periodoId))
            .OrderBy(t => t.Fecha).ToListAsync());

    /// <summary>La versión del horario del turno que rige en una fecha: lo que el cálculo debe haber leído del catálogo.</summary>
    public static Task<VersionTurno> VersionDeTurnoAsync(this ArnesMultiPlanta arnes, long turnoId, DateOnly fecha) =>
        arnes.LeerAsync(c => c.VersionesTurno.AsNoTracking().SingleAsync(v =>
            v.TurnoId == turnoId && v.Activo && v.FechaInicio <= fecha && (v.FechaFin == null || v.FechaFin >= fecha)));

    public static Task<VersionTareoResumen> GenerarVersionAsync(
        this ArnesMultiPlanta arnes, long plantaId, long periodoId, string motivo,
        IReadOnlyCollection<long>? comoPlantas = null) =>
        arnes.ComoAsync(comoPlantas, sp => sp.GetRequiredService<IServicioVersionesTareo>().GenerarVersionAsync(
            new GenerarVersionTareoRequest { PlantaId = plantaId, PeriodoId = periodoId, Motivo = motivo },
            ArnesMultiPlanta.Usuario));

    public static Task<bool> IntegridadAsync(this ArnesMultiPlanta arnes, long versionId) =>
        arnes.ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioVersionesTareo>().VerificarIntegridadAsync(versionId));

    public static Task<IReadOnlyList<VersionTareoResumen>> VersionesAsync(
        this ArnesMultiPlanta arnes, long plantaId, long periodoId, IReadOnlyCollection<long>? comoPlantas = null) =>
        arnes.ComoAsync(comoPlantas, sp =>
            sp.GetRequiredService<IServicioVersionesTareo>().ListarAsync(plantaId, periodoId));

    /// <summary>Excel final: la exportación de una versión congelada (cuatro hojas principales y trazabilidad).</summary>
    public static async Task<byte[]> ExcelFinalAsync(
        this ArnesMultiPlanta arnes, long versionId, IReadOnlyCollection<long>? comoPlantas = null) =>
        (await arnes.ComoAsync(comoPlantas, sp => sp.GetRequiredService<IServicioExportacionTareoHistorico>()
            .ExportarVersionAsync(versionId, ArnesMultiPlanta.Usuario))).Contenido;

    /// <summary>Excel de trabajo: el tareo vivo de la planta y el periodo, tal como lo entrega Reportes.</summary>
    public static async Task<(byte[] Libro, TareoFinalDto Tareo, MetadatosReporte Metadatos)> ExcelDeTrabajoAsync(
        this ArnesMultiPlanta arnes, long plantaId, long periodoId, IReadOnlyCollection<long>? comoPlantas = null) =>
        await arnes.ComoAsync(comoPlantas, async sp =>
        {
            var reportes = sp.GetRequiredService<IServicioReportes>();
            var filtro = new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodoId, PlantaId = plantaId };
            var metadatos = await reportes.ObtenerMetadatosAsync(filtro, ArnesMultiPlanta.Usuario);
            var tareo = await reportes.TareoFinalAsync(filtro);
            var libro = sp.GetRequiredService<IExportadorReportesExcel>().ExportarTareoFinal(metadatos, tareo);

            return (libro, tareo, metadatos);
        });

    public static Task<MetadatosReporte> MetadatosAsync(
        this ArnesMultiPlanta arnes, long plantaId, long periodoId, IReadOnlyCollection<long>? comoPlantas = null) =>
        arnes.ComoAsync(comoPlantas, sp => sp.GetRequiredService<IServicioReportes>().ObtenerMetadatosAsync(
            new FiltroReporte { Alcance = AlcanceReporte.Periodo, PeriodoId = periodoId, PlantaId = plantaId },
            ArnesMultiPlanta.Usuario));

    /// <summary>
    /// «Ancla de cobertura»: marcaciones diarias de un número que ningún trabajador tiene. Hacen que el aparato conste
    /// como cargado todos los días del rango, de modo que ningún día se lea como «archivo sin cargar» según la fecha
    /// en que se corra la prueba (la regla de cobertura mira «hoy»). No toca ningún tareo.
    /// </summary>
    public static Task CoberturaAsync(
        this ArnesMultiPlanta arnes, long plantaId, long equipoId, DateOnly desde, DateOnly hasta, int desfaseMinutos,
        IReadOnlyCollection<long>? comoPlantas = null)
    {
        var marcas = new List<(string, DateTime)>();

        for (var dia = desde; dia <= hasta; dia = dia.AddDays(1))
        {
            // Horas distintas por aparato: dos archivos con las mismas marcas al segundo se leerían como el mismo
            // archivo cargado en dos aparatos (regla de verificación de origen).
            marcas.Add(("9999", dia.ToDateTime(new TimeOnly(4, 10 + desfaseMinutos))));
            marcas.Add(("9999", dia.ToDateTime(new TimeOnly(23, 10 + desfaseMinutos))));
        }

        return arnes.ImportarAsync(plantaId, equipoId, marcas, comoPlantas);
    }
}
