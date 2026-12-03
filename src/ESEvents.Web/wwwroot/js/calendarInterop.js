window.eseventsCalendar = (() => {
    let calendar;
    const defaultEventColor = "#52616B";
    const colorOverrideKey = (userId, eventId) => `esevents-event-color:${userId}:${eventId}`;
    const isHexColor = color => /^#[0-9a-f]{6}$/i.test(color ?? "");
    const readableTextColor = color => {
        const channels = color.slice(1).match(/.{2}/g).map(channel => parseInt(channel, 16) / 255);
        const luminance = channels
            .map(channel => channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4)
            .reduce((sum, channel, index) => sum + channel * [0.2126, 0.7152, 0.0722][index], 0);
        return luminance > 0.179 ? "#000000" : "#FFFFFF";
    };

    async function persistMovedEvent(info, dotNetReference) {
        const allDayEnd = new Date(info.event.start);
        allDayEnd.setDate(allDayEnd.getDate() + 1);
        const start = info.event.start?.toISOString();
        const end = info.event.end?.toISOString() ||
            (info.event.allDay
                ? allDayEnd.toISOString()
                : new Date(info.event.start.getTime() + 3600000).toISOString());

        try {
            const saved = await dotNetReference.invokeMethodAsync(
                "UpdateEventTime",
                info.event.id,
                start,
                end,
                info.event.allDay);
            if (!saved) info.revert();
        } catch {
            info.revert();
        }
    }

    return {
        init(element, dotNetReference, userId) {
            calendar = new FullCalendar.Calendar(element, {
                initialView: "dayGridMonth",
                timeZone: "local",
                height: "auto",
                nowIndicator: true,
                selectable: true,
                editable: true,
                eventDurationEditable: true,
                headerToolbar: {
                    left: "prev,next today",
                    center: "title",
                    right: "dayGridMonth,timeGridWeek,timeGridDay"
                },
                events: async (fetchInfo, successCallback, failureCallback) => {
                    try {
                        const events = await dotNetReference.invokeMethodAsync(
                            "LoadEvents",
                            fetchInfo.startStr,
                            fetchInfo.endStr);
                        successCallback(events.map(event => {
                            const override = window.localStorage.getItem(colorOverrideKey(userId, event.id));
                            const eventColor = isHexColor(override)
                                ? override
                                : isHexColor(event.departmentColor) ? event.departmentColor : defaultEventColor;
                            return {
                                id: event.id,
                                title: event.title,
                                start: event.start,
                                end: event.end,
                                allDay: event.allDay,
                                editable: event.canManage,
                                backgroundColor: eventColor,
                                borderColor: eventColor,
                                textColor: readableTextColor(eventColor),
                                extendedProps: {
                                    description: event.description,
                                    canManage: event.canManage,
                                    departmentId: event.departmentId,
                                    departmentName: event.departmentName,
                                    departmentColor: event.departmentColor,
                                    currentUserRole: event.currentUserRole
                                }
                            };
                        }));
                    } catch (error) {
                        failureCallback(error);
                    }
                },
                dateClick: async info => {
                    const end = new Date(info.date);
                    if (info.allDay) end.setDate(end.getDate() + 1);
                    else end.setHours(end.getHours() + 1);
                    await dotNetReference.invokeMethodAsync(
                        "CreateEventAt",
                        info.date.toISOString(),
                        end.toISOString(),
                        info.allDay);
                },
                eventClick: async info => {
                    await dotNetReference.invokeMethodAsync("SelectEvent", info.event.id);
                },
                eventDidMount: info => {
                    const description = info.event.extendedProps.description;
                    info.el.title = description ? `${info.event.title}\n${description}` : info.event.title;
                    const departmentName = info.event.extendedProps.departmentName;
                    if (departmentName)
                        info.el.setAttribute("aria-label", `${info.event.title}, ${departmentName}${description ? `, ${description}` : ""}`);
                },
                eventDrop: info => persistMovedEvent(info, dotNetReference),
                eventResize: info => persistMovedEvent(info, dotNetReference)
            });
            calendar.render();
        },
        refresh() {
            calendar?.refetchEvents();
        },
        getEventColorOverride(userId, eventId) {
            const color = window.localStorage.getItem(colorOverrideKey(userId, eventId));
            return isHexColor(color) ? color : null;
        },
        setEventColorOverride(userId, eventId, color) {
            const key = colorOverrideKey(userId, eventId);
            if (color === null) {
                window.localStorage.removeItem(key);
                return;
            }
            if (!isHexColor(color)) throw new Error("Choose a valid event color.");
            window.localStorage.setItem(key, color.toUpperCase());
        },
        getVisibleDates() {
            if (!calendar) throw new Error("The calendar is not ready.");
            const lastDay = new Date(calendar.view.activeEnd);
            lastDay.setDate(lastDay.getDate() - 1);
            const formatDate = date => {
                const pad = value => String(value).padStart(2, "0");
                return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
            };
            return [formatDate(calendar.view.activeStart), formatDate(lastDay)];
        },
        async downloadExport(format, start, end, includeParticipants) {
            const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
            if (!timeZone) throw new Error("The browser could not determine your time zone.");
            const query = new URLSearchParams({ start, end, timeZone, includeParticipants: String(includeParticipants) });
            const response = await fetch(`/api/events/export/${encodeURIComponent(format)}?${query}`, {
                credentials: "same-origin",
                cache: "no-store"
            });
            if (!response.ok) {
                let detail = `Request failed (${response.status}).`;
                if (response.headers.get("content-type")?.includes("json")) {
                    const problem = await response.json();
                    detail = problem.detail || problem.title || detail;
                }
                throw new Error(detail);
            }
            const url = URL.createObjectURL(await response.blob());
            try {
                const link = document.createElement("a");
                link.href = url;
                link.download = `events-${start}-to-${end}.${format}`;
                document.body.appendChild(link);
                link.click();
                link.remove();
            } finally {
                URL.revokeObjectURL(url);
            }
        },
        destroy() {
            calendar?.destroy();
            calendar = undefined;
        },
        toLocalDateTime(isoValue) {
            const date = new Date(isoValue);
            const pad = value => String(value).padStart(2, "0");
            return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
        },
        toUtcIso(localValue) {
            if (!localValue) throw new Error("Enter a valid event date and time.");
            const date = new Date(localValue);
            if (Number.isNaN(date.getTime())) throw new Error("Enter a valid event date and time.");
            return date.toISOString();
        }
    };
})();
