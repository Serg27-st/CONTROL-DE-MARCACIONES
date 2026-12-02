// Previsualizacion de vinculaciones biometricas (/VinculacionesBiometricas/Previsualizar):
// edicion manual de las filas en RevisionManual (buscar trabajador y asignarlo) y el envio
// del formulario de seleccion.
//
// Vive en un archivo propio -y no como <script> dentro de la vista- porque la
// Content-Security-Policy del sitio declara `script-src 'self'` SIN `'unsafe-inline'`
// (ver Program.cs): un <script> embebido en el HTML queda bloqueado por el navegador sin
// ningun error visible en la pantalla, asi que cada boton de esta vista deja de responder.
// Es la misma razon por la que searchable-select-init.js tampoco esta en el layout.
(() => {
    "use strict";

    const formulario = document.getElementById("form-vinculaciones-biometricas");
    if (!formulario) return;

    const token = formulario.querySelector('input[name="__RequestVerificationToken"]').value;
    const version = formulario.querySelector("[data-version-propuesta]");
    const botonRevisar = formulario.querySelector("[data-revisar-seleccion]");
    const conteoConfirmables = document.querySelector("[data-conteo-confirmables]");
    const conteoRevision = document.querySelector("[data-conteo-revision]");

    const cerrarEditor = (fila) => {
        const editor = fila.querySelector("[data-editor-manual]");
        const boton = fila.querySelector("[data-editar-manual]");
        editor.hidden = true;
        boton.hidden = false;
        boton.setAttribute("aria-expanded", "false");
        boton.focus();
    };

    formulario.querySelectorAll("[data-fila-decision]").forEach((fila) => {
        const botonEditar = fila.querySelector("[data-editar-manual]");
        if (!botonEditar) return;

        const editor = fila.querySelector("[data-editor-manual]");
        const buscador = fila.querySelector("[data-buscar-trabajador]");
        const resultados = fila.querySelector("[data-resultados-trabajadores]");
        const seleccionado = fila.querySelector("[data-trabajador-seleccionado]");
        const aplicar = fila.querySelector("[data-aplicar-manual]");
        const mensaje = fila.querySelector("[data-mensaje-manual]");
        let trabajadorId = 0;
        let temporizador;

        botonEditar.addEventListener("click", () => {
            botonEditar.hidden = true;
            botonEditar.setAttribute("aria-expanded", "true");
            editor.hidden = false;
            buscador.focus();
        });
        fila.querySelector("[data-cancelar-manual]").addEventListener("click", () => cerrarEditor(fila));
        editor.addEventListener("keydown", (evento) => {
            if (evento.key === "Escape") cerrarEditor(fila);
        });

        buscador.addEventListener("input", () => {
            window.clearTimeout(temporizador);
            trabajadorId = 0;
            aplicar.disabled = true;
            seleccionado.textContent = "";
            mensaje.textContent = "";
            const texto = buscador.value.trim();
            if (!texto) {
                resultados.hidden = true;
                resultados.replaceChildren();
                return;
            }

            temporizador = window.setTimeout(async () => {
                const parametros = new URLSearchParams({
                    texto,
                    plantaId: formulario.dataset.plantaId,
                    fecha: fila.dataset.fecha
                });
                try {
                    const respuesta = await fetch(`${formulario.dataset.buscarUrl}?${parametros}`, {
                        headers: { "Accept": "application/json" }
                    });
                    if (!respuesta.ok) throw new Error();
                    const trabajadores = await respuesta.json();
                    resultados.replaceChildren();
                    if (!trabajadores.length) {
                        const vacio = document.createElement("div");
                        vacio.className = "busqueda-rapida-item busqueda-rapida-vacio";
                        vacio.textContent = "Sin trabajadores vigentes en la planta y fecha.";
                        resultados.appendChild(vacio);
                    }
                    trabajadores.forEach((trabajador) => {
                        const opcion = document.createElement("button");
                        opcion.type = "button";
                        opcion.className = "busqueda-rapida-item";
                        opcion.setAttribute("role", "option");
                        const titulo = document.createElement("span");
                        titulo.className = "busqueda-rapida-titulo";
                        titulo.textContent = trabajador.apellidosYNombres;
                        const detalle = document.createElement("span");
                        detalle.className = "busqueda-rapida-detalle";
                        detalle.textContent = `${trabajador.tipoDocumento} ${trabajador.numeroDocumento} · ${trabajador.planta}`;
                        opcion.append(titulo, detalle);
                        opcion.addEventListener("click", () => {
                            trabajadorId = trabajador.id;
                            seleccionado.textContent = `Seleccionado: ${trabajador.apellidosYNombres}`;
                            aplicar.disabled = false;
                            resultados.hidden = true;
                            aplicar.focus();
                        });
                        resultados.appendChild(opcion);
                    });
                    resultados.hidden = false;
                } catch {
                    resultados.hidden = true;
                    mensaje.textContent = "No se pudo completar la búsqueda.";
                }
            }, 300);
        });

        aplicar.addEventListener("click", async () => {
            if (!trabajadorId) return;
            aplicar.disabled = true;
            mensaje.textContent = "Guardando selección…";
            const datos = new URLSearchParams({
                __RequestVerificationToken: token,
                ConciliacionId: formulario.querySelector('[name="ConciliacionId"]').value,
                Version: version.value,
                DecisionId: fila.dataset.filaDecision,
                TrabajadorId: trabajadorId.toString()
            });
            try {
                const respuesta = await fetch(formulario.dataset.asignarUrl, {
                    method: "POST",
                    headers: { "Content-Type": "application/x-www-form-urlencoded", "Accept": "application/json" },
                    body: datos.toString()
                });
                const resultado = await respuesta.json().catch(() => ({}));
                if (!respuesta.ok) throw new Error(resultado.mensaje || "No se pudo guardar la selección.");

                version.value = resultado.version;
                fila.querySelector("[data-trabajador]").textContent = resultado.trabajador;
                fila.querySelector("[data-documento]").textContent = resultado.documento;
                fila.querySelector("[data-decision]").textContent = "Selección manual";
                const estado = fila.querySelector("[data-estado]");
                estado.textContent = resultado.resultado;
                estado.className = "etiqueta etiqueta-puntual";
                const diagnostico = fila.querySelector("[data-diagnostico]");
                diagnostico.replaceChildren();
                if (resultado.motivo) {
                    const motivo = document.createElement("div");
                    motivo.textContent = resultado.motivo;
                    diagnostico.appendChild(motivo);
                }
                if (resultado.diagnosticos?.length) {
                    const lista = document.createElement("small");
                    lista.textContent = resultado.diagnosticos.join(" · ");
                    diagnostico.appendChild(lista);
                }
                const celda = fila.querySelector("[data-celda-seleccion]");
                const casilla = document.createElement("input");
                casilla.type = "checkbox";
                casilla.name = "Decisiones";
                casilla.value = resultado.decisionId;
                casilla.setAttribute("aria-label", `Seleccionar registro ${fila.dataset.indice}`);
                celda.replaceChildren(casilla);
                conteoConfirmables.textContent = (Number(conteoConfirmables.textContent) + 1).toString();
                conteoRevision.textContent = Math.max(0, Number(conteoRevision.textContent) - 1).toString();
                botonRevisar.disabled = false;
                casilla.focus();
            } catch (error) {
                aplicar.disabled = false;
                mensaje.textContent = error.message;
            }
        });
    });
})();
