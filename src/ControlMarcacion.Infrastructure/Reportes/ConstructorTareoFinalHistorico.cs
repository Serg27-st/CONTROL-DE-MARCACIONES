using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Comun;

namespace ControlMarcacion.Infrastructure.Reportes;

/// <summary>
/// Arma el <see cref="TareoFinalDto"/> de una versión final a partir de lo congelado y de nada más (F5-B4).
/// </summary>
/// <remarks>
/// <para>
/// Es una función pura sobre <see cref="VersionTareo"/>: no recibe contexto de base de datos, así que no
/// puede consultar el padrón, el CECO, los turnos, las cuadrillas, las incidencias, las solicitudes ni los
/// parámetros vigentes. Reparte los días en las mismas columnas que el tareo final ordinario
/// (<c>ServicioReportes.ArmarFilasTareoAsync</c>) con el mismo criterio, para que las cifras de una versión
/// y las del tareo vivo que la originó coincidan celda a celda.
/// </para>
/// <para>
/// La movilidad sale del snapshot cuando existe; las versiones anteriores conservan esa celda vacía. Los
/// demás campos económicos no congelados mantienen el valor predeterminado y no se exportan. Nunca se
/// consultan parámetros vivos. El diagnóstico clínico tampoco existe en la versión.
/// </para>
/// <para>
/// Si lo congelado es incoherente (un día o un anexo de alguien que no está en el padrón de la versión) se
/// rechaza: no se inventan datos para completarlo.
/// </para>
/// </remarks>
internal static class ConstructorTareoFinalHistorico
{
    // Códigos del catálogo de tipos de ausencia tal como quedaron congelados en cada día. Son los mismos que
    // reparte el tareo final ordinario.
    private const string CodigoDescansoMedico = "DM";
    private const string CodigoVacaciones = "VAC";
    private const string CodigoLicenciaSinGoce = "LSG";
    private const string CodigoLicenciaConGoce = "LCG";
    private const string CodigoLicenciaPaternidad = "LPAT";
    private const string CodigoLicenciaMaternidad = "LMAT";
    private const string CodigoSubsidioEnfermedad = "SUBE";
    private const string CodigoPermiso = "PER";

    public static TareoFinalDto Construir(VersionTareo version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var padron = version.Trabajadores.OrderBy(t => t.Orden).ToList();
        var porId = padron.ToDictionary(t => t.TrabajadorId);

        var diasPorTrabajador = version.Dias.ToLookup(d => d.TrabajadorId);

        if (version.Dias.Any(d => !porId.ContainsKey(d.TrabajadorId))
            || version.Anexos.Any(a => !porId.ContainsKey(a.TrabajadorId)))
        {
            throw new ReglaNegocioException(
                $"La versión {version.Numero} tiene días o anexos de un trabajador que no consta en su padrón: no se exporta.");
        }

        var modo = HorasExtraCienTareoFinal.ModoDe(version.VersionMotor);
        var filas = padron.Select(t => FilaDe(t, diasPorTrabajador[t.TrabajadorId].ToList(), modo)).ToList();

        var (descansos, vacaciones, licencias) = Anexos(version, porId);

        return new TareoFinalDto(
            version.RazonSocial, version.NombreMes, version.FechaInicio, version.FechaFin,
            filas, descansos, vacaciones, licencias)
        {
            MontoMovilidadTotal = version.MontoMovilidadTotal
        };
    }

