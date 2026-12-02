// Justificación grupal por movilidad: conserva la selección de trabajadores al filtrar,
// recargar o cambiar de página del padrón.
//
// La selección no vive en el servidor hasta que se confirma: viaja en la URL, en un único
// parámetro "ids" separado por comas. Esta pieza solo tiene que mantenerlo al día antes de
// cada navegación —filtrar o pasar de página—, uniendo lo ya acumulado con lo que esté
// marcado en la página actual. El parcial de paginación es genérico y no sabe nada de esto,
// así que sus enlaces se interceptan aquí en vez de tocarlo.

(function () {
    "use strict";

    var formFiltro = document.getElementById("form-filtro");
    var formRevisar = document.getElementById("form-revisar");
    var campoIdsAcumulados = document.getElementById("ids-acumulados");

    if (!formFiltro || !campoIdsAcumulados) {
        return;
    }

    function idsAcumulados() {
        return campoIdsAcumulados.value
            .split(",")
            .map(function (texto) { return texto.trim(); })
            .filter(function (texto) { return texto.length > 0; });
    }

    function idsMarcadosEnPagina() {
        if (!formRevisar) {
            return [];
        }

        var marcas = formRevisar.querySelectorAll('input[name="TrabajadorIds"]');
        var ids = [];

        marcas.forEach(function (campo) {
            // Las casillas visibles solo cuentan si están marcadas; los ocultos (otras
            // páginas) ya forman parte de la selección sin condición.
            if (campo.type !== "checkbox" || campo.checked) {
                ids.push(campo.value);
            }
        });

        return ids;
    }

    function idsCombinados() {
        var combinados = idsAcumulados().concat(idsMarcadosEnPagina());
        return combinados.filter(function (id, indice) {
            return combinados.indexOf(id) === indice;
        });
    }

    formFiltro.addEventListener("submit", function () {
        campoIdsAcumulados.value = idsCombinados().join(",");
    });

    document.querySelectorAll(".paginacion a").forEach(function (enlace) {
        enlace.addEventListener("click", function (evento) {
            evento.preventDefault();

            var destino = new URL(enlace.href, window.location.href);
            destino.searchParams.set("ids", idsCombinados().join(","));
            window.location.assign(destino.toString());
        });
    });
})();
