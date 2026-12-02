namespace ControlMarcacion.Domain.Asistencia;

/// <summary>
/// Regla única de «día trabajado» que usan el tareo final ordinario (libro de trabajo) y el histórico de una
/// versión final: los dos leen los mismos resultados del motor y cuentan igual.
/// </summary>
/// <remarks>
/// Cuenta el día en que el motor acreditó una jornada: <see cref="EstadoTareo.Puntual"/> o
/// <see cref="EstadoTareo.Tardanza"/> con minutos trabajados. Da igual si salió de las dos marcas del aparato o
/// de una regularización autorizada (en ese día la entrada y la salida reales pueden ser nulas: la
/// regularización no las reemplaza, pero las horas están acreditadas). No cuentan las faltas, los días
/// pendientes de validar o incompletos, los descansos ni las ausencias justificadas (vacaciones, licencias,
/// descanso médico…), aunque estas últimas lleven minutos para pagarse.
/// <para>
/// ⚠️ No es el «día asistido» de la movilidad, que exige marca real de entrada y de salida.
/// </para>
/// </remarks>
public static class DiaTrabajado
{
    public static bool Cuenta(EstadoTareo estado, int minutosTrabajados) =>
        estado is EstadoTareo.Puntual or EstadoTareo.Tardanza && minutosTrabajados > 0;
}
