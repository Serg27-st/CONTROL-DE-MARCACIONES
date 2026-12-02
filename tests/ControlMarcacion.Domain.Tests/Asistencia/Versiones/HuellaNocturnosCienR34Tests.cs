using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Comun;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Domain.Tests.Asistencia.Versiones;

/// <summary>
/// F6-R3.4 — el dato nuevo (<c>MinutosExtra100Nocturnos</c>) entra en la huella solo cuando existe, así que las huellas de las
/// versiones selladas antes no cambian. El texto y el SHA de referencia del formato histórico los fija
/// <c>VersionesTareoTests</c>; aquí se fija el comportamiento del campo nuevo.
/// </summary>
public class HuellaNocturnosCienR34Tests
{
    private static ContenidoVersionTareo Contenido(int? cienNocturnos) =>
        ContenidoVersionTareo.Crear(
            [1L],
            [new DiaTareoCongelado
            {
                TrabajadorId = 1, Fecha = new DateOnly(2026, 11, 17), TurnoId = 2, CodigoTurno = "NOC", Estado = EstadoTareo.Puntual,
                EntradaReal = new DateTime(2026, 11, 17, 19, 0, 0), SalidaReal = new DateTime(2026, 11, 18, 5, 21, 0),
                MinutosTrabajados = 576, MinutosOrdinarios = 255, MinutosNocturnos = 426,
                MinutosExtra100Nocturnos = cienNocturnos
            }]);

    [Fact]
    public void Sin_el_dato_el_texto_canonico_es_el_de_siempre_y_con_el_dato_se_agrega_al_final_del_dia()
    {
        var sin = HuellaContenido.TextoCanonico(Contenido(null));
        var con = HuellaContenido.TextoCanonico(Contenido(321));

        sin.ShouldNotContain("N100");
        con.ShouldBe(sin + "|N100:321");
    }

    [Fact]
    public void El_dato_cambia_la_huella_solo_cuando_existe_y_dos_valores_distintos_dan_huellas_distintas()
    {
        Contenido(null).Huella.ShouldNotBe(Contenido(321).Huella);
        Contenido(321).Huella.ShouldNotBe(Contenido(276).Huella);
        Contenido(321).Huella.ShouldBe(Contenido(321).Huella);
    }

    [Fact]
    public void Los_nocturnos_al_100_no_pueden_exceder_los_trabajados_ni_ser_negativos()
    {
        Should.Throw<ReglaNegocioException>(() => Contenido(577));   // más que los 576 trabajados
        Should.Throw<ReglaNegocioException>(() => Contenido(-1));
        Should.NotThrow(() => Contenido(576));
        Should.NotThrow(() => Contenido(0));
    }
}