    private static FilaTareoFinalDto FilaDe(VersionTareoTrabajador t, List<VersionTareoDia> suyos, ProyeccionAl100.Modo modo)
    {
        // Las horas no se cuentan dos veces: lo trabajado en domingo o feriado va íntegro al 100 %. El modo lo
        // fija el motor que selló la versión: las anteriores a F6-R3.2 no traen el reparto por tramo calendario
        // y se proyectan como siempre (ProyeccionAl100).
        var proyeccion = suyos
            .Where(d => d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno || d.MinutosTrabajados > 0)
            .Select(d => (Dia: d, Cien: ProyeccionAl100.De(
                modo, d.Fecha, d.TipoDiaNoLaborable, d.SalidaReal, d.MinutosTrabajados, d.MinutosOrdinarios,
                d.MinutosExtra25, d.MinutosExtra35, d.MinutosNocturnos, d.MinutosExtra25Nocturnos,
                d.MinutosExtra35Nocturnos, d.MinutosExtra100Nocturnos)))
            .ToList();
        var laborables = proyeccion.Where(p => p.Cien.AportaOrdinariosYExtras).Select(p => p.Dia).ToList();

        int DiasCon(string codigo) => suyos.Count(d => d.CodigoAusencia == codigo);

        return new FilaTareoFinalDto
        {
            Numero = t.Orden,
            Dni = t.Documento,
            ApellidosYNombres = t.ApellidosYNombres,
            Planta = t.Planta,
            Centro = t.Centro,
            CentroCosto = t.CentroCosto,
            DescripcionCeco = t.DescripcionCeco,
            Area = t.Area,
            FechaIngreso = t.FechaIngreso,
            FechaCese = t.FechaCese,
            Observacion = t.FechaCese is null ? null : "CESE",
            Empresa = t.Empresa,
            MontoMovilidad = t.MontoMovilidad,

            DiasFalta = suyos.Count(d => d.Estado == EstadoTareo.Falta),
            DiasFaltaJustificada = suyos.Count(d => d.Estado == EstadoTareo.AusenciaJustificada),
            DiasDescansoMedico = DiasCon(CodigoDescansoMedico),
            DiasVacaciones = DiasCon(CodigoVacaciones),
            DiasLicenciaSinGoce = DiasCon(CodigoLicenciaSinGoce),
            DiasLicenciaConGoce = DiasCon(CodigoLicenciaConGoce),
            DiasLicenciaPaternidad = DiasCon(CodigoLicenciaPaternidad),
            DiasSubsidioMaternidad = DiasCon(CodigoLicenciaMaternidad),
            DiasSubsidioEnfermedad = DiasCon(CodigoSubsidioEnfermedad),
            DiasPermiso = DiasCon(CodigoPermiso),
            MinutosTardanza = suyos.Sum(d => d.MinutosTardanza),

            MinutosOrdinarios = laborables.Sum(d => d.MinutosOrdinarios),
            MinutosExtra25 = laborables.Sum(d => d.MinutosExtra25),
            MinutosExtra35 = laborables.Sum(d => d.MinutosExtra35),
            MinutosNoLaborable = proyeccion.Sum(p => p.Cien.Minutos),

            MinutosNocturnos = suyos.Sum(d => d.MinutosNocturnos),
            MinutosExtra25Nocturnos = laborables.Sum(d => d.MinutosExtra25Nocturnos),
            MinutosExtra35Nocturnos = laborables.Sum(d => d.MinutosExtra35Nocturnos),
            MinutosNoLaborableNocturnos = proyeccion.Sum(p => p.Cien.Nocturnos),

            // Día trabajado: la misma regla que el tareo final ordinario (DiaTrabajado). Incluye las jornadas
            // acreditadas por regularización autorizada; excluye faltas, pendientes, incompletos y ausencias.
            DiasTrabajados = suyos.Count(d => DiaTrabajado.Cuenta(d.Estado, d.MinutosTrabajados))
        };
    }

    private static (List<FilaDescansoMedicoDto>, List<FilaVacacionesDto>, List<FilaLicenciaDto>) Anexos(
        VersionTareo version,
        Dictionary<long, VersionTareoTrabajador> porId)
    {
        var descansos = version.Anexos
            .Where(a => a.Tipo == TipoAnexoTareo.DescansoMedico)
            .OrderBy(a => a.Orden)
            .Select(a =>
            {
                var t = porId[a.TrabajadorId];

                // Diagnostico: null siempre. La versión no lo guarda (dato de salud, Ley 29733).
                return new FilaDescansoMedicoDto(
                    a.Mes ?? version.NombreMes,
                    t.Empresa,
                    a.Empresa ?? t.Planta,
                    t.Documento,
                    t.ApellidosYNombres,
                    a.FechaInicio,
                    a.FechaFin,
                    a.DiasEnElMes,
                    a.Contingencia,
                    Diagnostico: null,
                    a.CentroAtencion,
                    a.Observacion ?? string.Empty);
            })
            .ToList();

        var vacaciones = version.Anexos
            .Where(a => a.Tipo == TipoAnexoTareo.Vacaciones)
            .OrderBy(a => a.Orden)
            .Select((a, i) =>
            {
                var t = porId[a.TrabajadorId];

                return new FilaVacacionesDto(
                    i + 1,
                    t.Documento,
                    t.ApellidosYNombres,
                    a.Dias,
                    a.FechaInicio,
                    a.FechaFin,
                    a.DiasMesPeriodo,
                    a.DiasMesSiguiente,
                    a.FechaRetorno ?? a.FechaFin.AddDays(1));
            })
            .ToList();

        // «Detalle» de la licencia = el tipo de licencia (guardado en Contingencia). Observacion lleva el sustento
        // tal como lo escribió quien registró la solicitud, que puede ser texto libre sensible: no se exporta.
        var licencias = version.Anexos
            .Where(a => a.Tipo == TipoAnexoTareo.Licencia)
            .OrderBy(a => a.Orden)
            .Select(a =>
            {
                var t = porId[a.TrabajadorId];

                return new FilaLicenciaDto(
                    a.Mes ?? version.NombreMes,
                    t.Documento,
                    t.ApellidosYNombres,
                    a.FechaInicio,
                    a.FechaFin,
                    a.DiasEnElMes,
                    a.Contingencia ?? "—",
                    Diagnostico: null,
                    CentroAtencion: null,
                    Observacion: null)
                {
                    RazonSocial = t.Empresa
                };
            })
            .ToList();

        return (descansos, vacaciones, licencias);
    }
}
