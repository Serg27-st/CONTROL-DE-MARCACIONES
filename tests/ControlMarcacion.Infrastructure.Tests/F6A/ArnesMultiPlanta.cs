using System.Globalization;
using System.Text;
using ControlMarcacion.Application.Catalogos;
using ControlMarcacion.Application.Catalogos.Dto;
using ControlMarcacion.Application.Comun;
using ControlMarcacion.Application.Marcaciones;
using ControlMarcacion.Application.Personal;
using ControlMarcacion.Application.Personal.Dto;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Marcaciones;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Alcance de plantas que se fija por operación: lo que en producción decide
/// <c>ProveedorAlcancePlantasHttp</c> a partir del rol y de <c>UsuarioPlanta</c>.
/// <c>null</c> es el COORDINADOR sin asignaciones (ve todo); una lista es un ADMINISTRADOR; una lista vacía
/// es el ADMINISTRADOR sin plantas (fail-closed).
/// </summary>
internal sealed class AlcanceConfigurable : IProveedorAlcancePlantas
{
    public IReadOnlyCollection<long>? Plantas { get; set; }

    public Task<IReadOnlyCollection<long>?> PlantasVisiblesAsync(CancellationToken cancelacion = default) =>
        Task.FromResult(Plantas);
}

/// <summary>
/// F6-A: arnés de validación integral multi-planta.
/// </summary>
/// <remarks>
/// <para>
/// Una base SQLite <b>temporal y migrada</b> (<c>Database.MigrateAsync</c>, no <c>EnsureCreated</c>), con el
/// contenedor de dependencias <b>real</b> de producción (<c>AgregarInfraestructura</c>): los servicios que se
/// ejercitan son los que usa la aplicación, no dobles ni construcciones a mano. Cada operación abre su propio
/// <i>scope</i>, como una petición HTTP, para que ningún <c>ChangeTracker</c> compartido tape un defecto de
/// persistencia.
/// </para>
/// <para>
/// Lo único que se sustituye es el <see cref="IProveedorAlcancePlantas"/>, para poder actuar como coordinador o como
/// administrador de una o varias plantas. Nunca toca la base canónica ni <c>ProgramData</c>.
/// </para>
/// <para>
/// Ningún identificador de planta, equipo, turno o trabajador está escrito en el arnés: todo se obtiene del
/// catálogo por código, o se crea mediante los servicios reales.
/// </para>
/// </remarks>
internal sealed class ArnesMultiPlanta : IAsyncDisposable
{
    public const string Usuario = "coordinador-f6a";

    /// <summary>Ingreso anterior a todo periodo de las pruebas.</summary>
    public static readonly DateOnly Ingreso = new(2026, 1, 1);

    private readonly string _ruta = Path.Combine(
        Path.GetTempPath(), $"control-marcacion-f6a-{Guid.NewGuid():N}.db");

    private readonly ServiceProvider _proveedor;
    private int _documento = 70_000_000;
    private int _archivo;

    static ArnesMultiPlanta() =>
        // Program.cs lo registra al arrancar; el lector del TXT decodifica con la página 1252.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private ArnesMultiPlanta(int? esperaSegundos)
    {
        var servicios = new ServiceCollection();
        servicios.AddLogging();
        servicios.AgregarInfraestructura(
            esperaSegundos is { } espera ? $"Data Source={_ruta};Default Timeout={espera}" : $"Data Source={_ruta}");

        // La antigüedad máxima protege de un reloj mal puesto; las pruebas usan fechas literales.
        servicios.Configure<OpcionesMarcador>(o => o.DiasAntiguedadMaxima = 100_000);

        // Gana el último registro: sustituye el respaldo «sin restricción» de la infraestructura. Es por ámbito, como
        // el proveedor de producción (Scoped por petición): dos operaciones simultáneas no comparten alcance.
        servicios.AddScoped<AlcanceConfigurable>();
        servicios.AddScoped<IProveedorAlcancePlantas>(sp => sp.GetRequiredService<AlcanceConfigurable>());
        _proveedor = servicios.BuildServiceProvider(validateScopes: true);
    }

