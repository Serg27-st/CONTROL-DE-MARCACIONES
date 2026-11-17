using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.MarcacionesProvisionales;
using ControlMarcacion.Application.MarcacionesProvisionales.Dto;
using ControlMarcacion.Application.Seguridad;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Web.Controllers;
using ControlMarcacion.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.Marcaciones;

/// <summary>
/// Fase 3 PMV: la interfaz expone dos modalidades. Confirmamos que cada ruta
/// invoca el método correcto del servicio, que la exportación por planta recibe
/// todas las jornadas (incluidas las de trabajadores sin marcación) y que
/// el alcance se nombra correctamente en la trazabilidad y en el nombre de archivo.
/// </summary>
public sealed class MarcacionesProvisionalesControllerTests
{
    private static readonly DateOnly Dia1 = new(2026, 7, 15);
    private static readonly DateOnly Dia2 = new(2026, 7, 20);

    [Fact]
    public async Task ConsultaPorPlanta_invoca_servicio_de_planta()
    {
        var consulta = new ConsultaFake();
        var controlador = CrearControlador(consulta: consulta);

        var r = await controlador.ConsultaPorPlanta(7, Dia1, Dia2, CancellationToken.None);

        consulta.LlamadasPorPlanta.ShouldBe(1);
        consulta.LlamadasPorEquipo.ShouldBe(0);
        var vista = r.ShouldBeOfType<ViewResult>();
        vista.ViewName.ShouldBe("Index");
        var vm = vista.Model.ShouldBeOfType<MarcacionesProvisionalesVm>();
        vm.Modo.ShouldBe(ModoConsultaPmv.Planta);
        vm.PlantaId.ShouldBe(7);
    }

    [Fact]
    public async Task Consulta_por_equipo_sigue_invocando_servicio_de_equipo()
    {
        var consulta = new ConsultaFake();
        var controlador = CrearControlador(consulta: consulta);

        await controlador.Consulta(99, Dia1, Dia2, CancellationToken.None);

        consulta.LlamadasPorEquipo.ShouldBe(1);
        consulta.LlamadasPorPlanta.ShouldBe(0);
    }

