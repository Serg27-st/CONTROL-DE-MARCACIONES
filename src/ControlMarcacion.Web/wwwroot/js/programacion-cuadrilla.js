(() => {
    "use strict";

    const normalizar = (valor) => valor.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLocaleLowerCase();
    const sinOpciones = (select, texto) => select.replaceChildren(new Option(texto || "Seleccione…", ""));

    document.querySelectorAll("[data-cuad-form]").forEach((form) => {
        const seleccionar = (nombre) => form.querySelector("[data-cuad-" + nombre + "]");
        const buscar = seleccionar("buscar");
        const personas = seleccionar("personas");
        const estado = seleccionar("opciones-estado");
        const resumen = seleccionar("seleccion-resumen");
        const fecha = seleccionar("fecha");
        const planta = seleccionar("planta");
        const plantilla = seleccionar("plantilla");

        function actualizarTramos() {
            const usaPlantilla = plantilla?.checked || false;
            form.querySelectorAll("[data-cuad-tramo]").forEach((fila) => {
                const descanso = fila.querySelector("[data-cuad-tipo]").value === "Descanso";
                const turno = fila.querySelector("[data-cuad-turno]");
                const dias = fila.querySelector("[data-cuad-dias]");
                fila.querySelector("[data-cuad-tipo]").disabled = usaPlantilla;
                turno.disabled = descanso || usaPlantilla;
                dias.disabled = usaPlantilla;
                dias.readOnly = descanso;
                if (descanso) {
                    turno.value = "";
                    dias.value = "1";
                }
            });

            if (plantilla) {
                seleccionar("modalidad").hidden = plantilla.checked;
                seleccionar("plantilla-campos").hidden = !plantilla.checked;
                seleccionar("tramos").hidden = plantilla.checked;
            }
        }

        function filtrarPersonas() {
            if (!personas) {
                return;
            }
            const filtro = normalizar(buscar?.value.trim() || "");
            let visibles = 0;
            personas.querySelectorAll("[data-cuad-persona]").forEach((item) => {
                item.hidden = !normalizar(item.textContent).includes(filtro);
                if (!item.hidden) {
                    visibles++;
                }
            });
            estado.textContent = visibles + " persona(s) disponible(s)";
            if (resumen) {
                const seleccionadas = Array.from(personas.querySelectorAll("input:checked"),
                    (input) => input.labels[0].innerText.trim().split("\n")[0]);
                const nombres = seleccionadas.slice(0, 12);
                resumen.textContent = seleccionadas.length
                    ? "Selección (" + seleccionadas.length + ") · " + nombres.join(" · ") +
                        (seleccionadas.length > nombres.length ? " · y más" : "")
                    : "Sin trabajadores seleccionados.";
            }
        }

        function trabajadorOpcion(persona, elegidos) {
            const label = document.createElement("label");
            label.dataset.cuadPersona = "";
            const input = document.createElement("input");
            input.type = "checkbox";
            input.name = "TrabajadorIds";
            input.value = persona.trabajadorId;
            input.checked = elegidos.has(input.value);
            const nombre = document.createElement("span");
            nombre.append(persona.nombre + " · " + persona.numeroDocumento, document.createElement("br"));
            const asignacion = document.createElement("small");
            asignacion.textContent = persona.asignacionActual || "Sin turno";
            nombre.append(asignacion);
            label.append(input, nombre);
            return label;
        }

        let consulta;
        async function cargarOpciones() {
            const urlBase = form.dataset.cuadOpciones || form.dataset.cuadTrasladoUrl;
            if (!urlBase) {
                return;
            }
            consulta?.abort();
            const actual = new AbortController();
            consulta = actual;
            const integrantes = seleccionar("integrantes");
            if (!fecha?.value || (planta && !planta.value)) {
                if (personas) {
                    personas.replaceChildren();
                    form.querySelectorAll("[data-cuad-turnos]").forEach((select) => sinOpciones(select));
                    filtrarPersonas();
                }
                if (integrantes) {
                    sinOpciones(integrantes);
                }
                estado.textContent = "Indique la planta y la fecha para cargar las opciones.";
                for (const boton of form.querySelectorAll('button[type="submit"]')) {
                    boton.disabled = false;
                }
                return;
            }
            const url = new URL(urlBase, location.origin);
            url.searchParams.set("fecha", fecha.value);
            if (planta) {
                url.searchParams.set("plantaId", planta.value);
                const id = seleccionar("id")?.value;
                if (id) {
                    url.searchParams.set("id", id);
                }
            }
            for (const boton of form.querySelectorAll('button[type="submit"]')) {
                boton.disabled = true;
            }
            estado.textContent = "Cargando opciones…";
            try {
                const respuesta = await fetch(url, { signal: actual.signal, credentials: "same-origin" });
                if (!respuesta.ok) {
                    throw new Error("Opciones no disponibles");
                }
                const datos = await respuesta.json();
                if (integrantes) {
                    const anterior = integrantes.value;
                    sinOpciones(integrantes);
                    datos.forEach((p) => integrantes.add(new Option(p.nombre + " · " + p.numeroDocumento,
                        p.trabajadorId, false, String(p.trabajadorId) === anterior)));
                    estado.textContent = datos.length + " integrante(s) de origen en la fecha.";
                } else {
                    const anteriores = new Set(Array.from(personas.querySelectorAll("input:checked"), (input) => input.value));
                    personas.replaceChildren(...datos.candidatos.map((p) => trabajadorOpcion(p, anteriores)));
                    form.querySelectorAll("[data-cuad-turnos]").forEach((select) => {
                        const anterior = select.value;
                        sinOpciones(select);
                        datos.turnos.forEach((t) => select.add(new Option(t.nombre, t.id, false, String(t.id) === anterior)));
                    });
                    actualizarTramos();
                    filtrarPersonas();
                }
            } catch (error) {
                if (error.name !== "AbortError") {
                    personas?.replaceChildren();
                    form.querySelectorAll("[data-cuad-turnos]").forEach((select) => sinOpciones(select));
                    if (integrantes) {
                        sinOpciones(integrantes);
                    }
                    estado.textContent = "No se pudieron cargar las opciones. Revise la planta y la fecha.";
                }
            } finally {
                if (consulta === actual) {
                    for (const boton of form.querySelectorAll('button[type="submit"]')) {
                        boton.disabled = false;
                    }
                }
            }
        }

        form.addEventListener("change", (evento) => {
            const elemento = evento.target;
            if (elemento === plantilla || elemento.matches("[data-cuad-tipo]")) {
                actualizarTramos();
            }
            if (elemento === planta || elemento === fecha) {
                cargarOpciones();
            }
            if (elemento.name === "TrabajadorIds") {
                filtrarPersonas();
            }
        });
        buscar?.addEventListener("input", filtrarPersonas);

        const pasos = Array.from(form.querySelectorAll("[data-cuad-paso]"));
        const navegacion = seleccionar("pasos");
        if (navegacion) {
            const anterior = seleccionar("anterior");
            const siguiente = seleccionar("siguiente");
            const enviar = seleccionar("enviar");
            let activo = form.dataset.cuadRevisada === "true" ? pasos.length - 1 : 0;
            function aplicarPaso(enfocar) {
                pasos.forEach((seccion, indice) => { seccion.hidden = indice !== activo; });
                Array.from(navegacion.children).forEach((indicador, indice) => {
                    if (indice === activo) {
                        indicador.setAttribute("aria-current", "step");
                    } else {
                        indicador.removeAttribute("aria-current");
                    }
                });
                anterior.hidden = activo === 0;
                siguiente.hidden = activo === pasos.length - 1;
                enviar.hidden = !siguiente.hidden;
                if (enfocar) {
                    pasos[activo].querySelector("h2")?.focus();
                }
            }
            anterior.addEventListener("click", () => { activo--; aplicarPaso(true); });
            siguiente.addEventListener("click", () => {
                const invalido = pasos[activo].querySelector("input:invalid, select:invalid, textarea:invalid");
                if (invalido) {
                    invalido.reportValidity();
                    return;
                }
                activo++;
                aplicarPaso(true);
                if (activo === 1 && planta?.value && !seleccionar("turnos")?.options[1]) {
                    cargarOpciones();
                }
            });
            aplicarPaso(form.dataset.cuadRevisada === "true");
            form.addEventListener("invalid", (evento) => {
                const indice = pasos.findIndex((paso) => paso.contains(evento.target));
                if (indice >= 0 && indice !== activo) {
                    activo = indice;
                    aplicarPaso(false);
                }
            }, true);
        }
        actualizarTramos();
        filtrarPersonas();
        seleccionar("errores")?.focus();
    });
})();