    /// <summary>Ruta del archivo SQLite temporal (para pruebas de integridad a nivel de archivo).</summary>
    public string Ruta => _ruta;

    public static async Task<ArnesMultiPlanta> CrearAsync(int? esperaSegundos = null)
    {
        var arnes = new ArnesMultiPlanta(esperaSegundos);

        await using var ambito = arnes._proveedor.CreateAsyncScope();
        var contexto = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        await contexto.Database.MigrateAsync();

        return arnes;
    }

    public async ValueTask DisposeAsync()
    {
        await _proveedor.DisposeAsync();
        SqliteConnection.ClearAllPools();

        foreach (var ruta in new[] { _ruta, $"{_ruta}-wal", $"{_ruta}-shm" })
        {
            if (File.Exists(ruta))
            {
                File.Delete(ruta);
            }
        }
    }

    // ───────────────────────── ámbitos de operación ─────────────────────────

    /// <summary>Ejecuta una operación como un usuario con este alcance de plantas (<c>null</c>: sin restricción).</summary>
    public async Task<T> ComoAsync<T>(IReadOnlyCollection<long>? plantas, Func<IServiceProvider, Task<T>> operacion)
    {
        await using var ambito = _proveedor.CreateAsyncScope();
        ambito.ServiceProvider.GetRequiredService<AlcanceConfigurable>().Plantas = plantas;

        return await operacion(ambito.ServiceProvider);
    }

    public Task ComoAsync(IReadOnlyCollection<long>? plantas, Func<IServiceProvider, Task> operacion) =>
        ComoAsync<bool>(plantas, async sp =>
        {
            await operacion(sp);
            return true;
        });

    public Task<T> ComoCoordinadorAsync<T>(Func<IServiceProvider, Task<T>> operacion) => ComoAsync(null, operacion);

    public Task ComoCoordinadorAsync(Func<IServiceProvider, Task> operacion) => ComoAsync(null, operacion);

    /// <summary>Lectura directa de la base, sin restricción y sin seguimiento: es el «ojo del auditor».</summary>
    public Task<T> LeerAsync<T>(Func<MarcacionDbContext, Task<T>> consulta) =>
        ComoCoordinadorAsync(sp => consulta(sp.GetRequiredService<MarcacionDbContext>()));

