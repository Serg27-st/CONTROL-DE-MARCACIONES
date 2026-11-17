using System.Text;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Auditoria;
using ControlMarcacion.Infrastructure.Persistencia.Consultas;
using ControlMarcacion.Infrastructure.Persistencia.Repositorios;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using ControlMarcacion.Infrastructure.Personal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Personal;

/// <summary>
/// Corrección de referencias desconocidas o ambiguas desde el aviso de error: el usuario
/// elige una unidad o equipo del catálogo activo, la selección se aplica a <b>todas</b>
/// las filas con la misma referencia y el servidor vuelve a validar el archivo completo
/// antes de habilitar «Confirmar».
/// </summary>
/// <remarks>
/// Se corre contra SQLite relacional en memoria (no InMemoryDatabase) para que los índices
/// filtrados y las constraints del esquema real participen en cada aserción.
/// </remarks>
public sealed class CargaMasivaCorreccionesTests : IDisposable
{
    private const string Empresa = "CONSULTING ADVISERS S.A.C";
    private const string EmpresaCAO = "CA OUTSOURCING SAC";
    private const string UnidadExistente = "PLANTA DETERGENTES LURÍN";
    private const string Encabezado =
        "tipo_documento;numero_documento;apellido_paterno;apellido_materno;nombres;sexo;" +
        "empresa;unidad;codigo_unidad;tipo_planilla;puesto;fecha_ingreso;id_marcador;" +
        "equipo;codigo_equipo;nombre_equipo;serie_equipo";

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;
    private readonly CargaMasivaTrabajadores carga;

    public CargaMasivaCorreccionesTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = new MarcacionDbContext(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion)
            .AddInterceptors(new InterceptorAuditoria(new UsuarioPrueba()))
            .Options);
        contexto.Database.EnsureCreated();
        carga = CrearCarga(contexto);
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    // CORR_01 ---------------------------------------------------------

    /// <summary>
    /// Fila con unidad desconocida («PLANTA FANTASMA»): la primera previsualización la
    /// deja PendienteDatos (requisito 6: nada se crea). El usuario elige la Planta
    /// Detergentes del catálogo. La segunda previsualización reutiliza esa planta y la
    /// fila queda lista para confirmar.
    /// </summary>
    [Fact]
    public async Task CORR_01_correccion_de_unidad_se_aplica_a_las_filas_de_esa_referencia()
    {
        var detergentes = await contexto.Plantas.SingleAsync(p => p.Codigo == "013");
        var fila = Fila("50000001", unidad: "PLANTA FANTASMA");

        var antes = await PrevisualizarAsync(fila);
        antes.Conciliacion.TieneBloqueos.ShouldBeTrue();

        var despues = await PrevisualizarAsync(
            fila,
            correcciones: new CorreccionesCargaMasiva(
                [new CorreccionUnidadCargaMasiva(Empresa, "PLANTA FANTASMA", detergentes.Id)],
                []));
        despues.Errores.ShouldBeEmpty();
        despues.Conciliacion.TieneBloqueos.ShouldBeFalse();
        despues.Conciliacion.Unidades.Single().Estado
            .ShouldBe(EstadoConciliacionCargaMasiva.Existente);
    }

    // CORR_02 ---------------------------------------------------------

    /// <summary>
    /// Planta 1 (027) tiene dos equipos, PLANTA1-AL y PLANTA1-MZ. Una fila con marcador
    /// pero sin columna «equipo» queda PendienteDatos. El usuario elige PLANTA1-AL en el
    /// aviso: la fila resuelve y la asignación sale hacia ese equipo, no hacia el otro.
    /// </summary>
    [Fact]
    public async Task CORR_02_correccion_de_equipo_desambigua_sin_apellido()
    {
        var p1al = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-AL");
        var fila = Fila("79500010", unidad: "PLANTA 1", codigoUnidad: "027", marcador: "14")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);

        var antes = await PrevisualizarAsync(fila);
        antes.Conciliacion.TieneBloqueos.ShouldBeTrue();

        // El equipo ambiguo trae Contexto = unidadTexto ("PLANTA 1") y Clave vacía (nada
        // declarado). La corrección coincide y el override aplica.
        var correcciones = new CorreccionesCargaMasiva(
            [],
            [new CorreccionEquipoCargaMasiva("PLANTA 1", string.Empty, p1al.Id)]);

        // Confirmar requiere la huella de la previsualización corregida.
        var vista = await PrevisualizarAsync(fila, correcciones: correcciones);
        vista.Conciliacion.TieneBloqueos.ShouldBeFalse();

        using var confirmar = Archivo(fila);
        var confirmado = await carga.ConfirmarAsync(
            confirmar, "qa.csv", "tester", vista.HuellaConfirmacion,
            actualizarExistentes: false, registrarMarcadores: true, correcciones);
        confirmado.Errores.ShouldBeEmpty();

        var asignacion = await contexto.AsignacionesMarcador
            .Where(a => a.IdMarcador == "14")
            .SingleAsync();
        asignacion.EquipoId.ShouldBe(p1al.Id);
    }

    // CORR_03 ---------------------------------------------------------

    /// <summary>
    /// 61 filas con la misma unidad desconocida: una sola corrección las resuelve todas.
    /// Es lo que convierte el aviso en una herramienta real: corregir fila por fila es lo
    /// que hoy obliga a editar el Excel.
    /// </summary>
    [Fact]
    public async Task CORR_03_una_correccion_aplica_a_las_61_filas_con_la_misma_referencia()
    {
        var detergentes = await contexto.Plantas.SingleAsync(p => p.Codigo == "013");
        var filas = Enumerable.Range(0, 61)
            .Select(i => Fila($"4800{i:0000}", unidad: "UNIDAD X"))
            .ToArray();

        var antes = await PrevisualizarMuchasAsync(filas);
        antes.Conciliacion.TieneBloqueos.ShouldBeTrue();
        antes.Errores.Count.ShouldBe(61);

        var correcciones = new CorreccionesCargaMasiva(
            [new CorreccionUnidadCargaMasiva(Empresa, "UNIDAD X", detergentes.Id)],
            []);
        var despues = await PrevisualizarMuchasAsync(filas, correcciones: correcciones);
        despues.Errores.ShouldBeEmpty();
        despues.Conciliacion.TieneBloqueos.ShouldBeFalse();

        // Nada se escribió (sigue en SoloValidacion) y la corrección no creó plantas.
        (await contexto.Plantas.CountAsync(p => p.Codigo == "013")).ShouldBe(1);
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento.StartsWith("4800")))
            .ShouldBeFalse();
    }

    // CORR_04 ---------------------------------------------------------

    /// <summary>
    /// El usuario elige, para un equipo declarado en una fila de Detergentes, un equipo
    /// que pertenece a Planta 1. La corrección contradice la unidad: el override no aplica
    /// (<see cref="CatalogosResueltos.AplicarCorrecciones"/> escanea por plantaId del
    /// equipo elegido) y la fila sigue bloqueada en vez de atribuirse al equipo
    /// equivocado.
    /// </summary>
    [Fact]
    public async Task CORR_04_correccion_cruzada_unidad_equipo_no_aplica_y_mantiene_bloqueo()
    {
        var p1al = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-AL");
        var fila = Fila("50000002", marcador: "14", equipo: "APARATO_INEXISTENTE");

        var correcciones = new CorreccionesCargaMasiva(
            [],
            [new CorreccionEquipoCargaMasiva(UnidadExistente, "APARATO_INEXISTENTE", p1al.Id)]);
        var vista = await PrevisualizarAsync(fila, correcciones: correcciones);

        vista.Conciliacion.TieneBloqueos.ShouldBeTrue();
        vista.Errores.Count.ShouldBe(1);
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento == "50000002"))
            .ShouldBeFalse();
    }

    // CORR_05 ---------------------------------------------------------

    /// <summary>
    /// Confirmar con la huella de la vista inicial (sin correcciones) después de agregar
    /// correcciones hace que la segunda carga tenga otra huella — la confirmación con la
    /// vieja debe rechazarse. Es el equivalente a que el usuario haya editado la plantilla
    /// entre la previsualización y la confirmación.
    /// </summary>
    [Fact]
    public async Task CORR_05_la_huella_cambia_cuando_se_aplican_correcciones()
    {
        var detergentes = await contexto.Plantas.SingleAsync(p => p.Codigo == "013");
        var fila = Fila("50000003", unidad: "UNIDAD DESCONOCIDA");

        var vistaInicial = await PrevisualizarAsync(fila);
        var vistaCorregida = await PrevisualizarAsync(
            fila,
            correcciones: new CorreccionesCargaMasiva(
                [new CorreccionUnidadCargaMasiva(Empresa, "UNIDAD DESCONOCIDA", detergentes.Id)],
                []));

        vistaCorregida.HuellaConfirmacion.ShouldNotBe(vistaInicial.HuellaConfirmacion);

        // Confirmar con la huella vieja (como si el usuario intentara saltarse el
        // reanálisis) es rechazado por el servidor.
        using var archivo = Archivo(fila);
        await Should.ThrowAsync<ReglaNegocioException>(() =>
            carga.ConfirmarAsync(
                archivo, "qa.csv", "tester", vistaInicial.HuellaConfirmacion,
                actualizarExistentes: false, registrarMarcadores: true,
                correcciones: new CorreccionesCargaMasiva(
                    [new CorreccionUnidadCargaMasiva(Empresa, "UNIDAD DESCONOCIDA", detergentes.Id)],
                    [])));
    }

    // ----------------------------------------------------------------

    private async Task<ResultadoCargaMasiva> PrevisualizarAsync(
        string fila,
        CorreccionesCargaMasiva? correcciones = null)
    {
        using var archivo = Archivo(fila);
        return await carga.PrevisualizarAsync(
            archivo, "qa.csv", "tester",
            actualizarExistentes: false, registrarMarcadores: true,
            correcciones: correcciones);
    }

    private async Task<ResultadoCargaMasiva> PrevisualizarMuchasAsync(
        string[] filas,
        CorreccionesCargaMasiva? correcciones = null)
    {
        using var archivo = Archivo(filas);
        return await carga.PrevisualizarAsync(
            archivo, "qa.csv", "tester",
            actualizarExistentes: false, registrarMarcadores: true,
            correcciones: correcciones);
    }

    private static string Fila(
        string documento,
        string unidad = UnidadExistente,
        string codigoUnidad = "",
        string marcador = "",
        string equipo = "") =>
        $"DNI;{documento};PRUEBA;QA;PERSONA;F;{Empresa};{unidad};{codigoUnidad};" +
        $"EMPLEADO;OPERARIO;01/10/2026;{marcador};{equipo};;;";

    private static MemoryStream Archivo(params string[] filas) =>
        new(Encoding.UTF8.GetBytes(string.Join('\n', new[] { Encabezado }.Concat(filas))));

    private static CargaMasivaTrabajadores CrearCarga(MarcacionDbContext db)
    {
        var alcance = new AlcanceSinRestriccion();
        var consultaCatalogos = new ConsultaCatalogos(db, alcance);
        var repositorio = new TrabajadorRepository(db);
        return new CargaMasivaTrabajadores(
            db,
            new ServicioTrabajadores(
                repositorio,
                new ConsultaTrabajadores(db, alcance),
                consultaCatalogos,
                alcance,
                new ServicioMarcadores(db),
                new ServicioPeriodos(db)),
            repositorio,
            new ServicioMarcadores(db),
            new ServicioCatalogos(db),
            new ServicioEquipos(db));
    }

    private sealed class UsuarioPrueba : IProveedorUsuarioActual
    {
        public string Usuario => "tester";
    }
}