    [Fact]
    public async Task ExportarPorPlanta_envia_al_exportador_todas_las_jornadas_incluidas_las_sin_marcacion()
    {
        var jornadas = new List<JornadaProvisionalDto>
        {
            Jornada("DOC1", "APE1", idMarcador: "1", conMarca: true),
            Jornada("DOC2", "APE2", idMarcador: "2", conMarca: false),
            Jornada("DOC3", "APE3", idMarcador: "", conMarca: false)
        };
        var consulta = new ConsultaFake { JornadasAPlanta = jornadas };
        var exportador = new ExportadorFake();
        var controlador = CrearControlador(consulta: consulta, exportador: exportador);

        var r = await controlador.ExportarPorPlanta(3, Dia1, Dia1, CancellationToken.None);

        var archivo = r.ShouldBeOfType<FileContentResult>();
        archivo.FileDownloadName.ShouldNotBeNull();
        archivo.FileDownloadName.ShouldStartWith("Marcaciones_Unidad_");
        archivo.FileDownloadName.ShouldContain("20260715");

        exportador.JornadasRecibidas.Count.ShouldBe(3);
        exportador.JornadasRecibidas.ShouldBe(jornadas);
        exportador.Alcance!.Modalidad.ShouldBe(ModalidadExportacionProvisional.Planta);
        exportador.Alcance.Equipo.ShouldBeNull();
        exportador.Alcance.Planta.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Exportar_por_equipo_mantiene_su_alcance_y_nombre_de_archivo()
    {
        var consulta = new ConsultaFake();
        var exportador = new ExportadorFake();
        var controlador = CrearControlador(consulta: consulta, exportador: exportador);

        var r = await controlador.Exportar(10, Dia1, Dia1, CancellationToken.None);

        var archivo = r.ShouldBeOfType<FileContentResult>();
        archivo.FileDownloadName.ShouldBe("Marcaciones_EQ-10_20260715_20260715.xlsx");
        exportador.Alcance!.Modalidad.ShouldBe(ModalidadExportacionProvisional.Equipo);
        exportador.Alcance.Equipo.ShouldNotBeNull();
        exportador.Alcance.Equipo!.ShouldContain("EQ-10");
    }

    [Fact]
    public async Task ConsultaPorPlanta_con_plantaId_cero_redirige_al_Index()
    {
        var controlador = CrearControlador();
        controlador.TempData = CrearTempData();

        var r = await controlador.ConsultaPorPlanta(0, Dia1, Dia1, CancellationToken.None);

        var redir = r.ShouldBeOfType<RedirectToActionResult>();
        redir.ActionName.ShouldBe(nameof(MarcacionesProvisionalesController.Index));
        var error = controlador.TempData["Error"] as string;
        error.ShouldBe("Seleccione la unidad.");
    }

    [Fact]
    public async Task ExportarPorPlanta_bloquea_rango_mayor_a_40_dias()
    {
        var consulta = new ConsultaFake { ExcedeMaximoExportacion = true };
        var controlador = CrearControlador(consulta: consulta);
        controlador.TempData = CrearTempData();

        var r = await controlador.ExportarPorPlanta(3, Dia1, Dia1.AddDays(45), CancellationToken.None);

        r.ShouldBeOfType<RedirectToActionResult>();
        var error = controlador.TempData["Error"]?.ToString();
        error.ShouldNotBeNull();
        error!.ShouldContain("40 días");
    }

    [Fact]
    public async Task ExportarPorPlanta_propaga_falta_de_autorizacion_del_servicio()
    {
        var consulta = new ConsultaFake { ErrorPorPlanta = new ReglaNegocioException("La planta indicada no existe.") };
        var controlador = CrearControlador(consulta: consulta);
        controlador.TempData = CrearTempData();

        var r = await controlador.ExportarPorPlanta(3, Dia1, Dia1, CancellationToken.None);

        r.ShouldBeOfType<RedirectToActionResult>();
        var error = controlador.TempData["Error"]?.ToString();
        error.ShouldNotBeNull();
        error!.ShouldContain("planta");
    }

    [Fact]
    public void Acceso_requiere_coordinador_o_administrador()
    {
        var atributo = typeof(MarcacionesProvisionalesController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Single();

        var roles = atributo.Roles;
        roles.ShouldNotBeNull();
        roles!.ShouldContain(RolesSistema.Coordinador);
        roles.ShouldContain(RolesSistema.Administrador);
    }

    // ------------------------------------------------------------------

    private static MarcacionesProvisionalesController CrearControlador(
        ConsultaFake? consulta = null,
        ExportadorFake? exportador = null)
    {
        var controlador = new MarcacionesProvisionalesController(
            new ImportacionFake(),
            consulta ?? new ConsultaFake(),
            exportador ?? new ExportadorFake(),
            new CatalogosFake());

        controlador.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext(),
            RouteData = new RouteData(),
            ActionDescriptor = new Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor()
        };

        return controlador;
    }

    private static TempDataDictionary CrearTempData()
    {
        return new TempDataDictionary(new DefaultHttpContext(), new TempDataProviderFake());
    }

    private static JornadaProvisionalDto Jornada(string dni, string apellido, string idMarcador, bool conMarca)
    {
        var horas = conMarca ? (IReadOnlyList<TimeOnly>)[new TimeOnly(7, 0), new TimeOnly(19, 0)] : [];
        return new JornadaProvisionalDto(
            Dia1, 1, "EQ", idMarcador,
            100, dni, apellido, "MATERNO", "NOMBRES",
            conMarca ? new TimeOnly(7, 0) : null,
            conMarca ? new TimeOnly(19, 0) : null,
            null, null, "PLANTA 1", "AREA", "CC",
            conMarca ? null : "Sin marcaciones registradas",
            conMarca ? 2 : 0,
            horas);
    }

    private sealed class ConsultaFake : IServicioConsultaMarcacionProvisional
    {
        public int LlamadasPorEquipo { get; private set; }
        public int LlamadasPorPlanta { get; private set; }
        public IReadOnlyList<JornadaProvisionalDto> JornadasAPlanta { get; set; } = [];
        public bool ExcedeMaximoExportacion { get; set; }
        public Exception? ErrorPorPlanta { get; set; }

        public Task<ResultadoConsultaProvisional> ConsultarAsync(
            long equipoId, DateOnly inicio, DateOnly fin, CancellationToken ct = default)
        {
            LlamadasPorEquipo++;
            return Task.FromResult(new ResultadoConsultaProvisional([], 1, false, ExcedeMaximoExportacion));
        }

        public Task<ResultadoConsultaProvisional> ConsultarPorPlantaAsync(
            long plantaId, DateOnly inicio, DateOnly fin, CancellationToken ct = default)
        {
            LlamadasPorPlanta++;
            if (ErrorPorPlanta is not null)
            {
                throw ErrorPorPlanta;
            }
            return Task.FromResult(new ResultadoConsultaProvisional(JornadasAPlanta, 1, false, ExcedeMaximoExportacion));
        }
    }

    private sealed class ExportadorFake : IExportadorMarcacionesProvisionales
    {
        public IReadOnlyList<JornadaProvisionalDto> JornadasRecibidas { get; private set; } = [];
        public AlcanceExportacionProvisional? Alcance { get; private set; }

        public byte[] Exportar(
            IReadOnlyList<JornadaProvisionalDto> jornadas,
            AlcanceExportacionProvisional alcance,
            DateOnly fechaInicio,
            DateOnly fechaFin,
            string? usuario,
            IReadOnlyList<string>? advertencias = null)
        {
            JornadasRecibidas = jornadas;
            Alcance = alcance;
            return [1, 2, 3];
        }
    }

    private sealed class ImportacionFake : IServicioImportacionProvisional
    {
        public Task<ResultadoCargaProvisional> ImportarAsync(
            Stream contenido, string nombreArchivo, long equipoId, string usuario) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<ImportacionProvisionalListaDto>> ListarImportacionesAsync(long? equipoId = null) =>
            Task.FromResult<IReadOnlyList<ImportacionProvisionalListaDto>>([]);
    }

    private sealed class CatalogosFake : IConsultaCatalogos
    {
        public Task<IReadOnlyList<EquipoOpcionDto>> EquiposActivosAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EquipoOpcionDto>>(
                [new EquipoOpcionDto(10, "EQ-10", "Equipo 10", 3, "PLANTA 1")]);

        public Task<IReadOnlyList<OpcionDto>> PlantasAsync(long? empresaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([new OpcionDto(3, "PLANTA 1")]);

        // ----- resto del contrato: no se usa en estos tests -----
        public Task<IReadOnlyList<TipoDocumentoOpcionDto>> TiposDocumentoAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TipoDocumentoOpcionDto>>([]);
        public Task<TipoDocumentoOpcionDto?> TipoDocumentoPorIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult<TipoDocumentoOpcionDto?>(null);
        public Task<IReadOnlyList<OpcionDto>> EmpresasAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<long?> EmpresaDePlantaAsync(long plantaId, CancellationToken ct = default) =>
            Task.FromResult<long?>(null);
        public Task<IReadOnlyList<OpcionDto>> AreasAsync(long? plantaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<OpcionDto>> SeccionesAsync(long? areaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<OpcionDto>> CentrosAsync(long? empresaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<OpcionDto>> CentrosCostoAsync(long? centroId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<OpcionDto>> PuestosAsync(long? empresaId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<OpcionDto>> TurnosAsync(long? plantaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpcionDto>>([]);
        public Task<IReadOnlyList<CuadrillaOpcionDto>> CuadrillasActivasAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CuadrillaOpcionDto>>([]);
        public Task<CuadrillaOpcionDto?> CuadrillaPorIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult<CuadrillaOpcionDto?>(null);
        public Task<IReadOnlyList<MarcadorCatalogoDto>> MarcadoresPorCodigoAsync(
            string codigo, long plantaId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MarcadorCatalogoDto>>([]);
    }

    private sealed class TempDataProviderFake : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) =>
            new Dictionary<string, object?>();

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values) { }
    }
}
