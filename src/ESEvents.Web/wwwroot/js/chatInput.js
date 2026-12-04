document.addEventListener("keydown", event => {
    if (event.key !== "Enter" || event.shiftKey || event.altKey || event.isComposing || event.keyCode === 229)
        return;

    const field = event.target.closest(".chat-message-field");
    if (!field || !event.target.matches("input, textarea"))
        return;

    event.preventDefault();
    event.stopPropagation();
    if (!event.repeat)
        field.closest(".message-input-container").querySelector(".chat-send-button").click();
});

window.eseventsChatTime = {
    getTimeZone() {
        const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
        if (!timeZone) throw new Error("The browser could not determine your time zone.");
        return timeZone;
    }
};
