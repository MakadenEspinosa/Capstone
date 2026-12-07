window.eseventsCalls = (() => {
    let dotnet, pc, stream, heartbeat, generation = 0;
    let incoming = Promise.resolve(), outgoing = Promise.resolve(), pendingCandidates = [];

    function stop() {
        generation++;
        clearInterval(heartbeat);
        heartbeat = null;
        if (pc) {
            pc.onicecandidate = pc.ontrack = pc.onconnectionstatechange = null;
            pc.close();
            pc = null;
        }
        if (stream) stream.getTracks().forEach(track => track.stop());
        stream = null;
        pendingCandidates = [];
        incoming = Promise.resolve();
        outgoing = Promise.resolve();
        for (const id of ["call-local-video", "call-remote-video", "call-remote-audio"]) {
            const element = document.getElementById(id);
            if (element) element.srcObject = null;
        }
    }

    function failed(error) {
        if (error) console.error("Call media or signaling failed:", error.name || "Error");
        stop();
        dotnet.invokeMethodAsync("CallStateChanged", "failed").catch(() => {});
    }

    function send(data) {
        const current = generation;
        outgoing = outgoing.then(() => {
            if (current !== generation) return;
            return dotnet.invokeMethodAsync("SendSignal", JSON.stringify(data));
        }).catch(error => { if (current === generation) failed(error); });
        return outgoing;
    }

    async function prepare(video, iceServers) {
        stop();
        const current = generation;
        const captured = await navigator.mediaDevices.getUserMedia({ audio: true, video });
        if (current !== generation) {
            captured.getTracks().forEach(track => track.stop());
            return;
        }
        stream = captured;
        try {
            pc = new RTCPeerConnection({ iceServers });
            for (const track of stream.getTracks()) pc.addTrack(track, stream);
            document.getElementById("call-local-video").srcObject = stream;
            pc.onicecandidate = event => {
                if (event.candidate) send({ type: "candidate", candidate: event.candidate.toJSON() });
            };
            pc.ontrack = event => {
                const remote = event.streams[0];
                if (!remote) return;
                const audio = document.getElementById("call-remote-audio");
                const remoteVideo = document.getElementById("call-remote-video");
                if (audio.srcObject !== remote) audio.srcObject = remote;
                remoteVideo.muted = true;
                if (remoteVideo.srcObject !== remote) remoteVideo.srcObject = remote;
                audio.play().catch(error => {
                    if (current === generation && error.name !== "AbortError") failed(error);
                });
            };
            pc.onconnectionstatechange = () => {
                if (!pc || current !== generation) return;
                if (pc.connectionState === "connected")
                    dotnet.invokeMethodAsync("CallStateChanged", "connected").catch(failed);
                else if (pc.connectionState === "failed")
                    failed();
                else if (pc.connectionState === "disconnected")
                    setTimeout(() => {
                        if (current === generation && pc && pc.connectionState === "disconnected") failed();
                    }, 15000);
            };
            heartbeat = setInterval(async () => {
                try {
                    await Promise.race([
                        dotnet.invokeMethodAsync("CheckCall"),
                        new Promise((_, reject) => setTimeout(() => reject(new Error("Call signaling timed out")), 8000))
                    ]);
                } catch (error) { if (current === generation) failed(error); }
            }, 10000);
        } catch (error) {
            stop();
            throw error;
        }
    }

    async function offer() {
        const description = await pc.createOffer();
        await pc.setLocalDescription(description);
        await send({ type: "offer", sdp: pc.localDescription.sdp });
    }

    function receive(payload) {
        const current = generation;
        incoming = incoming.then(async () => {
            if (current !== generation || !pc) return;
            const data = JSON.parse(payload);
            if (data.type === "candidate") {
                if (!pc.remoteDescription) pendingCandidates.push(data.candidate);
                else await pc.addIceCandidate(data.candidate);
            } else if (data.type === "offer" || data.type === "answer") {
                await pc.setRemoteDescription({ type: data.type, sdp: data.sdp });
                for (const candidate of pendingCandidates) await pc.addIceCandidate(candidate);
                pendingCandidates = [];
                if (data.type === "offer") {
                    const answer = await pc.createAnswer();
                    await pc.setLocalDescription(answer);
                    await send({ type: "answer", sdp: pc.localDescription.sdp });
                }
            } else {
                throw new Error("Invalid call signal");
            }
        }).catch(error => { if (current === generation) failed(error); });
        return incoming;
    }

    window.addEventListener("pagehide", stop);
    return {
        initialize(reference) {
            dotnet = reference;
        },
        prepare,
        offer,
        receive,
        stop,
        setMuted(value) { if (stream) stream.getAudioTracks().forEach(track => track.enabled = !value); },
        setCameraOff(value) { if (stream) stream.getVideoTracks().forEach(track => track.enabled = !value); }
    };
})();