    /// <summary>Ejecuta SQL de solo lectura y devuelve el primer valor (conteos, sumas, huellas).</summary>
    public async Task<long> EscalarAsync(string sql)
    {
        await using var conexion = new SqliteConnection($"Data Source={_ruta};Mode=ReadOnly");
        await conexion.OpenAsync();
        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;

        return Convert.ToInt64(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Escritura directa sobre la base temporal, saltándose la aplicación: solo para simular una alteración externa de
    /// lo guardado (manipulación manual del archivo) y comprobar que el sistema la detecta.
    /// </summary>
    public async Task<int> EjecutarAsync(string sql)
    {
        await using var conexion = new SqliteConnection($"Data Source={_ruta}");
        await conexion.OpenAsync();
        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;

        return await comando.ExecuteNonQueryAsync();
    }

    /// <summary>Filas de una consulta de solo lectura como listas de texto (p. ej. <c>PRAGMA table_info</c>).</summary>
    public async Task<List<string[]>> FilasAsync(string sql)
    {
        await using var conexion = new SqliteConnection($"Data Source={_ruta};Mode=ReadOnly");
        await conexion.OpenAsync();
        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;
        await using var lector = await comando.ExecuteReaderAsync();
        var filas = new List<string[]>();

        while (await lector.ReadAsync())
        {
            var fila = new string[lector.FieldCount];
            for (var i = 0; i < fila.Length; i++)
            {
                fila[i] = Convert.ToString(lector.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
            }

            filas.Add(fila);
        }

        return filas;
    }

    /// <summary>Como <see cref="EscalarAsync"/>, para un valor de texto (p. ej. <c>PRAGMA journal_mode</c>).</summary>
    public async Task<string> TextoAsync(string sql)
    {
        await using var conexion = new SqliteConnection($"Data Source={_ruta};Mode=ReadOnly");
        await conexion.OpenAsync();
        await using var comando = conexion.CreateCommand();
        comando.CommandText = sql;

        return Convert.ToString(await comando.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    // ───────────────────────── catálogos: búsqueda por código ─────────────────────────

    public Task<long> EmpresaDeAsync(long plantaId) =>
        LeerAsync(c => c.Plantas.Where(p => p.Id == plantaId).Select(p => p.EmpresaId).SingleAsync());

    public Task<long> PlantaPorCodigoAsync(string codigo) =>
        LeerAsync(c => c.Plantas.Where(p => p.Codigo == codigo).Select(p => p.Id).SingleAsync());

    public Task<long> EquipoPorCodigoAsync(string codigo) =>
        LeerAsync(c => c.EquiposMarcador.Where(e => e.Codigo == codigo).Select(e => e.Id).SingleAsync());

    public Task<long> TurnoPorCodigoAsync(string codigo) =>
        LeerAsync(c => c.Turnos.Where(t => t.Codigo == codigo).Select(t => t.Id).SingleAsync());

    // ───────────────────────── altas mediante los servicios reales ─────────────────────────

    public Task<long> CrearPlantaAsync(long empresaId, string codigo, string nombre) =>
        ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioCatalogos>().GuardarAsync(
            "plantas",
            new GuardarCatalogoRequest { Codigo = codigo, Nombre = nombre, PadreId = empresaId },
            Usuario));

    public Task<long> CrearEquipoAsync(long plantaId, string codigo, string nombre) =>
        ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioEquipos>().GuardarAsync(
            new GuardarEquipoRequest { Codigo = codigo, Nombre = nombre, PlantaId = plantaId },
            Usuario));

    public Task<long> CrearTurnoAsync(
        string codigo,
        string nombre,
        TimeOnly inicio,
        TimeOnly fin,
        int refrigerio,
        int tolerancia,
        int jornadaOrdinaria,
        IEnumerable<long>? plantas = null,
        int anticipacionEntrada = 15,
        int anticipacionSalida = 5,
        DiasSemana dias = DiasSemana.LunesASabado) =>
        ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioTurnos>().GuardarAsync(
            new GuardarTurnoRequest
            {
                Codigo = codigo, Nombre = nombre, HoraInicio = inicio, HoraFin = fin,
                MinutosRefrigerio = refrigerio, MinutosTolerancia = tolerancia,
                MinutosAnticipacionEntrada = anticipacionEntrada, MinutosAnticipacionSalida = anticipacionSalida,
                MinutosJornadaOrdinaria = jornadaOrdinaria,
                DiasAplicables = dias,
                PlantasHabilitadas = [.. plantas ?? []]
            },
            Usuario));

    public Task<long> CrearPeriodoAsync(string codigo, DateOnly inicio, DateOnly fin) =>
        ComoCoordinadorAsync(sp => sp.GetRequiredService<IServicioPeriodos>().GuardarAsync(
            new GuardarPeriodoRequest { Codigo = codigo, Nombre = codigo, FechaInicio = inicio, FechaFin = fin },
            Usuario));

    /// <summary>
    /// Alta de un trabajador por <c>ServicioTrabajadores.CrearAsync</c>, la misma puerta que usa la pantalla de Personal.
    /// </summary>
    public async Task<long> CrearTrabajadorAsync(
        long plantaId,
        long equipoId,
        string idMarcador,
        long? turnoId,
        string apellido,
        DateOnly? ingreso = null,
        long? cuadrillaId = null,
        IReadOnlyCollection<long>? comoPlantas = null)
    {
        var (empresaId, puestoId) = await LeerAsync(async c =>
        {
            var empresa = await c.Plantas.Where(p => p.Id == plantaId).Select(p => p.EmpresaId).SingleAsync();
            var puesto = await c.Puestos
                .Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == empresa))
                .OrderBy(p => p.Id).Select(p => p.Id).FirstAsync();

            return (empresa, puesto);
        });

        var documento = (++_documento).ToString(CultureInfo.InvariantCulture);
        var desde = ingreso ?? Ingreso;

        return await ComoAsync(comoPlantas, sp => sp.GetRequiredService<ServicioTrabajadores>().CrearAsync(
            new GuardarTrabajadorRequest
            {
                TipoDocumentoId = 1, NumeroDocumento = documento,
                ApellidoPaterno = apellido, ApellidoMaterno = $"F6A{documento[^4..]}", Nombres = "PRUEBA",
                Sexo = Sexo.Masculino, EmpresaId = empresaId, TipoPlanilla = TipoPlanilla.Obrero,
                PlantaId = plantaId, PuestoId = puestoId, FechaIngreso = desde,
                IdMarcador = idMarcador, EquipoId = equipoId, MarcadorVigenteDesde = desde,
                RegistrarMarcadorSiFalta = true,
                TurnoId = cuadrillaId is null ? turnoId : null, CuadrillaId = cuadrillaId,
                TurnoVigenteDesde = turnoId is null && cuadrillaId is null ? null : desde,
                MontoSueldoBasico = 1500m
            },
            Usuario));
    }

