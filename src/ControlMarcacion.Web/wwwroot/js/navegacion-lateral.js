(function () {
    "use strict";

    var botonAbrir = document.querySelector("[data-menu-abrir]");
    var botonCerrar = document.querySelector("[data-menu-cerrar]");
    var menu = document.getElementById("navegacion-principal");
    var breakpoint = window.matchMedia("(max-width: 900px)");
    var fondo = [
        document.querySelector(".saltar-contenido"),
        document.querySelector(".marca-aplicacion"),
        document.querySelector(".sesion"),
        document.getElementById("contenido-principal")
    ].filter(Boolean);

    if (!botonAbrir || !botonCerrar || !menu) {
        return;
    }

    function elementosEnfocables() {
        return Array.from(menu.querySelectorAll("a[href]"))
            .filter(function (elemento) { return !elemento.hasAttribute("disabled"); });
    }

    function bloquearFondo(bloqueado) {
        fondo.forEach(function (elemento) { elemento.inert = bloqueado; });
    }

    function cerrar(devolverFoco) {
        document.body.classList.remove("menu-abierto");
        botonAbrir.setAttribute("aria-expanded", "false");
        bloquearFondo(false);

        // El foco sale del menú antes de volverlo inert/aria-hidden. Así nunca queda
        // retenido dentro de un árbol que acabamos de ocultar a tecnologías de asistencia.
        if (devolverFoco && document.contains(botonAbrir)) {
            botonAbrir.focus();
        }

        menu.inert = true;
        menu.setAttribute("aria-hidden", "true");
        menu.removeAttribute("role");
        menu.removeAttribute("aria-modal");
    }

    function abrir() {
        if (!breakpoint.matches) {
            return;
        }

        menu.inert = false;
        menu.removeAttribute("aria-hidden");
        menu.setAttribute("role", "dialog");
        menu.setAttribute("aria-modal", "true");
        bloquearFondo(true);
        document.body.classList.add("menu-abierto");
        botonAbrir.setAttribute("aria-expanded", "true");

        var primero = elementosEnfocables()[0];
        if (primero) {
            primero.focus();
        }
    }

    function sincronizarResponsive() {
        if (breakpoint.matches) {
            cerrar(menu.contains(document.activeElement));
            return;
        }

        document.body.classList.remove("menu-abierto");
        botonAbrir.setAttribute("aria-expanded", "false");
        bloquearFondo(false);
        menu.inert = false;
        menu.removeAttribute("aria-hidden");
        menu.removeAttribute("role");
        menu.removeAttribute("aria-modal");
    }

    botonAbrir.addEventListener("click", function () {
        if (document.body.classList.contains("menu-abierto")) {
            cerrar(true);
        } else {
            abrir();
        }
    });

    botonCerrar.addEventListener("click", function () { cerrar(true); });

    menu.addEventListener("click", function (evento) {
        if (evento.target.closest("a")) {
            cerrar(true);
        }
    });

    document.addEventListener("keydown", function (evento) {
        if (!breakpoint.matches || !document.body.classList.contains("menu-abierto")) {
            return;
        }

        if (evento.key === "Escape") {
            evento.preventDefault();
            cerrar(true);
            return;
        }

        if (evento.key !== "Tab") {
            return;
        }

        var enfocables = elementosEnfocables();
        if (enfocables.length === 0) {
            evento.preventDefault();
            return;
        }

        var primero = enfocables[0];
        var ultimo = enfocables[enfocables.length - 1];

        if (evento.shiftKey && document.activeElement === primero) {
            evento.preventDefault();
            ultimo.focus();
        } else if (!evento.shiftKey && document.activeElement === ultimo) {
            evento.preventDefault();
            primero.focus();
        }
    });

    if (typeof breakpoint.addEventListener === "function") {
        breakpoint.addEventListener("change", sincronizarResponsive);
    } else {
        breakpoint.addListener(sincronizarResponsive);
    }

    sincronizarResponsive();
})();
