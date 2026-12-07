window.eseventsVoice = (() => {
    const sessions = new Map();
    const clear = session => {
        clearTimeout(session.timer);
        if (session.stream) session.stream.getTracks().forEach(track => track.stop());
        if (session.url) URL.revokeObjectURL(session.url);
    };
    return {
        async start(id, callback) {
            if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia || !window.MediaRecorder)
                throw new Error("Recording requires a supported browser and a secure connection.");
            const type = ["audio/webm;codecs=opus", "audio/mp4;codecs=mp4a.40.2", "audio/mp4"]
                .find(value => MediaRecorder.isTypeSupported(value));
            if (!type) throw new Error("This browser does not support a compatible recording format.");
            const session = { callback, cancelled: false, chunks: [] };
            sessions.set(id, session);
            try {
                session.stream = await navigator.mediaDevices.getUserMedia({ audio: true });
                if (session.cancelled) { clear(session); return false; }
                session.recorder = new MediaRecorder(session.stream, { mimeType: type, audioBitsPerSecond: 32000 });
                session.recorder.ondataavailable = event => {
                    if (event.data.size) session.chunks.push(event.data);
                };
                session.recorder.onerror = () => {
                    session.cancelled = true;
                    clear(session);
                    sessions.delete(id);
                    callback.invokeMethodAsync("RecordingFailed").catch(console.error);
                };
                session.recorder.onstop = () => {
                    clearTimeout(session.timer);
                    session.stream.getTracks().forEach(track => track.stop());
                    if (session.cancelled) return;
                    session.blob = new Blob(session.chunks, { type: session.recorder.mimeType });
                    session.url = URL.createObjectURL(session.blob);
                    callback.invokeMethodAsync("RecordingStopped", session.url, session.blob.size, session.blob.type)
                        .catch(console.error);
                };
                session.recorder.start();
                session.timer = setTimeout(() => {
                    if (session.recorder.state === "recording") session.recorder.stop();
                }, 59500);
                return true;
            } catch (error) {
                clear(session);
                sessions.delete(id);
                throw error;
            }
        },
        stop(id) {
            const session = sessions.get(id);
            if (!session || session.recorder?.state !== "recording") throw new Error("No recording is active.");
            session.recorder.stop();
        },
        stream(id) {
            const session = sessions.get(id);
            if (!session?.blob) throw new Error("The recording is no longer available.");
            return session.blob;
        },
        cancel(id) {
            const session = sessions.get(id);
            if (!session) return;
            session.cancelled = true;
            if (session.recorder?.state === "recording") session.recorder.stop();
            clear(session);
            sessions.delete(id);
        }
    };
})();