    // ───────────────────────── marcaciones: importación real ─────────────────────────

    /// <summary>
    /// Importa un archivo con el formato del ZKTeco por <c>IServicioImportacion.ImportarAsync</c> (hash, deduplicación,
    /// verificación de origen y cobertura incluidos).
    /// </summary>
    public async Task<ControlMarcacion.Application.Marcaciones.Dto.ResultadoImportacion> ImportarAsync(
        long plantaId,
        long equipoId,
        IEnumerable<(string IdMarcador, DateTime Momento)> marcas,
        IReadOnlyCollection<long>? comoPlantas = null,
        string? nombreArchivo = null)
    {
        var texto = new StringBuilder();
        foreach (var (id, momento) in marcas.OrderBy(m => m.Momento))
        {
            texto.Append(CultureInfo.InvariantCulture, $"{id,6}\t{momento:yyyy-MM-dd HH:mm:ss}\t1\t0\t0\t0\r\n");
        }

        // El contenido es ASCII puro (dígitos, guiones, dos puntos y tabuladores): la misma codificación que el lector.
        var contenido = Encoding.ASCII.GetBytes(texto.ToString());
        var nombre = nombreArchivo ?? $"f6a_{++_archivo}.txt";

        return await ComoAsync(comoPlantas, async sp =>
        {
            await using var flujo = new MemoryStream(contenido);

            return await sp.GetRequiredService<IServicioImportacion>()
                .ImportarAsync(flujo, nombre, plantaId, equipoId, Usuario);
        });
    }

    /// <summary>Los bytes exactos que <see cref="ImportarAsync"/> envía para estas marcas (para repetir el mismo archivo).</summary>
    public static byte[] ContenidoDe(IEnumerable<(string IdMarcador, DateTime Momento)> marcas)
    {
        var texto = new StringBuilder();
        foreach (var (id, momento) in marcas.OrderBy(m => m.Momento))
        {
            texto.Append(CultureInfo.InvariantCulture, $"{id,6}\t{momento:yyyy-MM-dd HH:mm:ss}\t1\t0\t0\t0\r\n");
        }

        return Encoding.ASCII.GetBytes(texto.ToString());
    }

    // ───────────────────────── utilidades de fecha ─────────────────────────

    public static DateTime H(int mes, int dia, int hora, int minuto, int anio = 2026) =>
        new(anio, mes, dia, hora, minuto, 0);

    public static DateOnly D(int mes, int dia, int anio = 2026) => new(anio, mes, dia);
}
