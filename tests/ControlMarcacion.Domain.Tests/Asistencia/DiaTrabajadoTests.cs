using ControlMarcacion.Domain.Asistencia;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia;

/// <summary>F5-C2.1: la regla de «día trabajado» que comparten el tareo de trabajo y el final.</summary>
public sealed class DiaTrabajadoTests
{
    [Theory]
    [InlineData(EstadoTareo.Puntual, 576, true)]
    [InlineData(EstadoTareo.Tardanza, 650, true)]
    [InlineData(EstadoTareo.Puntual, 0, false)]
    [InlineData(EstadoTareo.Tardanza, 0, false)]
    [InlineData(EstadoTareo.Falta, 0, false)]
    [InlineData(EstadoTareo.AusenciaJustificada, 576, false)]
    [InlineData(EstadoTareo.Incompleto, 0, false)]
    [InlineData(EstadoTareo.PendienteValidacion, 0, false)]
    [InlineData(EstadoTareo.Descanso, 0, false)]
    [InlineData(EstadoTareo.Feriado, 0, false)]
    public void Cuenta_solo_la_jornada_acreditada_por_el_motor(EstadoTareo estado, int minutos, bool esperado) =>
        DiaTrabajado.Cuenta(estado, minutos).ShouldBe(esperado);
}
