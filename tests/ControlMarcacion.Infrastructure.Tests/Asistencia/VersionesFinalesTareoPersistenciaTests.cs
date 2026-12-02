using System.Globalization;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Asistencia.Versiones;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// F5-B2: persistencia de las versiones finales del tareo. Todo sobre archivos SQLite temporales
/// (<c>Path.GetTempPath()</c>), nunca la base canónica ni ProgramData: migra desde cero y desde el
/// esquema anterior, comprueba índices, claves foráneas, la inmutabilidad (triggers y guarda del
/// contexto) y documenta las diferencias entre el esquema migrado y el de <c>EnsureCreated</c>.
/// </summary>
#pragma warning disable CA1001 // xUnit libera recursos con IAsyncLifetime.
public sealed class VersionesFinalesTareoPersistenciaTests : IAsyncLifetime
{
    private const string MigracionAnterior = "20261117201353_AmpliarVentanaIngresoDiu";

    private static readonly string[] TablasNuevas =
    [
        "version_tareo", "version_tareo_trabajador", "version_tareo_dia",
        "version_tareo_anexo", "entrega_version_tareo"
    ];

    private readonly List<string> archivos = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var archivo in archivos)
        {
            foreach (var ruta in new[] { archivo, $"{archivo}-wal", $"{archivo}-shm" })
            {
                if (File.Exists(ruta))
                {
                    File.Delete(ruta);
                }
            }
        }

        return Task.CompletedTask;
    }

    // ───────────── infraestructura de las pruebas ─────────────

    private MarcacionDbContext NuevoContexto()
    {
        // Ruta explícita y temporal: la prueba nunca abre la base canónica ni ProgramData.
        var ruta = Path.Combine(Path.GetTempPath(), $"control-marcacion-versiones-tareo-{Guid.NewGuid():N}.db");
        archivos.Add(ruta);
        return new MarcacionDbContext(
            new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite($"Data Source={ruta}").Options);
    }

    private async Task<MarcacionDbContext> MigradoAsync()
    {
        var contexto = NuevoContexto();
        await contexto.GetService<IMigrator>().MigrateAsync();
        return contexto;
    }

    private async Task<MarcacionDbContext> CreadoConEnsureCreatedAsync()
    {
        var contexto = NuevoContexto();
        await contexto.Database.EnsureCreatedAsync();
        return contexto;
    }

    private static async Task<T> EscalarAsync<T>(MarcacionDbContext contexto, string sql)
    {
        var conexion = contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;
        var resultado = await comando.ExecuteScalarAsync();
        return resultado is null or DBNull ? default! : (T)Convert.ChangeType(resultado, typeof(T), CultureInfo.InvariantCulture);
    }

    private static async Task<int> EjecutarAsync(MarcacionDbContext contexto, string sql)
    {
        var conexion = contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;
        return await comando.ExecuteNonQueryAsync();
    }

    /// <summary>Ejecuta la sentencia esperando que SQLite la rechace y devuelve el mensaje del rechazo.</summary>
    private static async Task<string> RechazoAsync(MarcacionDbContext contexto, string sql) =>
        (await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, sql))).Message;

    private static async Task<List<string>> ColumnaAsync(MarcacionDbContext contexto, string sql)
    {
        var conexion = contexto.Database.GetDbConnection();
        if (conexion.State != System.Data.ConnectionState.Open)
        {
            await conexion.OpenAsync();
        }

        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;
        var resultado = new List<string>();
        await using var lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
        {
            resultado.Add(Convert.ToString(lector[0], CultureInfo.InvariantCulture)!);
        }

        return resultado;
    }

    /// <summary>Dos trabajadores en la planta 3, para que las claves foráneas del padrón tengan a quién apuntar.</summary>
    private static async Task<(long Ana, long Beto)> CrearTrabajadoresAsync(MarcacionDbContext contexto)
    {
        Trabajador Nuevo(string documento, string nombres)
        {
            var t = new Trabajador
            {
                TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "VERSION",
                ApellidoMaterno = "PRUEBA", Nombres = nombres, Sexo = Sexo.Masculino, EmpresaId = 2,
                TipoPlanilla = TipoPlanilla.Obrero, PlantaId = 3, PuestoId = 1, FechaIngreso = new DateOnly(2020, 1, 1)
            };
            t.AbrirVinculo("prueba");
            return t;
        }

        var ana = Nuevo("30000001", "ANA");
        var beto = Nuevo("30000002", "BETO");
        contexto.Trabajadores.AddRange(ana, beto);
        await contexto.SaveChangesAsync();
        return (ana.Id, beto.Id);
    }

    /// <summary>Una versión completa y sellada: padrón, días (incluido uno sin marcaciones) y un anexo.</summary>
    private static VersionTareo ArmarVersion(long ana, long beto, int numero = 1)
    {
        var version = new VersionTareo
        {
            PlantaId = 3,
            PeriodoId = 1,
            Numero = numero,
            PlantaNombre = "PLANTA 1",
            PeriodoCodigo = "2026-07",
            PeriodoNombre = "Julio 2026",
            FechaInicio = new DateOnly(2026, 7, 1),
            FechaFin = new DateOnly(2026, 7, 31),
            RazonSocial = "CA OUTSOURCING SAC",
            NombreMes = "JULIO",
            ValidadaEn = new DateTime(2026, 8, 3, 10, 15, 30, 123).AddTicks(4567),
            ValidadaPor = "coordinador",
            Motivo = "Primera versión",
            CalculoMasAntiguo = new DateTime(2026, 8, 2, 9, 0, 0),
            VersionMotor = "motor-2026.11"
        };

        version.Trabajadores.Add(new VersionTareoTrabajador
        {
            TrabajadorId = ana, Orden = 1, Documento = "30000001", ApellidosYNombres = "VERSION PRUEBA, ANA",
            Empresa = "CA OUTSOURCING SAC", Planta = "PLANTA 1", Centro = "066G", CentroCosto = "PE21400303",
            DescripcionCeco = "Manufactura", Area = "ENVASADO", FechaIngreso = new DateOnly(2020, 1, 1)
        });
        version.Trabajadores.Add(new VersionTareoTrabajador
        {
            TrabajadorId = beto, Orden = 2, Documento = "30000002", ApellidosYNombres = "VERSION PRUEBA, BETO",
            Empresa = "CA OUTSOURCING SAC", Planta = "PLANTA 1", FechaIngreso = new DateOnly(2020, 1, 1),
            FechaCese = new DateOnly(2026, 7, 20)
        });

        version.Dias.Add(new VersionTareoDia
        {
            TrabajadorId = ana, Fecha = new DateOnly(2026, 7, 6), TurnoId = 1, CodigoTurno = "DIU",
            Estado = EstadoTareo.Puntual,
            EntradaReal = new DateTime(2026, 7, 6, 6, 58, 12).AddTicks(1234567),
            SalidaReal = new DateTime(2026, 7, 6, 17, 25, 40),
            MinutosTrabajados = 576, MinutosOrdinarios = 576,
            Observacion = "Entrada 06:58, salida 17:25.", CalculadoEn = new DateTime(2026, 8, 2, 9, 0, 0)
        });
        version.Dias.Add(new VersionTareoDia
        {
            // Beto no marcó nunca: consta igualmente.
            TrabajadorId = beto, Fecha = new DateOnly(2026, 7, 6), TurnoId = 1, CodigoTurno = "DIU",
            Estado = EstadoTareo.Falta, Observacion = "No registró marcaciones."
        });

        version.Anexos.Add(new VersionTareoAnexo
        {
            Tipo = TipoAnexoTareo.DescansoMedico, Orden = 1, TrabajadorId = beto, Mes = "JULIO",
            Empresa = "CA OUTSOURCING SAC", FechaInicio = new DateOnly(2026, 7, 10), FechaFin = new DateOnly(2026, 7, 14),
            DiasEnElMes = 5, Contingencia = "ENFERMEDAD COMUN", CentroAtencion = "ESSALUD", Observacion = "DESCANSO MEDICO"
        });

        version.Sellar();
        return version;
    }

    private static async Task<VersionTareo> GuardarVersionAsync(MarcacionDbContext contexto, int numero = 1)
    {
        var (ana, beto) = numero == 1 ? await CrearTrabajadoresAsync(contexto) : await IdsExistentesAsync(contexto);
        var version = ArmarVersion(ana, beto, numero);
        contexto.VersionesTareo.Add(version);
        await contexto.SaveChangesAsync();
        return version;
    }

    private static async Task<(long, long)> IdsExistentesAsync(MarcacionDbContext contexto)
    {
        var ids = await contexto.Trabajadores.AsNoTracking().OrderBy(t => t.Id).Select(t => t.Id).ToListAsync();
        return (ids[0], ids[1]);
    }

    private static async Task<VersionTareo> CargarVersionAsync(MarcacionDbContext contexto, long id) =>
        await contexto.VersionesTareo.AsNoTracking()
            .Include(v => v.Trabajadores).Include(v => v.Dias).Include(v => v.Anexos)
            .SingleAsync(v => v.Id == id);

    // ═════════════════ migración ═════════════════

    [Fact]
    public async Task Desde_cero_la_migracion_crea_tablas_indices_claves_foraneas_y_triggers()
    {
        await using var contexto = await MigradoAsync();

        var tablas = await ColumnaAsync(contexto, "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name");
        foreach (var tabla in TablasNuevas)
        {
            tablas.ShouldContain(tabla);
        }

        // Índices únicos pedidos: número de versión por planta y periodo; orden del padrón y anexos.
        async Task<List<string>> UnicosAsync(string tabla) => await ColumnaAsync(contexto,
            $"SELECT name FROM pragma_index_list('{tabla}') WHERE \"unique\" = 1 AND origin = 'c' ORDER BY name");

        (await UnicosAsync("version_tareo")).ShouldBe(["uq_version_tareo_planta_periodo_numero"]);
        (await UnicosAsync("version_tareo_trabajador")).ShouldBe(["uq_version_tareo_trabajador_orden"]);
        (await UnicosAsync("version_tareo_anexo")).ShouldBe(["uq_version_tareo_anexo_tipo_orden"]);
        (await UnicosAsync("entrega_version_tareo")).ShouldBe(["uq_entrega_version_tareo_version"]);

        // Un día por trabajador y fecha: la clave primaria compuesta lo garantiza.
        (await ColumnaAsync(contexto,
            "SELECT name FROM pragma_table_info('version_tareo_dia') WHERE pk > 0 ORDER BY pk"))
            .ShouldBe(["version_tareo_id", "trabajador_id", "fecha"]);
        (await ColumnaAsync(contexto,
            "SELECT name FROM pragma_table_info('version_tareo_trabajador') WHERE pk > 0 ORDER BY pk"))
            .ShouldBe(["version_tareo_id", "trabajador_id"]);

        // Claves foráneas: todas Restrict (ningún borrado en cascada).
        async Task<List<string>> ForaneasAsync(string tabla) => await ColumnaAsync(contexto,
            $"SELECT \"table\" || ':' || \"from\" || ':' || on_delete FROM pragma_foreign_key_list('{tabla}') ORDER BY 1");

        (await ForaneasAsync("version_tareo")).ShouldBe(
            ["periodo:periodo_id:RESTRICT", "planta:planta_id:RESTRICT"]);
        (await ForaneasAsync("version_tareo_trabajador")).ShouldBe(
            ["trabajador:trabajador_id:RESTRICT", "version_tareo:version_tareo_id:RESTRICT"]);
        (await ForaneasAsync("version_tareo_dia")).ShouldBe(
        [
            "turno:turno_id:RESTRICT",
            "version_tareo:version_tareo_id:RESTRICT",
            "version_tareo_trabajador:trabajador_id:RESTRICT",
            "version_tareo_trabajador:version_tareo_id:RESTRICT"
        ]);
        (await ForaneasAsync("version_tareo_anexo")).ShouldAllBe(f => f.EndsWith(":RESTRICT", StringComparison.Ordinal));
        (await ForaneasAsync("entrega_version_tareo")).ShouldBe(["version_tareo:version_tareo_id:RESTRICT"]);

        // Un UPDATE y un DELETE bloqueados por tabla.
        var triggers = await ColumnaAsync(contexto, "SELECT name FROM sqlite_master WHERE type='trigger' AND (tbl_name LIKE 'version_tareo%' OR tbl_name = 'entrega_version_tareo') ORDER BY name");
        // Solo los de las tablas de versiones: otros módulos pueden tener sus propios triggers.
        triggers.Count.ShouldBe(TablasNuevas.Length * 2);
        foreach (var tabla in TablasNuevas)
        {
            triggers.ShouldContain($"trg_{tabla}_sin_update");
            triggers.ShouldContain($"trg_{tabla}_sin_delete");
        }
    }

    [Fact]
    public async Task Desde_el_esquema_anterior_la_migracion_es_aditiva_conserva_los_datos_y_no_inventa_versiones()
    {
        var contexto = NuevoContexto();
        await using var _ = contexto;
        var migrador = contexto.GetService<IMigrator>();
        await migrador.MigrateAsync(MigracionAnterior);

        (await ColumnaAsync(contexto, "SELECT name FROM sqlite_master WHERE name LIKE 'version_tareo%'")).ShouldBeEmpty();

        // Datos existentes en el esquema anterior: un trabajador con su vínculo y un tareo calculado.
        var (ana, _) = await CrearTrabajadoresAsync(contexto);
        // Con SQL y solo las columnas de entonces: el modelo actual tiene columnas posteriores (turnos vecinos).
        await EjecutarAsync(contexto, $@"
            INSERT INTO tareo_diario (periodo_id, trabajador_id, fecha, turno_id, minutos_trabajados, minutos_ordinarios,
              minutos_extra25, minutos_extra35, minutos_nocturnos, minutos_extra25_nocturnos, minutos_extra35_nocturnos,
              minutos_tardanza, minutos_salida_anticipada, tipo_dia_no_laborable, es_descanso_programado,
              coincidencia_feriado_descanso, estado, requiere_validacion, marcaciones_fuera_ventana, calculado_en,
              creado_en, activo)
            VALUES (1, {ana}, '2026-07-06', 1, 576, 576, 0,0,0,0,0, 0, 0, 'Ninguno', 0, 'Ninguna', 'Puntual', 0, 0,
              '2026-08-02 09:00:00', '2026-08-02 09:00:00', 1)");

        var antes = await FotoAsync(contexto);
        antes["trabajador"].ShouldNotBeEmpty();
        antes["tareo_diario"].ShouldNotBeEmpty();

        await migrador.MigrateAsync();

        var despues = await FotoAsync(contexto);
        foreach (var (tabla, filas) in antes)
        {
            despues[tabla].ShouldBe(filas, $"la tabla {tabla} no debe cambiar");
        }

        foreach (var tabla in TablasNuevas)
        {
            (await EscalarAsync<long>(contexto, $"SELECT COUNT(*) FROM {tabla}")).ShouldBe(0L,
                $"{tabla} nace vacía: no se inventa ningún tareo histórico");
        }

        // La migración solo agregó tablas, índices y triggers; no tocó columnas de tablas existentes.
        (await ColumnaAsync(contexto,
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"))
            .Except(antes.Keys).Except(["__EFMigrationsHistory"])
            // Migra hasta la última: las tablas de otras fases (p. ej. cuadrillas) también aparecen y no son de esta prueba.
            .Where(n => n.StartsWith("version_tareo", StringComparison.Ordinal) || n == "entrega_version_tareo")
            .Order().ToList()
            .ShouldBe([.. TablasNuevas.Order()]);
    }

    [Fact]
    public async Task Revertir_la_migracion_vacia_deja_el_esquema_anterior_y_los_datos_intactos()
    {
        await using var contexto = await MigradoAsync();
        await CrearTrabajadoresAsync(contexto);
        var antes = await FotoAsync(contexto);

        await contexto.GetService<IMigrator>().MigrateAsync(MigracionAnterior);

        (await ColumnaAsync(contexto, "SELECT name FROM sqlite_master WHERE name LIKE '%version_tareo%'")).ShouldBeEmpty();
        var despues = await FotoAsync(contexto);
        foreach (var (tabla, filas) in despues)
        {
            antes[tabla].ShouldBe(filas, tabla);
        }
    }

    /// <summary>Todas las filas de todas las tablas que existían antes, para comparar byte a byte.</summary>
    private static async Task<Dictionary<string, List<string>>> FotoAsync(MarcacionDbContext contexto)
    {
        var tablas = await ColumnaAsync(contexto,
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' " +
            "AND name NOT LIKE '%version_tareo%' AND name <> '__EFMigrationsHistory' ORDER BY name");
        var foto = new Dictionary<string, List<string>>();
        var conexion = contexto.Database.GetDbConnection();

        foreach (var tabla in tablas)
        {
            // Las columnas que una migración posterior agregó (turnos vecinos, contexto de programación y nocturnos al 100 %)
            // no existían cuando se tomó la foto: se comparan las columnas de siempre, que es lo que no debe cambiar.
            var columnas = await ColumnaAsync(contexto,
                $"SELECT '\"' || name || '\"' FROM pragma_table_info('{tabla}') " +
                "WHERE name NOT IN ('contexto_vecinos_capturado','turno_dia_anterior_id','turno_dia_siguiente_id'," +
                "'contexto_programacion_json','minutos_extra100_nocturnos') ORDER BY cid");

            await using var comando = conexion.CreateCommand();
            comando.CommandText = $"SELECT {string.Join(",", columnas)} FROM \"{tabla}\" ORDER BY rowid";
            var filas = new List<string>();
            await using var lector = await comando.ExecuteReaderAsync();
            while (await lector.ReadAsync())
            {
                filas.Add(string.Join("|", Enumerable.Range(0, lector.FieldCount)
                    .Select(i => Convert.ToString(lector[i], CultureInfo.InvariantCulture))));
            }

            foto[tabla] = filas;
        }

        return foto;
    }

    // ═════════════════ integridad referencial e índices únicos ═════════════════

    [Fact]
    public async Task Las_restricciones_de_la_base_impiden_duplicados_y_referencias_rotas()
    {
        await using var contexto = await MigradoAsync();
        var guardada = await GuardarVersionAsync(contexto);

        // Mismo número de versión para la misma planta y periodo.
        var (ana, beto) = await IdsExistentesAsync(contexto);
        await using (var otro = new MarcacionDbContext(
                         new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(contexto.Database.GetConnectionString()).Options))
        {
            otro.VersionesTareo.Add(ArmarVersion(ana, beto, numero: 1));
            await Should.ThrowAsync<DbUpdateException>(() => otro.SaveChangesAsync());
        }

        // La versión siguiente sí cabe.
        await using (var otro = new MarcacionDbContext(
                         new DbContextOptionsBuilder<MarcacionDbContext>().UseSqlite(contexto.Database.GetConnectionString()).Options))
        {
            otro.VersionesTareo.Add(ArmarVersion(ana, beto, numero: 2));
            await otro.SaveChangesAsync();
        }

        // Un día repetido en la misma versión.
        (await RechazoAsync(contexto, $@"
            INSERT INTO version_tareo_dia (version_tareo_id, trabajador_id, fecha, estado, requiere_validacion,
              minutos_trabajados, minutos_ordinarios, minutos_extra25, minutos_extra35, minutos_nocturnos,
              minutos_extra25_nocturnos, minutos_extra35_nocturnos, minutos_tardanza, minutos_salida_anticipada,
              tipo_dia_no_laborable, es_descanso_programado, coincidencia_feriado_descanso, marcaciones_fuera_ventana)
            VALUES ({guardada.Id}, {ana}, '2026-07-06', 'Falta', 0, 0,0,0,0,0,0,0,0,0, 'Ninguno', 0, 'Ninguna', 0)")).ShouldContain("UNIQUE");

        // Un día de un trabajador que no está en el padrón de ESA versión (existe, pero no consta en ella).
        await EjecutarAsync(contexto, "INSERT INTO trabajador (tipo_documento_id, numero_documento, apellido_paterno, apellido_materno, nombres, sexo, tiene_hijos, empresa_id, tipo_planilla, planta_id, fecha_ingreso, puesto_id, creado_en, activo) " +
            "VALUES (1,'30000099','X','Y','Z','Masculino',0,2,'Obrero',3,'2020-01-01',1,'2026-08-01',1)");
        var ajeno = await EscalarAsync<long>(contexto, "SELECT id FROM trabajador WHERE numero_documento='30000099'");
        (await RechazoAsync(contexto, $@"
            INSERT INTO version_tareo_dia (version_tareo_id, trabajador_id, fecha, estado, requiere_validacion,
              minutos_trabajados, minutos_ordinarios, minutos_extra25, minutos_extra35, minutos_nocturnos,
              minutos_extra25_nocturnos, minutos_extra35_nocturnos, minutos_tardanza, minutos_salida_anticipada,
              tipo_dia_no_laborable, es_descanso_programado, coincidencia_feriado_descanso, marcaciones_fuera_ventana)
            VALUES ({guardada.Id}, {ajeno}, '2026-07-07', 'Falta', 0, 0,0,0,0,0,0,0,0,0, 'Ninguno', 0, 'Ninguna', 0)")).ShouldContain("FOREIGN KEY");

        // Una versión de una planta inexistente.
        (await RechazoAsync(contexto, @"
            INSERT INTO version_tareo (planta_id, periodo_id, numero, planta_nombre, periodo_codigo, periodo_nombre,
              fecha_inicio, fecha_fin, razon_social, nombre_mes, validada_en, validada_por, motivo,
              pendientes_autorizados, version_motor, huella_contenido, huella_snapshot)
            VALUES (9999, 1, 1, 'x','x','x','2026-07-01','2026-07-31','x','JULIO','2026-08-03','u','m',0,'v','h','h')")).ShouldContain("FOREIGN KEY");

        // Y borrar el padrón de planta, periodo, trabajador o turno referenciado queda en Restrict.
        (await RechazoAsync(contexto, "DELETE FROM planta WHERE id = 3")).ShouldContain("FOREIGN KEY");
        await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, "DELETE FROM periodo WHERE id = 1"));
        await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, $"DELETE FROM trabajador WHERE id = {ana}"));
        await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, "DELETE FROM turno WHERE id = 1"));
        _ = beto;
    }

    // ═════════════════ inmutabilidad ═════════════════

    [Fact]
    public async Task Los_triggers_rechazan_UPDATE_y_DELETE_en_las_cinco_tablas_y_nada_cambia()
    {
        await using var contexto = await MigradoAsync();
        var guardada = await GuardarVersionAsync(contexto);
        await EjecutarAsync(contexto,
            $"INSERT INTO entrega_version_tareo (version_tareo_id, entregada_en, entregada_por) VALUES ({guardada.Id}, '2026-08-04', 'planillas')");

        var sentencias = new (string Tabla, string Update, string Delete)[]
        {
            ("version_tareo", "UPDATE version_tareo SET motivo = 'otro'", "DELETE FROM version_tareo"),
            ("version_tareo_trabajador", "UPDATE version_tareo_trabajador SET documento = '0'", "DELETE FROM version_tareo_trabajador"),
            ("version_tareo_dia", "UPDATE version_tareo_dia SET minutos_trabajados = 1", "DELETE FROM version_tareo_dia"),
            ("version_tareo_anexo", "UPDATE version_tareo_anexo SET dias_en_el_mes = 1", "DELETE FROM version_tareo_anexo"),
            ("entrega_version_tareo", "UPDATE entrega_version_tareo SET entregada_por = 'x'", "DELETE FROM entrega_version_tareo")
        };

        foreach (var (tabla, update, delete) in sentencias)
        {
            (await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, update)))
                .Message.ShouldContain("no se modifica", customMessage: tabla);
            (await Should.ThrowAsync<SqliteException>(() => EjecutarAsync(contexto, delete)))
                .Message.ShouldContain("no se elimina", customMessage: tabla);
        }

        // También las operaciones masivas de EF, que se saltan el rastreador.
        (await Should.ThrowAsync<SqliteException>(() => contexto.VersionesTareoDias
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.MinutosTrabajados, 1))))
            .Message.ShouldContain("no se modifica");
        (await Should.ThrowAsync<SqliteException>(() => contexto.VersionesTareoAnexos.ExecuteDeleteAsync()))
            .Message.ShouldContain("no se elimina");

        // Nada cambió: la versión recargada sigue pasando la verificación de integridad.
        var recargada = await CargarVersionAsync(contexto, guardada.Id);
        recargada.IntegridadVerificada().ShouldBeTrue();
        recargada.Dias.Count.ShouldBe(2);
    }

    [Fact]
    public async Task El_contexto_rechaza_modificar_o_eliminar_una_version_antes_de_llegar_a_la_base()
    {
        // Misma defensa en el esquema migrado y en el de EnsureCreated: no depende de los triggers.
        foreach (var contexto in new[] { await MigradoAsync(), await CreadoConEnsureCreatedAsync() })
        {
            await using (contexto)
            {
                var guardada = await GuardarVersionAsync(contexto);

                var dia = await contexto.VersionesTareoDias.FirstAsync();
                contexto.Entry(dia).Property(d => d.MinutosTrabajados).CurrentValue = 999;
                (await Should.ThrowAsync<InvalidOperationException>(() => contexto.SaveChangesAsync()))
                    .Message.ShouldContain("no se modifica ni se elimina");
                contexto.ChangeTracker.Clear();

                var version = await contexto.VersionesTareo.FirstAsync(v => v.Id == guardada.Id);
                contexto.VersionesTareo.Remove(version);
                Should.Throw<InvalidOperationException>(() => contexto.SaveChanges())
                    .Message.ShouldContain("no se modifica ni se elimina");
                contexto.ChangeTracker.Clear();

                (await CargarVersionAsync(contexto, guardada.Id)).IntegridadVerificada().ShouldBeTrue();
            }
        }
    }

    [Fact]
    public async Task Una_version_sellada_no_se_vuelve_a_sellar_y_los_pendientes_exigen_motivo()
    {
        var version = ArmarVersion(1, 2);

        Should.Throw<ControlMarcacion.Domain.Comun.ReglaNegocioException>(() => version.Sellar())
            .Message.ShouldContain("ya está sellada");

        var conPendientes = new VersionTareo
        {
            PlantaId = 3, PeriodoId = 1, Numero = 2, PlantaNombre = "p", PeriodoCodigo = "c", PeriodoNombre = "n",
            FechaInicio = new DateOnly(2026, 7, 1), FechaFin = new DateOnly(2026, 7, 31), RazonSocial = "r",
            NombreMes = "JULIO", ValidadaEn = DateTime.Now, ValidadaPor = "u", Motivo = "m",
            VersionMotor = "v", PendientesAutorizados = 3
        };
        Should.Throw<ControlMarcacion.Domain.Comun.ReglaNegocioException>(() => conPendientes.Sellar())
            .Message.ShouldContain("motivo de la autorización");
    }

    // ═════════════════ esquema migrado frente a EnsureCreated ═════════════════

    [Fact]
    public async Task EnsureCreated_crea_el_mismo_esquema_pero_sin_triggers_y_la_huella_delata_la_alteracion()
    {
        await using var migrado = await MigradoAsync();
        await using var creado = await CreadoConEnsureCreatedAsync();

        // Mismas columnas e índices en las cinco tablas: el modelo es el mismo.
        foreach (var tabla in TablasNuevas)
        {
            // Por nombre y no por posición: una columna agregada por una migración posterior (F6-R3.4) queda al final de la
            // tabla migrada y en su lugar del modelo en la creada; el orden físico no es semántica.
            (await ColumnaAsync(creado, $"SELECT name || ':' || type || ':' || \"notnull\" || ':' || pk FROM pragma_table_info('{tabla}') ORDER BY name"))
                .ShouldBe(await ColumnaAsync(migrado, $"SELECT name || ':' || type || ':' || \"notnull\" || ':' || pk FROM pragma_table_info('{tabla}') ORDER BY name"), tabla);
            (await ColumnaAsync(creado, $"SELECT name || ':' || \"unique\" FROM pragma_index_list('{tabla}') WHERE origin = 'c' ORDER BY name"))
                .ShouldBe(await ColumnaAsync(migrado, $"SELECT name || ':' || \"unique\" FROM pragma_index_list('{tabla}') WHERE origin = 'c' ORDER BY name"), tabla);
        }

        // DIFERENCIA DOCUMENTADA: EnsureCreated no ejecuta migraciones y por eso no crea los triggers.
        (await ColumnaAsync(creado, "SELECT name FROM sqlite_master WHERE type='trigger'")).ShouldBeEmpty();
        (await ColumnaAsync(migrado, "SELECT name FROM sqlite_master WHERE type='trigger' AND (tbl_name LIKE 'version_tareo%' OR tbl_name = 'entrega_version_tareo')")).Count.ShouldBe(10);

        // Sin triggers, un UPDATE directo SÍ pasa en ese esquema (solo lo detiene la guarda del contexto)...
        var guardada = await GuardarVersionAsync(creado);
        (await EjecutarAsync(creado, "UPDATE version_tareo_dia SET minutos_trabajados = 1")).ShouldBeGreaterThan(0);

        // ...pero la alteración no pasa inadvertida: las huellas guardadas ya no coinciden.
        (await CargarVersionAsync(creado, guardada.Id)).IntegridadVerificada().ShouldBeFalse();
    }


    // ═════════════════ F5-B3.1: migración del contexto de turnos vecinos ═════════════════

    [Fact]
    public async Task La_migracion_de_turnos_vecinos_conserva_los_tareos_existentes_y_no_inventa_el_contexto()
    {
        var contexto = NuevoContexto();
        await using var _ = contexto;
        var migrador = contexto.GetService<IMigrator>();
        await migrador.MigrateAsync("20261118195331_VersionesFinalesDeTareo");

        (await ColumnaAsync(contexto, "SELECT name FROM pragma_table_info('tareo_diario') WHERE name LIKE '%vecinos%' OR name LIKE 'turno_dia_%'"))
            .ShouldBeEmpty("antes de la migración las columnas no existen");

        var (ana, _) = await CrearTrabajadoresAsync(contexto);

        // Tareos calculados con el esquema anterior (solo las columnas de entonces).
        foreach (var dia in new[] { 5, 6, 7 })
        {
            await EjecutarAsync(contexto, $@"
                INSERT INTO tareo_diario (periodo_id, trabajador_id, fecha, turno_id, minutos_trabajados, minutos_ordinarios,
                  minutos_extra25, minutos_extra35, minutos_nocturnos, minutos_extra25_nocturnos, minutos_extra35_nocturnos,
                  minutos_tardanza, minutos_salida_anticipada, tipo_dia_no_laborable, es_descanso_programado,
                  coincidencia_feriado_descanso, estado, requiere_validacion, marcaciones_fuera_ventana, calculado_en,
                  creado_en, activo)
                VALUES (1, {ana}, '2026-07-0{dia}', 1, 576, 576, 0,0,0,0,0, 0, 0, 'Ninguno', 0, 'Ninguna', 'Puntual', 0, 0,
                  '2026-08-02 09:00:00', '2026-08-02 09:00:00', 1)");
        }

        var antes = await ColumnaAsync(contexto,
            "SELECT id || '|' || fecha || '|' || turno_id || '|' || minutos_trabajados || '|' || estado || '|' || calculado_en FROM tareo_diario ORDER BY id");
        antes.Count.ShouldBe(3);

        await migrador.MigrateAsync();

        (await ColumnaAsync(contexto,
            "SELECT id || '|' || fecha || '|' || turno_id || '|' || minutos_trabajados || '|' || estado || '|' || calculado_en FROM tareo_diario ORDER BY id"))
            .ShouldBe(antes, "los tareos existentes quedan idénticos");

        // Las tres columnas existen; las filas viejas quedan «sin capturar», y sin turnos inventados.
        (await ColumnaAsync(contexto,
            "SELECT name || ':' || \"notnull\" FROM pragma_table_info('tareo_diario') WHERE name IN ('contexto_vecinos_capturado','turno_dia_anterior_id','turno_dia_siguiente_id') ORDER BY name"))
            .ShouldBe(["contexto_vecinos_capturado:1", "turno_dia_anterior_id:0", "turno_dia_siguiente_id:0"]);
        (await EscalarAsync<long>(contexto, "SELECT COUNT(*) FROM tareo_diario WHERE contexto_vecinos_capturado = 0 AND turno_dia_anterior_id IS NULL AND turno_dia_siguiente_id IS NULL"))
            .ShouldBe(3L);
        (await EscalarAsync<long>(contexto, "SELECT COUNT(*) FROM tareo_diario WHERE contexto_vecinos_capturado <> 0")).ShouldBe(0L);

        // Volver a migrar no cambia nada; y revertir solo quita las columnas, sin tocar los tareos.
        await migrador.MigrateAsync();
        await migrador.MigrateAsync("20261118195331_VersionesFinalesDeTareo");
        (await ColumnaAsync(contexto, "SELECT name FROM pragma_table_info('tareo_diario') WHERE name LIKE '%vecinos%'")).ShouldBeEmpty();
        (await EscalarAsync<long>(contexto, "SELECT COUNT(*) FROM tareo_diario")).ShouldBe(3L);
    }

    // ═════════════════ datos y tipos ═════════════════

    [Fact]
    public async Task Una_version_guardada_se_lee_idéntica_y_con_las_huellas_verificadas()
    {
        await using var contexto = await MigradoAsync();
        var original = await GuardarVersionAsync(contexto);

        var leida = await CargarVersionAsync(contexto, original.Id);

        leida.IntegridadVerificada().ShouldBeTrue();
        leida.HuellaContenido.ShouldBe(original.HuellaContenido);
        leida.HuellaSnapshot.ShouldBe(original.HuellaSnapshot);
        leida.Contenido().Huella.Valor.ShouldBe(original.Contenido().Huella.Valor);
        leida.ValidadaEn.ShouldBe(original.ValidadaEn, "los instantes conservan los 7 decimales");
        leida.Dias.OrderBy(d => d.TrabajadorId).First().EntradaReal
            .ShouldBe(new DateTime(2026, 7, 6, 6, 58, 12).AddTicks(1234567));
        leida.Trabajadores.Single(t => t.Orden == 2).FechaCese.ShouldBe(new DateOnly(2026, 7, 20));
        leida.Anexos.Single().Contingencia.ShouldBe("ENFERMEDAD COMUN");

        // El trabajador sin marcaciones consta.
        leida.Dias.ShouldContain(d => d.Estado == EstadoTareo.Falta && d.EntradaReal == null);
        leida.Contenido().TrabajadoresSinDias.ShouldBeEmpty();

        // Los enumerados viajan como texto legible en la base.
        (await EscalarAsync<string>(contexto, "SELECT estado FROM version_tareo_dia WHERE estado = 'Falta'")).ShouldBe("Falta");
        (await EscalarAsync<string>(contexto, "SELECT tipo FROM version_tareo_anexo")).ShouldBe("DescansoMedico");
    }

    [Fact]
    public async Task Las_tablas_solo_tienen_las_dos_columnas_monetarias_autorizadas_y_no_diagnosticos()
    {
        await using var contexto = await MigradoAsync();

        foreach (var tabla in TablasNuevas)
        {
            var columnas = await ColumnaAsync(contexto,
                $"SELECT name || ':' || upper(type) FROM pragma_table_info('{tabla}') ORDER BY cid");

            var monetariasAutorizadas = tabla switch
            {
                "version_tareo" => new[] { "monto_movilidad_total:TEXT" },
                "version_tareo_trabajador" => new[] { "monto_movilidad:TEXT" },
                _ => []
            };

            // Solo TEXT e INTEGER: ni REAL ni NUMERIC/DECIMAL, que es como SQLite guardaría dinero.
            columnas.ShouldAllBe(c => c.EndsWith(":TEXT", StringComparison.Ordinal) || c.EndsWith(":INTEGER", StringComparison.Ordinal), tabla);

            foreach (var prohibido in new[] { "monto", "sueldo", "importe", "pago", "remuner", "salario", "diagnostico", "tasa", "soles" })
            {
                columnas.Except(monetariasAutorizadas)
                    .ShouldNotContain(c => c.Contains(prohibido, StringComparison.OrdinalIgnoreCase), $"{tabla}: {prohibido}");
            }


            columnas.Where(c => c.Contains("monto", StringComparison.OrdinalIgnoreCase))
                .ShouldBe(monetariasAutorizadas, tabla);
        }
    }
}
#pragma warning restore CA1001
