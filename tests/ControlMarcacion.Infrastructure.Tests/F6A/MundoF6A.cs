using static ControlMarcacion.Infrastructure.Tests.F6A.ArnesMultiPlanta;

namespace ControlMarcacion.Infrastructure.Tests.F6A;

/// <summary>
/// Dos plantas existentes del catálogo sembrado (identificadas por código), con padrón, marcaciones y un periodo 26→25
/// ya cargados. Es el punto de partida común de los escenarios de aislamiento, concurrencia y versionado.
/// </summary>
internal sealed record DosPlantas(
    ArnesMultiPlanta Arnes,
    long PlantaA,
    long PlantaB,
    long EquipoA,
    long EquipoBal,
    long EquipoBmz,
    long Diu,
    long Noc,
    long Periodo1,
    long TrabajadorA1,
    long TrabajadorA2,
    long TrabajadorBal,
    long TrabajadorBmz)
{
    public static async Task<DosPlantas> CrearAsync(ArnesMultiPlanta arnes)
    {
        var plantaA = await arnes.PlantaPorCodigoAsync("013");
        var plantaB = await arnes.PlantaPorCodigoAsync("027");
        var equipoA = await arnes.EquipoPorCodigoAsync("DETERGENTES-01");
        var equipoBal = await arnes.EquipoPorCodigoAsync("PLANTA1-AL");
        var equipoBmz = await arnes.EquipoPorCodigoAsync("PLANTA1-MZ");
        var diu = await arnes.TurnoPorCodigoAsync("DIU");
        var noc = await arnes.TurnoPorCodigoAsync("NOC");
        var p1 = await arnes.CrearPeriodoAsync("F6A-P1", D(10, 26), D(11, 25));

        var a1 = await arnes.CrearTrabajadorAsync(plantaA, equipoA, "14", diu, "AAUNO");
        var a2 = await arnes.CrearTrabajadorAsync(plantaA, equipoA, "15", diu, "AADOS");
        var bal = await arnes.CrearTrabajadorAsync(plantaB, equipoBal, "14", noc, "BBAL");
        var bmz = await arnes.CrearTrabajadorAsync(plantaB, equipoBmz, "14", diu, "BBMZ");

        await arnes.CoberturaAsync(plantaA, equipoA, D(10, 26), D(11, 25), 0);
        await arnes.CoberturaAsync(plantaB, equipoBal, D(10, 26), D(11, 25), 1);
        await arnes.CoberturaAsync(plantaB, equipoBmz, D(10, 26), D(11, 25), 2);

        await arnes.ImportarAsync(plantaA, equipoA,
        [
            ("14", H(11, 10, 7, 0)), ("14", H(11, 10, 17, 21)),
            ("15", H(11, 10, 7, 3)), ("15", H(11, 10, 17, 21))
        ]);
        await arnes.ImportarAsync(plantaB, equipoBmz, [("14", H(11, 10, 7, 30)), ("14", H(11, 10, 17, 21))]);
        await arnes.ImportarAsync(plantaB, equipoBal, [("14", H(11, 10, 19, 0)), ("14", H(11, 11, 5, 21))]);

        return new DosPlantas(arnes, plantaA, plantaB, equipoA, equipoBal, equipoBmz, diu, noc, p1, a1, a2, bal, bmz);
    }
}
