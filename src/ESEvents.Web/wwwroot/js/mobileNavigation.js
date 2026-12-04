window.eseventsMobile = {
    focusPanel(element, maxWidth) {
        if (!element || !window.matchMedia(`(max-width: ${maxWidth}px)`).matches) return;

        const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
        element.focus({ preventScroll: true });
        element.scrollIntoView({ behavior: reducedMotion ? "instant" : "smooth", block: "start" });
    }
};
