(function () {
    "use strict";

    var entrada = document.querySelector("[data-pmv-busqueda]");
    var tabla = document.querySelector("[data-pmv-tabla]");
    var sinCoincidencias = document.querySelector("[data-pmv-sin-coincidencias]");
    var conteo = document.getElementById("pmv-conteo-busqueda");
    var conteoResumen = document.querySelector("[data-pmv-resultados-conteo]");

    if (!entrada || !tabla || !conteo) {
        return;
    }

    var filas = Array.from(tabla.querySelectorAll("[data-pmv-fila]"));
    var normalizar = function (valor) {
        return valor.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLocaleLowerCase("es");
    };

    entrada.addEventListener("input", function () {
        var termino = normalizar(entrada.value.trim());
        var visibles = 0;

        filas.forEach(function (fila) {
            var coincide = termino.length === 0 || normalizar(fila.textContent).includes(termino);
            fila.hidden = !coincide;
            if (coincide) {
                visibles++;
            }
        });

        conteo.textContent = visibles + " de " + filas.length + " registro(s) mostrado(s)";
        if (conteoResumen) {
            conteoResumen.textContent = termino.length === 0
                ? filas.length + " registro(s)"
                : visibles + " de " + filas.length + " registro(s)";
        }
        if (sinCoincidencias) {
            sinCoincidencias.hidden = visibles !== 0;
        }
    });
})();
