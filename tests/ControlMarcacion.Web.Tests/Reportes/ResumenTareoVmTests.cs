using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Reportes.Dto;
using ControlMarcacion.Web.Models;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Reportes;

public sealed class ResumenTareoVmTests
{
    [Fact]
    public void Consulta_exitosa_sin_filas_es_un_estado_vacio_real()
    {
        var modelo = Modelo(consultaFallida: false);

        modelo.ConsultaExitosaSinResultados.ShouldBeTrue();
    }

    [Fact]
    public void Consulta_fallida_no_se_presenta_como_tareo_inexistente()
    {
        var modelo = Modelo(consultaFallida: true);

        modelo.ConsultaFallida.ShouldBeTrue();
        modelo.ConsultaExitosaSinResultados.ShouldBeFalse();
    }

    private static ResumenTareoVm Modelo(bool consultaFallida) => new()
    {
        Filtro = new FiltroReporteVm { PeriodoId = 1 },
        Resultado = ResultadoPaginado.Vacio<ResumenTareoDto>(ResumenTareoVm.FilasPorPagina),
        ConsultaFallida = consultaFallida
    };
}
