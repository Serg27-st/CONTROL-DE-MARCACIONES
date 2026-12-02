(() => {
    "use strict";

    const selectorTurno = document.querySelector("[data-pmass-turno]");
    const resumenTurno = document.querySelector("[data-pmass-turno-resumen]");
    if (selectorTurno && resumenTurno) {
        const actualizarResumen = () => {
            const opcion = selectorTurno.selectedOptions[0];
            const tieneTurno = opcion && opcion.value;
            resumenTurno.hidden = !tieneTurno;
            if (!tieneTurno) return;

            resumenTurno.querySelector("[data-horario]").textContent = opcion.dataset.horario;
            resumenTurno.querySelector("[data-refrigerio]").textContent = opcion.dataset.refrigerio;
            resumenTurno.querySelector("[data-tolerancia]").textContent = opcion.dataset.tolerancia;
        };
        selectorTurno.addEventListener("change", actualizarResumen);
        actualizarResumen();
    }

    const seleccion = document.querySelector("[data-pmass-seleccion]");
    if (seleccion) {
        const casillas = [...seleccion.querySelectorAll("[data-pmass-trabajador]")];
        const contador = seleccion.querySelector("[data-pmass-contador] strong");
        const contadorBoton = seleccion.querySelector("[data-pmass-contador-boton]");
        const totalInicial = Number(seleccion.dataset.seleccionados || 0);

        const actualizarContador = () => {
            const variacion = casillas.reduce((total, casilla) => {
                const inicial = casilla.dataset.inicial === "true";
                if (casilla.checked === inicial) return total;
                return total + (casilla.checked ? 1 : -1);
            }, 0);
            const total = Math.max(0, totalInicial + variacion);
            contador.textContent = total.toString();
            if (contadorBoton) contadorBoton.textContent = total.toString();
        };

        casillas.forEach((casilla) => casilla.addEventListener("change", actualizarContador));
    }

    const confirmacion = document.querySelector("[data-pmass-confirmacion-form]");
    if (confirmacion) {
        confirmacion.addEventListener("submit", () => {
            const boton = confirmacion.querySelector('button[type="submit"]');
            if (boton) {
                boton.disabled = true;
                boton.textContent = "Confirmando…";
            }
        });
    }
})();
