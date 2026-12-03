window.eseventsTheme = (() => {
    const preferenceKey = "esevents-theme";
    return {
        initialize() {
            const preference = window.localStorage.getItem(preferenceKey);
            const isDark = preference === "dark" ||
                (preference !== "light" && window.matchMedia("(prefers-color-scheme: dark)").matches);
            document.documentElement.dataset.theme = preference ?? "system";
            return isDark;
        },
        setDarkMode(isDark) {
            const preference = isDark ? "dark" : "light";
            window.localStorage.setItem(preferenceKey, preference);
            document.documentElement.dataset.theme = preference;
        }
    };
})();
