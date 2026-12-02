using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;

namespace ControlMarcacion.Infrastructure.Reportes;

/// <summary>Cómo se proyecta el HE100 de una versión según el motor que la selló.</summary>
internal static class HorasExtraCienTareoFinal
{
    // El marcador se sella en VersionMotor. Las versiones anteriores conservan su proyección.
    // v1: el remanente del sábado que entra al domingo. v2 (F6-R3.2): además, el remanente de cualquier
    // jornada que cruza medianoche entre un día laborable y un feriado.
    internal const string VersionConProyeccion = "motor-no-versionado/tareo-HE100-v1";

    internal const string VersionConTramoCalendario = "motor-no-versionado/tareo-HE100-v2";

    // v3 (F6-R3.4): además, los nocturnos al 100 % exactos que persiste el motor. Las v1/v2 selladas siguen como estaban.
    internal const string VersionConNocturnosExactos = "motor-no-versionado/tareo-HE100-v3";

    internal static ProyeccionAl100.Modo ModoDe(string versionMotor) =>
        versionMotor == VersionConNocturnosExactos ? ProyeccionAl100.Modo.NocturnosExactos
        : versionMotor == VersionConTramoCalendario ? ProyeccionAl100.Modo.PorTramoCalendario
        : versionMotor == VersionConProyeccion ? ProyeccionAl100.Modo.ConRemanenteDeSabado
        : ProyeccionAl100.Modo.SoloDiaNoLaborable;

    private static int MinutosDeSabado(DateOnly fecha, int trabajados, int ordinarios, int extra25, int extra35) =>
        fecha.DayOfWeek == DayOfWeek.Saturday && ordinarios == 0
            ? Math.Max(0, trabajados - extra25 - extra35)
            : 0;

    internal static bool CorrigeProyeccionDe(VersionTareo anterior) =>
        ModoDe(anterior.VersionMotor) == ProyeccionAl100.Modo.SoloDiaNoLaborable && anterior.Dias.Any(d =>
            d.TipoDiaNoLaborable == TipoDiaNoLaborable.Ninguno
            && MinutosDeSabado(d.Fecha, d.MinutosTrabajados, d.MinutosOrdinarios, d.MinutosExtra25, d.MinutosExtra35) > 0);
}
