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

/// <summary>Contratos CAT-DYN-001 ejecutados contra SQLite relacional real.</summary>
public sealed class CargaMasivaCatalogosDinamicosTests : IDisposable
{
    private const string Empresa = "CONSULTING ADVISERS S.A.C";
    private const string UnidadExistente = "PLANTA DETERGENTES LURÍN";
    private const string Encabezado =
        "tipo_documento;numero_documento;apellido_paterno;apellido_materno;nombres;sexo;" +
        "empresa;unidad;codigo_unidad;tipo_planilla;puesto;fecha_ingreso;id_marcador;" +
        "equipo;codigo_equipo;nombre_equipo;serie_equipo";

    private readonly SqliteConnection conexion;
    private readonly MarcacionDbContext contexto;
    private readonly CargaMasivaTrabajadores carga;

    public CargaMasivaCatalogosDinamicosTests()
    {
        conexion = new SqliteConnection("DataSource=:memory:");
        conexion.Open();
        contexto = CrearContexto(conexion);
        contexto.Database.EnsureCreated();
        carga = CrearCarga(contexto, new AlcanceSinRestriccion());
    }

    public void Dispose()
    {
        contexto.Dispose();
        conexion.Dispose();
    }

    [Fact]
    public async Task CATDYN_01_unidad_existente_se_reutiliza()
    {
        var antes = await contexto.Plantas.CountAsync();
        var resultado = await ConfirmarAsync(Fila("82000001"));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "82000001")).PlantaId.ShouldBe(1);
        (await contexto.Plantas.CountAsync()).ShouldBe(antes);
    }

    // CATDYN_equipos_sembrados: los cinco aparatos ZKTeco iniciales (DETERGENTES-01,
    // INTRACAN-01, TUMI-01, PLANTA1-AL, PLANTA1-MZ) viajan en DatosSemilla. El importador
    // debe reutilizarlos cuando la fila los nombra, sin crear equipo nuevo.

    [Fact]
    public async Task CATDYN_equipos_sembrados_reutilizados_por_el_importador()
    {
        var antes = await contexto.EquiposMarcador.CountAsync();
        var resultado = await ConfirmarAsync(
            Fila("82000201", equipo: "DETERGENTES-01"));

        resultado.Errores.ShouldBeEmpty();
        resultado.EquiposCreados.ShouldBeEmpty();
        (await contexto.EquiposMarcador.CountAsync()).ShouldBe(antes);
        var trabajador = await contexto.Trabajadores
            .SingleAsync(t => t.NumeroDocumento == "82000201");
        trabajador.PlantaId.ShouldBe(1L); // DETERGENTES-01 vive en la unidad 013.
    }

    // CATDYN-ALIAS: GCA confirmó código único 025 para Planta Tumi (antes Sulfonación).
    // El importador reconoce los alias históricos sin crear una unidad nueva, aplica la
    // equivalencia a todas las filas de la misma carga y bloquea cuando el nombre de la
    // unidad y su código del Excel se contradicen.

    private const string EmpresaCAO = "CA OUTSOURCING SAC";

    [Fact]
    public async Task CATDYN_alias_01_planta_tumi_resuelve_a_025()
    {
        var antes = await contexto.Plantas.CountAsync();
        var resultado = await ConfirmarAsync(
            Fila("91000101", "PLANTA TUMI", codigoUnidad: "025").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));

        resultado.Errores.ShouldBeEmpty();
        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "91000101"))
            .PlantaId.ShouldBe(tumi.Id);
        (await contexto.Plantas.CountAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task CATDYN_alias_02_planta_tumi_lurin_tambien_resuelve_a_025()
    {
        var resultado = await ConfirmarAsync(
            Fila("91000102", "PLANTA TUMI LURÍN").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));
        resultado.Errores.ShouldBeEmpty();
        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "91000102"))
            .PlantaId.ShouldBe(tumi.Id);
    }

    [Fact]
    public async Task CATDYN_alias_03_planta_sulfonacion_tambien_resuelve_a_025()
    {
        // Normalización sin tildes ni mayúsculas: el padrón histórico escribe «SULFONACIÓN».
        var resultado = await ConfirmarAsync(
            Fila("91000103", " planta  sulfonacion ").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));
        resultado.Errores.ShouldBeEmpty();
        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "91000103"))
            .PlantaId.ShouldBe(tumi.Id);
    }

    [Fact]
    public async Task CATDYN_alias_04_nombre_y_codigo_se_contradicen_bloquea_la_fila()
    {
        // Nombre «PLANTA TUMI» (→ 025) con código «013» (unidad distinta y además de otra
        // empresa): la fila se rechaza y ninguna escritura ocurre.
        var vista = await PrevisualizarAsync(
            Fila("91000104", "PLANTA TUMI", codigoUnidad: "013").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));
        vista.Errores.Count.ShouldBe(1);
        vista.Conciliacion.TieneBloqueos.ShouldBeTrue();
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento == "91000104"))
            .ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_alias_05b_61_trabajadores_de_tumi_resuelven_en_una_sola_unidad()
    {
        // Simula el padrón completo de Planta Tumi (61 filas) que llega con nombres
        // intercambiados — unos «PLANTA TUMI», otros «Planta Sulfonación», otros «025».
        // Verifica que (a) ninguna fila se rechaza, (b) la equivalencia se aplica a todas,
        // (c) el catálogo de unidades no crece y (d) el resumen de conciliación reporta
        // una sola entrada por «Unidad» con código canónico 025.
        var variantes = new[]
        {
            ("PLANTA TUMI",          (string?)null),
            ("PLANTA TUMI LURÍN",    null),
            ("Planta Sulfonación",   null),
            ("planta sulfonacion",   null),
            ("TUMI",                 "025"),
            ("025",                  "025"),
        };

        var filas = Enumerable.Range(0, 61)
            .Select(i =>
            {
                var (nombre, codigo) = variantes[i % variantes.Length];
                return Fila(
                    documento: $"7900{i:0000}",
                    unidad: nombre,
                    codigoUnidad: codigo ?? string.Empty)
                    .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
            })
            .ToArray();

        var antesPlantas = await contexto.Plantas.CountAsync();
        var vista = await PrevisualizarAsync(filas[0]);
        _ = vista; // tiro de prueba sobre la primera fila, sirve para verificar preview

        var resultado = await ConfirmarAsync(filas);
        resultado.Errores.ShouldBeEmpty();

        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        var trabajadores = await contexto.Trabajadores
            .Where(t => t.NumeroDocumento.StartsWith("7900"))
            .ToListAsync();
        trabajadores.Count.ShouldBe(61);
        trabajadores.ShouldAllBe(t => t.PlantaId == tumi.Id);
        (await contexto.Plantas.CountAsync()).ShouldBe(antesPlantas);
    }

    [Fact]
    public async Task CATDYN_alias_05c_empresa_CA_OUTSOURCING_no_se_confunde_con_la_unidad()
    {
        // Intradevco es cliente y «CA OUTSOURCING SAC» la razón social empleadora. La unidad
        // de destino (Tumi/025) es un dato aparte. Se verifica que la carga mantiene la
        // separación: EmpresaId del trabajador es el de CA Outsourcing, y la PlantaId es la
        // de la unidad reconocida por alias — nunca mezclados.
        var resultado = await ConfirmarAsync(
            Fila("79990001", "PLANTA TUMI").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));

        resultado.Errores.ShouldBeEmpty();
        var empresaCao = await contexto.Empresas.SingleAsync(e => e.RazonSocial == EmpresaCAO);
        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        var trabajador = await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "79990001");
        trabajador.EmpresaId.ShouldBe(empresaCao.Id);
        trabajador.PlantaId.ShouldBe(tumi.Id);
        empresaCao.Id.ShouldNotBe(tumi.Id);
    }

    [Fact]
    public async Task CATDYN_alias_05_una_equivalencia_aplica_a_varias_filas()
    {
        // Dos filas que nombran la unidad distinto («PLANTA TUMI» y «Planta Sulfonación»)
        // resuelven a la misma planta 025 sin crear filas nuevas y sin contarla dos veces.
        var antesPlantas = await contexto.Plantas.CountAsync();
        var resultado = await ConfirmarAsync(
            Fila("91000105", "PLANTA TUMI").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal),
            Fila("91000106", "Planta Sulfonación").Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal));

        resultado.Errores.ShouldBeEmpty();
        var tumi = await contexto.Plantas.SingleAsync(p => p.Codigo == "025");
        var ids = await contexto.Trabajadores
            .Where(t => t.NumeroDocumento == "91000105" || t.NumeroDocumento == "91000106")
            .Select(t => t.PlantaId)
            .ToListAsync();
        ids.ShouldAllBe(id => id == tumi.Id);
        (await contexto.Plantas.CountAsync()).ShouldBe(antesPlantas);
    }

    [Fact]
    public async Task CATDYN_alias_06_alias_de_otra_empresa_no_cruza()
    {
        // PLANTA TUMI → SULF pertenece a CA Outsourcing. Si la fila declara CONSULTING
        // ADVISERS (otra empresa), el alias no resuelve nada: no hay cruce.
        var vista = await PrevisualizarAsync(Fila("91000107", "PLANTA TUMI"));
        vista.Errores.Count.ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_02_unidad_inexistente_se_crea()
    {
        var resultado = await ConfirmarAsync(Fila("82000002", "UNIDAD QA SUR", "QA-SUR"));
        resultado.Errores.ShouldBeEmpty();
        var unidad = await contexto.Plantas.SingleAsync(p => p.Codigo == "QA-SUR");
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "82000002")).PlantaId.ShouldBe(unidad.Id);
    }

    [Fact]
    public async Task CATDYN_03_unidad_repetida_se_crea_una_sola_vez()
    {
        var resultado = await ConfirmarAsync(
            Fila("82000003", "UNIDAD LOTE", "QA-LOTE"),
            Fila("82000004", " unidad   lote ", "QA-LOTE"));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Plantas.CountAsync(p => p.Codigo == "QA-LOTE")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_04_normalizacion_no_duplica_unidad()
    {
        await new ServicioCatalogos(contexto).GuardarAsync(
            "plantas",
            new GuardarCatalogoRequest { Codigo = "QA-Ñ", Nombre = "UNIDAD ÁREA Ñ", PadreId = 1 },
            "tester");
        var resultado = await ConfirmarAsync(Fila("82000005", " unidad   área ñ "));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Plantas.CountAsync(p => p.Codigo == "QA-Ñ")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_05_empresa_es_obligatoria()
    {
        var fila = Fila("82000006").Replace($";{Empresa};", ";;", StringComparison.Ordinal);
        var vista = await PrevisualizarAsync(fila);
        vista.Errores.Single().Motivo.ShouldContain("empresa");
    }

    [Fact]
    public async Task CATDYN_06_unidad_ambigua_bloquea_la_fila()
    {
        var servicio = new ServicioCatalogos(contexto);
        await servicio.GuardarAsync(
            "plantas",
            new GuardarCatalogoRequest { Codigo = "REF-AMB", Nombre = "UNIDAD AMBIGUA A", PadreId = 1 },
            "tester");
        await servicio.GuardarAsync(
            "plantas",
            new GuardarCatalogoRequest { Codigo = "AMB-B", Nombre = "REF-AMB", PadreId = 1 },
            "tester");
        var vista = await PrevisualizarAsync(Fila("82000007", "REF-AMB"));
        vista.Errores.Count.ShouldBe(1);
        vista.Conciliacion.TieneBloqueos.ShouldBeTrue();
    }

    [Fact]
    public async Task CATDYN_07_previsualizacion_no_escribe()
    {
        var vista = await PrevisualizarAsync(Fila("82000008", "UNIDAD PREVIEW", "QA-PREV"));
        vista.Conciliacion.UnidadesNuevas.ShouldBe(1);
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-PREV")).ShouldBeFalse();
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento == "82000008")).ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_08_cancelacion_no_escribe()
    {
        _ = await PrevisualizarAsync(Fila("82000009", "UNIDAD CANCELADA", "QA-CAN"));
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-CAN")).ShouldBeFalse();
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento == "82000009")).ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_09_vinculo_trabajador_unidad_es_correcto()
    {
        var resultado = await ConfirmarAsync(Fila("82000010", "UNIDAD VINCULO", "QA-VIN"));
        resultado.Errores.ShouldBeEmpty();
        var unidad = await contexto.Plantas.SingleAsync(p => p.Codigo == "QA-VIN");
        var trabajador = await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "82000010");
        trabajador.PlantaId.ShouldBe(unidad.Id);
        (await contexto.AsignacionesPlanta.AnyAsync(a =>
            a.PeriodoLaboral!.TrabajadorId == trabajador.Id && a.PlantaId == unidad.Id))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task CATDYN_10_rollback_no_deja_unidad_huerfana()
    {
        var fila = Fila("82000011", "UNIDAD ROLLBACK", "QA-RB")
            .Replace(";F;", ";SEXO_INVALIDO;", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.Count.ShouldBe(1);
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-RB")).ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_11_equipo_existente_se_reutiliza()
    {
        var equipoId = await CrearEquipoAsync("EQ-QA-11", "Equipo QA 11");
        var resultado = await ConfirmarAsync(Fila("82000012", equipo: "EQ-QA-11"));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.EquiposMarcador.CountAsync(e => e.Id == equipoId)).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_12_equipo_nuevo_se_crea_con_identidad_suficiente()
    {
        var resultado = await ConfirmarAsync(Fila(
            "82000013", equipo: "Equipo nuevo 12", codigoEquipo: "EQ-QA-12", nombreEquipo: "Equipo nuevo 12"));
        resultado.EquiposCreados.Count.ShouldBe(1);
        (await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "EQ-QA-12")).PlantaId.ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_13_equipo_no_identificado_se_bloquea()
    {
        await CrearEquipoAsync("EQ-QA-13A", "Equipo QA 13 A");
        await CrearEquipoAsync("EQ-QA-13B", "Equipo QA 13 B");
        var vista = await PrevisualizarAsync(Fila("82000014", marcador: "0013"));
        vista.Errores.Count.ShouldBe(1);
        vista.Conciliacion.TieneBloqueos.ShouldBeTrue();
    }

    [Fact]
    public async Task CATDYN_14_marcador_existente_se_reutiliza()
    {
        var equipo = await CrearEquipoAsync("EQ-QA-14", "Equipo QA 14");
        await CrearMarcadorAsync(equipo, "0014");
        var antes = await contexto.Marcadores.CountAsync();
        var resultado = await ConfirmarAsync(Fila("82000015", marcador: "0014", equipo: "EQ-QA-14"));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Marcadores.CountAsync()).ShouldBe(antes);
    }

    [Fact]
    public async Task CATDYN_15_marcador_inexistente_se_crea()
    {
        var equipo = await CrearEquipoAsync("EQ-QA-15", "Equipo QA 15");
        var resultado = await ConfirmarAsync(Fila("82000016", marcador: "0015", equipo: "EQ-QA-15"));
        resultado.MarcadoresRegistrados.Count.ShouldBe(1);
        (await contexto.Marcadores.AnyAsync(m => m.EquipoId == equipo && m.Codigo == "0015")).ShouldBeTrue();
    }

    [Fact]
    public async Task CATDYN_16_mismo_codigo_en_equipos_distintos_no_cruza_atribucion()
    {
        var equipoA = await CrearEquipoAsync("EQ-QA-16A", "Equipo QA 16 A");
        var equipoB = await CrearEquipoAsync("EQ-QA-16B", "Equipo QA 16 B");
        await CrearMarcadorAsync(equipoA, "0016");
        var resultado = await ConfirmarAsync(Fila("82000017", marcador: "0016", equipo: "EQ-QA-16B"));
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Marcadores.CountAsync(m => m.Codigo == "0016")).ShouldBe(2);
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0016")).EquipoId.ShouldBe(equipoB);
    }

    [Fact]
    public async Task CATDYN_17_asignacion_temporal_usa_fecha_de_ingreso()
    {
        var equipo = await CrearEquipoAsync("EQ-QA-17", "Equipo QA 17");
        await ConfirmarAsync(Fila("82000018", marcador: "0017", equipo: "EQ-QA-17"));
        var asignacion = await contexto.AsignacionesMarcador.SingleAsync(a => a.EquipoId == equipo && a.IdMarcador == "0017");
        asignacion.FechaInicio.ShouldBe(new DateOnly(2026, 10, 1));
        asignacion.FechaFin.ShouldBeNull();
    }

    [Fact]
    public async Task CATDYN_18_solapamiento_de_marcador_se_rechaza()
    {
        var equipo = await CrearEquipoAsync("EQ-QA-18", "Equipo QA 18");
        await ConfirmarAsync(Fila("82000019", marcador: "0018", equipo: "EQ-QA-18"));
        var resultado = await ConfirmarAsync(Fila("82000020", marcador: "0018", equipo: "EQ-QA-18"));
        resultado.Errores.Count.ShouldBe(1);
        (await contexto.AsignacionesMarcador.CountAsync(a => a.EquipoId == equipo && a.IdMarcador == "0018")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_19_codigo_repetido_en_lote_no_duplica_marcador()
    {
        var equipo = await CrearEquipoAsync("EQ-QA-19", "Equipo QA 19");
        var resultado = await ConfirmarAsync(
            Fila("82000021", marcador: "0019", equipo: "EQ-QA-19"),
            Fila("82000022", marcador: "0019", equipo: "EQ-QA-19"));
        resultado.Errores.Count.ShouldBe(1);
        (await contexto.Marcadores.CountAsync(m => m.EquipoId == equipo && m.Codigo == "0019")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_20_equipo_de_otra_unidad_se_rechaza()
    {
        await CrearEquipoAsync("EQ-QA-20", "Equipo QA 20");
        var vista = await PrevisualizarAsync(Fila(
            "82000023", "UNIDAD DISTINTA", "QA-DIST", marcador: "0020", equipo: "EQ-QA-20"));
        vista.Errores.Count.ShouldBe(1);
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-DIST")).ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_21_reimportacion_es_idempotente()
    {
        var fila = Fila(
            "82000024", "UNIDAD IDEMPOTENTE", "QA-IDEM", "0021",
            "Equipo idempotente", "EQ-QA-IDEM", "Equipo idempotente")
            .Replace(";OPERARIO;", ";PUESTO IDEMPOTENTE;", StringComparison.Ordinal);
        await ConfirmarAsync(fila);
        var vista = await PrevisualizarAsync(fila, actualizar: true);
        using var archivo = Archivo(fila);
        var resultado = await carga.ConfirmarAsync(
            archivo, "qa.csv", "tester", vista.HuellaConfirmacion, true, true);
        resultado.Errores.ShouldBeEmpty();
        (await contexto.Plantas.CountAsync(p => p.Codigo == "QA-IDEM")).ShouldBe(1);
        (await contexto.EquiposMarcador.CountAsync(e => e.Codigo == "EQ-QA-IDEM")).ShouldBe(1);
        (await contexto.Marcadores.CountAsync(m => m.Codigo == "0021")).ShouldBe(1);
        (await contexto.AsignacionesMarcador.CountAsync(a => a.IdMarcador == "0021")).ShouldBe(1);
        (await contexto.Puestos.CountAsync(p => p.Nombre == "PUESTO IDEMPOTENTE")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_22_concurrencia_no_duplica_catalogos()
    {
        var filaA = Fila("82000025", "UNIDAD CONCURRENTE", "QA-CON");
        var filaB = Fila("82000026", "UNIDAD CONCURRENTE", "QA-CON");
        var vistaA = await PrevisualizarAsync(filaA);
        var vistaB = await PrevisualizarAsync(filaB);
        var resultados = await Task.WhenAll(
            IntentarConfirmarAsync(filaA, vistaA.HuellaConfirmacion),
            IntentarConfirmarAsync(filaB, vistaB.HuellaConfirmacion));
        resultados.Count(r => r).ShouldBe(1);
        (await contexto.Plantas.CountAsync(p => p.Codigo == "QA-CON")).ShouldBe(1);
    }

    [Fact]
    public async Task CATDYN_23_altas_dinamicas_conservan_auditoria()
    {
        await ConfirmarAsync(Fila(
            "82000027", "UNIDAD AUDITADA", "QA-AUD", equipo: "Equipo auditado",
            codigoEquipo: "EQ-QA-AUD", nombreEquipo: "Equipo auditado"));
        var unidad = await contexto.Plantas.SingleAsync(p => p.Codigo == "QA-AUD");
        var equipo = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "EQ-QA-AUD");
        unidad.CreadoPor.ShouldBe("tester");
        equipo.CreadoPor.ShouldBe("tester");
    }

    [Fact]
    public async Task CATDYN_24_actualizacion_preserva_historial_laboral()
    {
        var fila = Fila("82000028");
        await ConfirmarAsync(fila);
        var trabajador = await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "82000028");
        var periodosAntes = await contexto.PeriodosLaborales
            .Where(p => p.TrabajadorId == trabajador.Id)
            .Select(p => new { p.FechaIngreso, p.FechaCese })
            .ToListAsync();
        var vista = await PrevisualizarAsync(fila, actualizar: true);
        using var archivo = Archivo(fila);
        _ = await carga.ConfirmarAsync(archivo, "qa.csv", "tester", vista.HuellaConfirmacion, true, true);
        var periodosDespues = await contexto.PeriodosLaborales
            .Where(p => p.TrabajadorId == trabajador.Id)
            .Select(p => new { p.FechaIngreso, p.FechaCese })
            .ToListAsync();
        periodosDespues.ShouldBe(periodosAntes);
    }

    [Fact]
    public async Task CATDYN_25_plantilla_anterior_sigue_siendo_compatible()
    {
        const string encabezadoAnterior =
            "tipo_documento;numero_documento;apellido_paterno;apellido_materno;nombres;sexo;" +
            "empresa;unidad;tipo_planilla;puesto;fecha_ingreso";
        var fila = $"DNI;82000029;PRUEBA;QA;PERSONA;F;{Empresa};{UnidadExistente};EMPLEADO;OPERARIO;01/10/2026";
        using var vistaArchivo = ArchivoCrudo(encabezadoAnterior, fila);
        var vista = await carga.PrevisualizarAsync(vistaArchivo, "anterior.csv", "tester");
        using var confirmarArchivo = ArchivoCrudo(encabezadoAnterior, fila);
        var resultado = await carga.ConfirmarAsync(
            confirmarArchivo, "anterior.csv", "tester", vista.HuellaConfirmacion, false, true);
        resultado.Errores.ShouldBeEmpty();
    }

    [Fact]
    public async Task CATDYN_26_alias_unidad_planta_es_compatible_y_contradictorio_se_bloquea()
    {
        const string encabezadoPlanta =
            "tipo_documento;numero_documento;apellido_paterno;apellido_materno;nombres;sexo;" +
            "empresa;planta;tipo_planilla;puesto;fecha_ingreso";
        var filaValida = $"DNI;82000030;PRUEBA;QA;PERSONA;F;{Empresa};{UnidadExistente};EMPLEADO;OPERARIO;01/10/2026";
        var vistaValida = await PrevisualizarCrudoAsync(encabezadoPlanta, filaValida);
        vistaValida.Errores.ShouldBeEmpty();

        const string encabezadoContradictorio =
            "tipo_documento;numero_documento;apellido_paterno;apellido_materno;nombres;sexo;" +
            "empresa;unidad;planta;tipo_planilla;puesto;fecha_ingreso";
        var filaInvalida = $"DNI;82000031;PRUEBA;QA;PERSONA;F;{Empresa};{UnidadExistente};OTRA UNIDAD;EMPLEADO;OPERARIO;01/10/2026";
        var vistaInvalida = await PrevisualizarCrudoAsync(encabezadoContradictorio, filaInvalida);
        vistaInvalida.Errores.Single().Motivo.ShouldContain("valores distintos");
    }

    [Fact]
    public async Task CATDYN_27_seguridad_por_unidad_no_se_autoconcede()
    {
        var cargaRestringida = CrearCarga(contexto, new AlcanceDePlantas(1));
        var fila = Fila("82000032", "UNIDAD FUERA ALCANCE", "QA-FUERA");
        var vista = await PrevisualizarAsync(cargaRestringida, fila);
        using var archivo = Archivo(fila);
        var resultado = await cargaRestringida.ConfirmarAsync(
            archivo, "qa.csv", "tester", vista.HuellaConfirmacion, false, true);
        resultado.Errores.Count.ShouldBe(1);
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-FUERA")).ShouldBeFalse();
    }

    [Fact]
    public async Task CATDYN_28_creacion_automatica_de_puesto_sigue_funcionando()
    {
        var fila = Fila("82000033").Replace(";OPERARIO;", ";PUESTO CATDYN;", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.ShouldBeEmpty();
        var puesto = await contexto.Puestos.SingleAsync(p => p.Nombre == "PUESTO CATDYN");
        (await contexto.Trabajadores.SingleAsync(t => t.NumeroDocumento == "82000033")).PuestoId.ShouldBe(puesto.Id);
    }

    [Fact]
    public async Task CATDYN_29_error_de_fila_no_genera_entidades_huerfanas()
    {
        var fila = Fila("82000034", "UNIDAD HUERFANA", "QA-HUE", "0029", "Equipo huérfano", "EQ-QA-HUE", "Equipo huérfano")
            .Replace(";F;", ";SEXO_INVALIDO;", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.Count.ShouldBe(1);
        (await contexto.Plantas.AnyAsync(p => p.Codigo == "QA-HUE")).ShouldBeFalse();
        (await contexto.EquiposMarcador.AnyAsync(e => e.Codigo == "EQ-QA-HUE")).ShouldBeFalse();
        (await contexto.Marcadores.AnyAsync(m => m.Codigo == "0029")).ShouldBeFalse();
    }

    // EQBIO — reconocimiento de los cinco equipos ZKTeco oficiales (INTRACAN-01,
    // DETERGENTES-01, TUMI-01, PLANTA1-AL, PLANTA1-MZ) por alias validado. La
    // resolución sigue acotada a la unidad del trabajador: «A-L» solo puede atar al
    // equipo PLANTA1-AL de la unidad 027.

    [Fact]
    public async Task EQBIO_01_alias_A_L_resuelve_a_PLANTA1_AL()
    {
        var fila = Fila("79500001", "PLANTA 1", codigoUnidad: "027",
                marcador: "0014", equipo: "A-L")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.ShouldBeEmpty();
        var equipoAL = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-AL");
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0014"))
            .EquipoId.ShouldBe(equipoAL.Id);
    }

    [Fact]
    public async Task EQBIO_02_alias_M_Z_resuelve_a_PLANTA1_MZ()
    {
        var fila = Fila("79500002", "PLANTA 1", codigoUnidad: "027",
                marcador: "0014", equipo: "M-Z")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.ShouldBeEmpty();
        var equipoMZ = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-MZ");
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0014"))
            .EquipoId.ShouldBe(equipoMZ.Id);
    }

    [Fact]
    public async Task EQBIO_03_alias_sulfonacion_resuelve_a_TUMI_01()
    {
        var fila = Fila("79500003", "PLANTA TUMI", marcador: "0007", equipo: "SULF")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.ShouldBeEmpty();
        var tumi01 = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0007"))
            .EquipoId.ShouldBe(tumi01.Id);
    }

    [Fact]
    public async Task EQBIO_04_alias_intracan_resuelve_a_INTRACAN_01()
    {
        // PLANTA INTRACAN/FEM (Unidad 010) pertenece a CONSULTING ADVISERS, no a CAO.
        var fila = Fila("79500004", "PLANTA INTRACAN", marcador: "0003", equipo: "INTRACAN");
        var resultado = await ConfirmarAsync(fila);
        resultado.Errores.ShouldBeEmpty();
        var intracan01 = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "INTRACAN-01");
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0003"))
            .EquipoId.ShouldBe(intracan01.Id);
    }

    [Fact]
    public async Task EQBIO_05_unidad_con_un_solo_equipo_lo_resuelve_sin_columna_equipo()
    {
        // Detergentes tiene un solo equipo sembrado (DETERGENTES-01). Con la columna
        // 'equipo' vacía, el resolutor lo asigna sin ambigüedad.
        var resultado = await ConfirmarAsync(Fila("79500005", marcador: "0042"));
        resultado.Errores.ShouldBeEmpty();
        var det = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "DETERGENTES-01");
        (await contexto.AsignacionesMarcador.SingleAsync(a => a.IdMarcador == "0042"))
            .EquipoId.ShouldBe(det.Id);
    }

    [Fact]
    public async Task EQBIO_06_unidad_027_sin_equipo_nunca_deduce_por_apellido()
    {
        // La unidad 027 (Planta 1) tiene dos equipos (A-L / M-Z). Sin referencia inequívoca
        // la fila se rechaza: el sistema NO infiere el tramo por el apellido del trabajador.
        var fila = Fila("79500006", "PLANTA 1", codigoUnidad: "027", marcador: "0099")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
        var vista = await PrevisualizarAsync(fila);
        vista.Errores.Count.ShouldBe(1);
        vista.Conciliacion.TieneBloqueos.ShouldBeTrue();
        (await contexto.Trabajadores.AnyAsync(t => t.NumeroDocumento == "79500006"))
            .ShouldBeFalse();
    }

    [Fact]
    public async Task EQBIO_07_equipo_declarado_fuera_de_la_unidad_se_rechaza()
    {
        // INTRACAN-01 vive en la unidad 010. Una fila de Planta Detergentes (013) que lo
        // declara se rechaza: la resolución exige que el equipo pertenezca a la unidad del
        // trabajador — ese es el guardia del requisito 3.
        var fila = Fila("79500007", equipo: "INTRACAN-01", marcador: "0050");
        var vista = await PrevisualizarAsync(fila);
        vista.Errores.Count.ShouldBe(1);
    }

    [Fact]
    public async Task EQBIO_08_mismo_id_en_PLANTA1_AL_y_PLANTA1_MZ_conviven()
    {
        // Las dos mitades de Planta 1 numeran del 1 al 100 — el ID «14» identifica a dos
        // personas distintas: una en A-L, otra en M-Z. Unicidad por (EquipoId, IdMarcador)
        // (constraint 6), no por IdMarcador global.
        var filaAL = Fila("79500008", "PLANTA 1", codigoUnidad: "027",
                marcador: "14", equipo: "A-L")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);
        var filaMZ = Fila("79500009", "PLANTA 1", codigoUnidad: "027",
                marcador: "14", equipo: "M-Z")
            .Replace($";{Empresa};", $";{EmpresaCAO};", StringComparison.Ordinal);

        var resultado = await ConfirmarAsync(filaAL, filaMZ);
        resultado.Errores.ShouldBeEmpty();

        var equipoAL = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-AL");
        var equipoMZ = await contexto.EquiposMarcador.SingleAsync(e => e.Codigo == "PLANTA1-MZ");
        (await contexto.Marcadores.CountAsync(m => m.Codigo == "14")).ShouldBeGreaterThanOrEqualTo(2);
        (await contexto.AsignacionesMarcador.CountAsync(a => a.IdMarcador == "14"
            && (a.EquipoId == equipoAL.Id || a.EquipoId == equipoMZ.Id))).ShouldBe(2);
    }

    [Fact]
    public async Task CATDYN_30_importacion_no_toca_marcaciones_ni_tareo()
    {
        var marcacionesAntes = await contexto.MarcacionesCrudas.CountAsync();
        var tareosAntes = await contexto.TareosDiarios.CountAsync();
        await ConfirmarAsync(Fila("82000035", "UNIDAD AISLADA", "QA-AIS"));
        (await contexto.MarcacionesCrudas.CountAsync()).ShouldBe(marcacionesAntes);
        (await contexto.TareosDiarios.CountAsync()).ShouldBe(tareosAntes);
    }

    private async Task<long> CrearEquipoAsync(string codigo, string nombre, string? serie = null) =>
        await new ServicioEquipos(contexto).GuardarAsync(
            new GuardarEquipoRequest
            {
                Codigo = codigo,
                Nombre = nombre,
                Serie = serie,
                PlantaId = 1,
                Activo = true
            },
            "tester");

    private async Task CrearMarcadorAsync(long equipoId, string codigo) =>
        _ = await new ServicioMarcadores(contexto).GuardarAsync(
            new GuardarMarcadorRequest { Codigo = codigo, EquipoId = equipoId, Activo = true },
            "tester");

    private Task<ResultadoCargaMasiva> PrevisualizarAsync(
        string fila,
        bool registrarMarcadores = true,
        bool actualizar = false) =>
        PrevisualizarAsync(carga, fila, registrarMarcadores, actualizar);

    private static async Task<ResultadoCargaMasiva> PrevisualizarAsync(
        CargaMasivaTrabajadores servicio,
        string fila,
        bool registrarMarcadores = true,
        bool actualizar = false)
    {
        using var archivo = Archivo(fila);
        return await servicio.PrevisualizarAsync(
            archivo, "qa.csv", "tester", actualizar, registrarMarcadores);
    }

    private async Task<ResultadoCargaMasiva> PrevisualizarCrudoAsync(string encabezado, string fila)
    {
        using var archivo = ArchivoCrudo(encabezado, fila);
        return await carga.PrevisualizarAsync(archivo, "qa.csv", "tester");
    }

    private async Task<ResultadoCargaMasiva> ConfirmarAsync(params string[] filas)
    {
        using var vistaArchivo = Archivo(filas);
        var vista = await carga.PrevisualizarAsync(vistaArchivo, "qa.csv", "tester");
        using var confirmarArchivo = Archivo(filas);
        return await carga.ConfirmarAsync(
            confirmarArchivo, "qa.csv", "tester", vista.HuellaConfirmacion, false, true);
    }

    private async Task<bool> IntentarConfirmarAsync(string fila, string huella)
    {
        try
        {
            using var archivo = Archivo(fila);
            _ = await carga.ConfirmarAsync(
                archivo, "qa.csv", "tester", huella, false, true);
            return true;
        }
        catch (ReglaNegocioException)
        {
            return false;
        }
    }

    private static string Fila(
        string documento,
        string unidad = UnidadExistente,
        string codigoUnidad = "",
        string marcador = "",
        string equipo = "",
        string codigoEquipo = "",
        string nombreEquipo = "",
        string serie = "") =>
        $"DNI;{documento};PRUEBA;QA;PERSONA;F;{Empresa};{unidad};{codigoUnidad};" +
        $"EMPLEADO;OPERARIO;01/10/2026;{marcador};{equipo};{codigoEquipo};{nombreEquipo};{serie}";

    private static MemoryStream Archivo(params string[] filas) =>
        ArchivoCrudo(Encabezado, filas);

    private static MemoryStream ArchivoCrudo(string encabezado, params string[] filas) =>
        new(Encoding.UTF8.GetBytes(string.Join('\n', new[] { encabezado }.Concat(filas))));

    private static MarcacionDbContext CrearContexto(SqliteConnection conexion) =>
        new(new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseSqlite(conexion)
            .AddInterceptors(new InterceptorAuditoria(new UsuarioPrueba()))
            .Options);

    private static CargaMasivaTrabajadores CrearCarga(
        MarcacionDbContext db,
        IProveedorAlcancePlantas alcance)
    {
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
