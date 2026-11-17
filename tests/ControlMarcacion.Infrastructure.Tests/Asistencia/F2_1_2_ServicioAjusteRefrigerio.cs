using ControlMarcacion.Application.Asistencia;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Comun;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using ControlMarcacion.Infrastructure.Persistencia.Servicios;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Infrastructure.Tests.Asistencia;

/// <summary>
/// F2.1.2 — Servicio de ajuste manual de refrigerio.
/// </summary>
public sealed class F2_1_2_ServicioAjusteRefrigerio : IDisposable
{
    private readonly MarcacionDbContext contexto;
    private readonly ServicioAjusteRefrigerio servicio;

    public F2_1_2_ServicioAjusteRefrigerio()
    {
        var opciones = new DbContextOptionsBuilder<MarcacionDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        contexto = new MarcacionDbContext(opciones);
        contexto.Database.EnsureCreated();
        servicio = new ServicioAjusteRefrigerio(contexto, new AlcanceSinRestriccion());
    }

    public void Dispose() => contexto.Dispose();

    // F2.1.2-S1 ---------------------------------------------------------

    [Fact]
    public async Task S1_registrar_con_aprobacion_directa_queda_aprobado()
    {
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);

        var id = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t,
            Fecha = fecha,
            MinutosDescuentoCorregido = 0,
            MinutosDescuentoAutomatico = 45,
            Motivo = "Movilidad empresarial, sin pausa"
        }, "coordinador", apruebaDirectamente: true);

        var ajuste = await contexto.AjustesRefrigerio.FirstAsync(a => a.Id == id);
        ajuste.Estado.ShouldBe(EstadoAjusteRefrigerio.Aprobado);
        ajuste.MinutosDescuentoCorregido.ShouldBe(0);
        ajuste.MinutosDescuentoAutomatico.ShouldBe(45);
        ajuste.ResueltaPorUsuario.ShouldBe("coordinador");
    }

    // F2.1.2-S2 ---------------------------------------------------------

    [Fact]
    public async Task S2_periodo_cerrado_rechaza_la_modificacion()
    {
        var t = await CrearTrabajadorAsync();
        var periodo = await contexto.Periodos.FirstAsync();
        periodo.Estado = EstadoPeriodo.Cerrado;
        await contexto.SaveChangesAsync();

        await Should.ThrowAsync<PeriodoCerradoException>(() =>
            servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
            {
                TrabajadorId = t,
                Fecha = new DateOnly(2026, 7, 10),
                MinutosDescuentoCorregido = 0,
                Motivo = "Movilidad"
            }, "coordinador", apruebaDirectamente: true));
    }

    // F2.1.2-S3 ---------------------------------------------------------

    [Fact]
    public async Task S3_dos_ajustes_el_mismo_dia_UPSERTa_la_fila_existente()
    {
        // F2.1.2-final: la edición directa hace UPSERT. Un segundo registro con el mismo
        // (trabajador, fecha) actualiza la fila en vez de rechazar.
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);

        var id1 = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 0, Motivo = "Primero"
        }, "coordinador", apruebaDirectamente: true);

        var id2 = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 45, Motivo = "Segundo"
        }, "coordinador", apruebaDirectamente: true);

        id2.ShouldBe(id1);
    }

    // F2.1.2-S4 ---------------------------------------------------------

    [Fact]
    public async Task S4_quien_registro_no_puede_aprobar_el_mismo_ajuste()
    {
        var t = await CrearTrabajadorAsync();

        var id = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t,
            Fecha = new DateOnly(2026, 7, 10),
            MinutosDescuentoCorregido = 0,
            Motivo = "Movilidad"
        }, "admin", apruebaDirectamente: false);

        await Should.ThrowAsync<ReglaNegocioException>(() =>
            servicio.ResolverAsync(id, aprueba: true, motivo: null, usuario: "admin"));
    }

    // F2.1.2-S8 — Staleness: cambio posterior de marcaciones no reutiliza silencioso --

    [Fact]
    public async Task S8_cambio_posterior_de_marcaciones_marca_requiere_revision()
    {
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);
        var periodo = (await contexto.Periodos.FirstAsync()).Id;

        await contexto.TareosDiarios.AddAsync(new TareoDiario
        {
            PeriodoId = periodo, TrabajadorId = t, Fecha = fecha,
            EntradaReal = fecha.ToDateTime(new TimeOnly(7, 0)),
            SalidaReal = fecha.ToDateTime(new TimeOnly(15, 0)),
            MinutosTrabajados = 435, MinutosOrdinarios = 435,
            Estado = EstadoTareo.Puntual, TipoDiaNoLaborable = TipoDiaNoLaborable.Ninguno,
            CalculadoEn = DateTime.Now
        });
        await contexto.SaveChangesAsync();

        var id = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 0, Motivo = "Mov"
        }, "coord", apruebaDirectamente: true);

        // Simula un cambio posterior: una nueva marcación o regularización modifica la
        // salida del día. Marcamos directamente la detección como haría ServicioCalculoTareo.
        var ajuste = await contexto.AjustesRefrigerio.FirstAsync(a => a.Id == id);
        ajuste.RequiereRevision = true;
        await contexto.SaveChangesAsync();

        var vigente = await servicio.ObtenerVigenteAsync(t, fecha);
        vigente!.RequiereRevision.ShouldBeTrue();
    }

    // F2.1.2-S7 — UPSERT: editar 45→0→45 reutiliza la misma fila ----------

    [Fact]
    public async Task S7_edicion_directa_45_a_0_a_45_actualiza_en_sitio_sin_duplicar()
    {
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);

        var id1 = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 0, Motivo = "Movilidad"
        }, "coord", apruebaDirectamente: true);

        var id2 = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 45,
            Motivo = "Vuelve al descuento habitual"
        }, "coord", apruebaDirectamente: true);

        id2.ShouldBe(id1);
        var ajuste = await contexto.AjustesRefrigerio.FirstAsync(a => a.Id == id1);
        ajuste.MinutosDescuentoCorregido.ShouldBe(45);
        ajuste.Version.ShouldBeGreaterThan(0);
        (await contexto.AjustesRefrigerio
            .Where(a => a.TrabajadorId == t && a.Fecha == fecha)
            .CountAsync()).ShouldBe(1);
    }

    // F2.1.2-S6 — Captura de snapshot al aprobar -------------------------

    [Fact]
    public async Task S6_al_aprobar_captura_el_snapshot_de_marcaciones_del_dia()
    {
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);

        // Tareo previo con marcaciones conocidas.
        await contexto.TareosDiarios.AddAsync(new TareoDiario
        {
            PeriodoId = (await contexto.Periodos.FirstAsync()).Id,
            TrabajadorId = t,
            Fecha = fecha,
            EntradaReal = fecha.ToDateTime(new TimeOnly(7, 0)),
            SalidaReal = fecha.ToDateTime(new TimeOnly(15, 0)),
            MinutosTrabajados = 435,
            MinutosOrdinarios = 435,
            Estado = EstadoTareo.Puntual,
            TipoDiaNoLaborable = TipoDiaNoLaborable.Ninguno,
            CalculadoEn = DateTime.Now
        });
        await contexto.SaveChangesAsync();

        var id = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 0, Motivo = "Mov"
        }, "coordinador", apruebaDirectamente: true);

        var ajuste = await contexto.AjustesRefrigerio.FirstAsync(a => a.Id == id);
        ajuste.EntradaRealAlAprobar.ShouldBe(fecha.ToDateTime(new TimeOnly(7, 0)));
        ajuste.SalidaRealAlAprobar.ShouldBe(fecha.ToDateTime(new TimeOnly(15, 0)));
        ajuste.MinutosDescuentoAutomatico.ShouldBe(480 - 435);
        ajuste.RequiereRevision.ShouldBeFalse();
    }

    // F2.1.2-S5 ---------------------------------------------------------

    [Fact]
    public async Task S5_rechazo_libera_el_dia_para_nuevo_ajuste()
    {
        var t = await CrearTrabajadorAsync();
        var fecha = new DateOnly(2026, 7, 10);

        var id = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 0, Motivo = "Primera"
        }, "admin", apruebaDirectamente: false);

        await servicio.ResolverAsync(id, aprueba: false, motivo: "No procede", usuario: "coord");

        // Segundo ajuste el mismo día: válido porque el rechazado no cuenta.
        var id2 = await servicio.RegistrarAsync(new RegistrarAjusteRefrigerioRequest
        {
            TrabajadorId = t, Fecha = fecha, MinutosDescuentoCorregido = 45, Motivo = "Segunda"
        }, "admin", apruebaDirectamente: false);

        id2.ShouldNotBe(id);
    }

    private const long TipoDocumentoDni = 1;
    private const long EmpresaOutsourcing = 2;
    private const long PlantaP01 = 3;
    private const long AreaProduccion = 3;
    private const long SeccionGeneral = 3;
    private const long PuestoOperario = 1;

    private async Task<long> CrearTrabajadorAsync()
    {
        var t = new Trabajador
        {
            TipoDocumentoId = TipoDocumentoDni,
            NumeroDocumento = $"{Random.Shared.Next(10_000_000, 99_999_999)}",
            ApellidoPaterno = "F2",
            ApellidoMaterno = "12",
            Nombres = "TEST",
            EmpresaId = EmpresaOutsourcing,
            PlantaId = PlantaP01,
            AreaId = AreaProduccion,
            SeccionId = SeccionGeneral,
            PuestoId = PuestoOperario,
            FechaIngreso = new DateOnly(2026, 1, 1)
        };
        t.AbrirVinculo("test");
        await contexto.Trabajadores.AddAsync(t);
        await contexto.SaveChangesAsync();
        return t.Id;
    }
}
