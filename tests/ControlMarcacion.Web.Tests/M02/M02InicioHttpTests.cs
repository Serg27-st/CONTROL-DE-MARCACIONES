using System.Globalization;
using System.Net;
using System.Text;
using ControlMarcacion.Domain.Asistencia;
using ControlMarcacion.Domain.Catalogos;
using ControlMarcacion.Domain.Personal;
using ControlMarcacion.Infrastructure.Persistencia;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace ControlMarcacion.Web.Tests.M02;

public sealed partial class M02PendientesHttpTests
{
    [Fact]
    public async Task M02_01_planta_equipo_incorrecto_rechazado_y_corregido_por_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var caso = await PrepararInicioAsync(app, "M02-01", "49000101", "9201");
        await IngresarAsync(cliente);

        // El formulario de carga exige antiforgery incluso con sesión autenticada.
        var sinToken = await CargarParesAsync(cliente, caso.Planta, caso.Equipo, [caso.Pin], token: false);
        sinToken.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await VerificarSinCargaAsync(app);

        var incorrecta = await CargarParesAsync(cliente, caso.PlantaIncorrecta, caso.Equipo, [caso.Pin]);
        incorrecta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var paginaError = await cliente.GetAsync(incorrecta.Headers.Location);
        paginaError.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await paginaError.Content.ReadAsStringAsync()).ShouldContain("no pertenece a la unidad indicada");
        await VerificarSinCargaAsync(app);

        var correcta = await CargarParesAsync(cliente, caso.Planta, caso.Equipo, [caso.Pin]);
        correcta.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        correcta.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
        await ProgramarAsync(cliente, caso.Planta, caso.Turno);
        await RecalcularAsync(cliente, caso.Periodo);
        await app.VerificarAsync(new Estado(caso.Trabajador, caso.Planta, caso.PlantaIncorrecta,
            caso.Equipo, caso.Turno, caso.Periodo, caso.Pin), traslado: false);
    }

    [Fact]
    public async Task M02_02_pin_duplicado_rechazado_y_corregido_por_http()
    {
        await using var app = new Aplicacion();
        using var cliente = app.Cliente();
        var caso = await PrepararInicioAsync(app, "M02-02", "49000202", "9202");
        await IngresarAsync(cliente);

        var duplicado = await GuardarSegundoAsync(cliente, caso, caso.Pin);
        duplicado.StatusCode.ShouldBe(HttpStatusCode.OK);
        var paginaDuplicado = await duplicado.Content.ReadAsStringAsync();
        var bloqueError = System.Text.RegularExpressions.Regex.Match(paginaDuplicado,
            "<div class=\"aviso aviso-error\".*?</div>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(bloqueError, "<[^>]+>", " "))
            .ShouldContain("ya está asignado a otro trabajador");
        using (var ambito = app.Services.CreateScope())
        {
            var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
            (await db.Trabajadores.CountAsync()).ShouldBe(1);
            (await db.AsignacionesMarcador.CountAsync()).ShouldBe(1);
            (await db.MarcacionesCrudas.CountAsync()).ShouldBe(0);
        }

        var corregido = await GuardarSegundoAsync(cliente, caso, "9203");
        corregido.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        corregido.Headers.Location!.OriginalString.ShouldContain("/Trabajadores/Editar");
        await ProgramarAsync(cliente, caso.Planta, caso.Turno);
        var carga = await CargarParesAsync(cliente, caso.Planta, caso.Equipo, [caso.Pin, "9203"]);
        carga.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        carga.Headers.Location!.OriginalString.ShouldContain("/Marcaciones/Resultado");
        await RecalcularAsync(cliente, caso.Periodo);

        using var final = app.Services.CreateScope();
        var contexto = final.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var trabajadores = await contexto.Trabajadores.OrderBy(t => t.Id).ToListAsync();
        trabajadores.Count.ShouldBe(2);
        var asignaciones = await contexto.AsignacionesMarcador.OrderBy(a => a.IdMarcador).ToListAsync();
        asignaciones.Count.ShouldBe(2);
        asignaciones.Select(a => a.IdMarcador).ToArray().ShouldBe(["9202", "9203"]);
        asignaciones.Select(a => a.TrabajadorId).Distinct().Count().ShouldBe(2);
        asignaciones.Single(a => a.IdMarcador == caso.Pin).TrabajadorId.ShouldBe(caso.Trabajador);
        asignaciones.ShouldAllBe(a => a.EquipoId == caso.Equipo && a.EstaVigenteEn(Dia));
        var turnos = await contexto.AsignacionesTurno.Where(a => a.TurnoId == caso.Turno).ToListAsync();
        turnos.Count.ShouldBe(2);
        turnos.ShouldAllBe(a => a.FechaInicio == Dia);
        var marcas = await contexto.MarcacionesCrudas.OrderBy(m => m.IdMarcador).ThenBy(m => m.FechaHora).ToListAsync();
        marcas.Count.ShouldBe(4);
        marcas.ShouldAllBe(m => m.EquipoId == caso.Equipo);
        foreach (var pin in new[] { caso.Pin, "9203" })
            marcas.Where(m => m.IdMarcador == pin).Select(m => m.FechaHora).ToArray()
                .ShouldBe([new DateTime(2026, 11, 27, 7, 0, 0), new DateTime(2026, 11, 27, 17, 21, 0)]);
        var tareos = await contexto.TareosDiarios.Where(t => t.PeriodoId == caso.Periodo).OrderBy(t => t.TrabajadorId).ToListAsync();
        tareos.Count.ShouldBe(2);
        tareos.ShouldAllBe(t => t.Estado == EstadoTareo.Puntual && t.MinutosOrdinarios == 576
            && t.MinutosTrabajados == 576 && t.EntradaReal.HasValue && t.EntradaReal.Value.Hour == 7
            && t.SalidaReal.HasValue && t.SalidaReal.Value.Hour == 17);
        tareos.Select(t => t.TrabajadorId).OrderBy(id => id)
            .ShouldBe(trabajadores.Select(t => t.Id).OrderBy(id => id));
    }

    private sealed record Inicio(long Trabajador, long Planta, long PlantaIncorrecta,
        long Equipo, long Turno, long Periodo, long Empresa, long Puesto, string Pin);

    private static async Task<Inicio> PrepararInicioAsync(Aplicacion app, string codigo,
        string documento, string pin)
    {
        using var ambito = app.Services.CreateScope();
        var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        var tumi = await db.Plantas.SingleAsync(p => p.Codigo == "025");
        var incorrecta = await db.Plantas.SingleAsync(p => p.Codigo == "013");
        var equipo = await db.EquiposMarcador.SingleAsync(e => e.Codigo == "TUMI-01");
        equipo.PlantaId.ShouldBe(tumi.Id);
        var turno = await db.Turnos.SingleAsync(t => t.Codigo == "DIU");
        var puesto = await db.Puestos.Where(p => p.Activo && (p.EmpresaId == null || p.EmpresaId == tumi.EmpresaId))
            .OrderBy(p => p.Id).FirstAsync();
        var periodo = new Periodo { Codigo = codigo, Nombre = codigo, FechaInicio = Dia, FechaFin = Dia };
        var trabajador = new Trabajador
        {
            TipoDocumentoId = 1, NumeroDocumento = documento, ApellidoPaterno = "FICTICIO",
            ApellidoMaterno = "M02", Nombres = "PRIMERO", Sexo = Sexo.Masculino,
            EmpresaId = tumi.EmpresaId, TipoPlanilla = TipoPlanilla.Obrero,
            PlantaId = tumi.Id, PuestoId = puesto.Id, FechaIngreso = new DateOnly(2026, 1, 1)
        };
        trabajador.AbrirVinculo("m02-fixture");
        db.Periodos.Add(periodo);
        db.Trabajadores.Add(trabajador);
        await db.SaveChangesAsync();
        db.AsignacionesMarcador.Add(new AsignacionMarcador
        {
            TrabajadorId = trabajador.Id, EquipoId = equipo.Id, IdMarcador = pin, FechaInicio = Dia
        });
        await db.SaveChangesAsync();
        return new Inicio(trabajador.Id, tumi.Id, incorrecta.Id, equipo.Id,
            turno.Id, periodo.Id, tumi.EmpresaId, puesto.Id, pin);
    }

    private static async Task<HttpResponseMessage> GuardarSegundoAsync(HttpClient cliente, Inicio caso, string pin)
    {
        var token = Token(await cliente.GetStringAsync("/Trabajadores/Crear"));
        var datos = new (string, string)[]
        {
            ("__RequestVerificationToken", token),
            ("Datos.TipoDocumentoId", "1"), ("Datos.NumeroDocumento", "49000203"),
            ("Datos.ApellidoPaterno", "FICTICIO"), ("Datos.ApellidoMaterno", "M02"),
            ("Datos.Nombres", "SEGUNDO"), ("Datos.Sexo", ((int)Sexo.Masculino).ToString(CultureInfo.InvariantCulture)),
            ("Datos.EmpresaId", caso.Empresa.ToString(CultureInfo.InvariantCulture)),
            ("Datos.TipoPlanilla", ((int)TipoPlanilla.Obrero).ToString(CultureInfo.InvariantCulture)),
            ("Datos.PlantaId", caso.Planta.ToString(CultureInfo.InvariantCulture)),
            ("Datos.PuestoId", caso.Puesto.ToString(CultureInfo.InvariantCulture)),
            ("Datos.FechaIngreso", "2026-01-01"),
            ("Datos.EquipoId", caso.Equipo.ToString(CultureInfo.InvariantCulture)),
            ("Datos.IdMarcador", pin), ("Datos.MarcadorVigenteDesde", Fecha)
        };
        return await cliente.PostAsync("/Trabajadores/Guardar", new FormUrlEncodedContent(
            datos.Select(d => new KeyValuePair<string, string>(d.Item1, d.Item2))));
    }

    private static async Task<HttpResponseMessage> CargarParesAsync(HttpClient cliente, long planta,
        long equipo, IReadOnlyList<string> pines, bool token = true)
    {
        using var formulario = new MultipartFormDataContent();
        if (token)
            formulario.Add(new StringContent(Token(await cliente.GetStringAsync("/Marcaciones"))),
                "__RequestVerificationToken");
        formulario.Add(new StringContent(planta.ToString(CultureInfo.InvariantCulture)), "plantaId");
        formulario.Add(new StringContent(equipo.ToString(CultureInfo.InvariantCulture)), "equipoId");
        var texto = new StringBuilder();
        foreach (var hora in new[] { "07:00:00", "17:21:00" })
            foreach (var pin in pines)
                texto.Append(CultureInfo.InvariantCulture,
                    $"{pin,6}\t{Fecha} {hora}\t1\t0\t0\t0\r\n");
        formulario.Add(new ByteArrayContent(Encoding.ASCII.GetBytes(texto.ToString())),
            "archivo", "m02-inicio.txt");
        return await cliente.PostAsync("/Marcaciones/Cargar", formulario);
    }

    private static async Task VerificarSinCargaAsync(Aplicacion app)
    {
        using var ambito = app.Services.CreateScope();
        var db = ambito.ServiceProvider.GetRequiredService<MarcacionDbContext>();
        (await db.Importaciones.CountAsync()).ShouldBe(0);
        (await db.MarcacionesCrudas.CountAsync()).ShouldBe(0);
        (await db.TareosDiarios.CountAsync()).ShouldBe(0);
    }
}
