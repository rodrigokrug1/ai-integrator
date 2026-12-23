// Avisa quando as IAs respondem: contador no título da aba, som, notificação do sistema e aviso dentro do portal.
// Preferências ficam no localStorage deste navegador.
window.iaNotify = (() => {
    const KEY = "iaNotify.settings";
    const supported = "Notification" in window;
    let unread = 0;
    let audio;

    const load = () => {
        try {
            return { enabled: true, sound: true, ...JSON.parse(localStorage.getItem(KEY) ?? "{}") };
        } catch {
            return { enabled: true, sound: true };
        }
    };
    const save = (settings) => {
        try { localStorage.setItem(KEY, JSON.stringify(settings)); } catch { /* modo privado: fica só nesta página */ }
    };
    const state = () => {
        const s = load();
        return { permission: supported ? Notification.permission : "unsupported", enabled: s.enabled, sound: s.sound };
    };

    // Você está olhando para o portal (aba visível e janela em foco)?
    const watching = () => document.visibilityState === "visible" && document.hasFocus();
    const currentChat = () => decodeURIComponent(location.pathname.match(/\/chat\/([^/]+)/)?.[1] ?? "");

    // Contador "(3)" no título. O Blazor troca o título ao navegar, então o prefixo é reaplicado.
    const PREFIX = /^\(\d+\) /;
    const applyTitle = () => {
        const base = document.title.replace(PREFIX, "");
        const wanted = unread > 0 ? `(${unread}) ${base}` : base;
        if (document.title !== wanted) document.title = wanted;
    };
    const clearUnread = () => {
        if (!watching()) return;
        unread = 0;
        applyTitle();
    };
    window.addEventListener("focus", clearUnread);
    document.addEventListener("visibilitychange", clearUnread);
    const observeTitle = () => {
        const title = document.querySelector("title");
        if (title) new MutationObserver(applyTitle).observe(title, { childList: true, characterData: true, subtree: true });
    };
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", observeTitle);
    else observeTitle();

    // Dois tons curtos, gerados na hora (sem arquivo de áudio).
    const beep = (problem) => {
        try {
            audio ??= new AudioContext();
            const notes = problem ? [440, 330] : [660, 880];
            notes.forEach((frequency, i) => {
                const start = audio.currentTime + i * 0.16;
                const osc = audio.createOscillator();
                const gain = audio.createGain();
                osc.type = "sine";
                osc.frequency.value = frequency;
                gain.gain.setValueAtTime(0.0001, start);
                gain.gain.exponentialRampToValueAtTime(0.25, start + 0.02);
                gain.gain.exponentialRampToValueAtTime(0.0001, start + 0.14);
                osc.connect(gain).connect(audio.destination);
                osc.start(start);
                osc.stop(start + 0.15);
            });
        } catch { /* sem áudio disponível */ }
    };

    const openChat = (chatId) => {
        window.focus();
        const url = `chat/${encodeURIComponent(chatId)}`;
        if (window.Blazor?.navigateTo) window.Blazor.navigateTo(url);
        else location.href = url;
    };

    // Aviso dentro do portal, para quando você está no portal mas em outro chat ou página.
    const toast = (title, body, chatId) => {
        document.querySelectorAll(".ia-toast").forEach((t) => t.remove());
        const el = document.createElement("button");
        el.className = "ia-toast";
        el.type = "button";
        const strong = document.createElement("strong");
        strong.textContent = title;
        const span = document.createElement("span");
        span.textContent = body;
        el.append(strong, span);
        el.addEventListener("click", () => { el.remove(); openChat(chatId); });
        document.body.append(el);
        setTimeout(() => el.remove(), 8000);
    };

    // Com várias abas do portal abertas, só uma toca o som e mostra o aviso.
    const claim = (id) => {
        try {
            if (localStorage.getItem("iaNotify.last") === id) return false;
            localStorage.setItem("iaNotify.last", id);
        } catch { /* sem localStorage: cada aba avisa */ }
        return true;
    };

    const describe = (n) => {
        if (n.speakers.length === 0) return n.problem ? "A rodada parou" : "Nenhuma IA respondeu nesta rodada";
        const names = n.speakers.length === 1
            ? n.speakers[0]
            : `${n.speakers.slice(0, -1).join(", ")} e ${n.speakers.at(-1)}`;
        const verb = n.speakers.length === 1 ? "respondeu" : "responderam";
        return n.problem ? `${names} ${verb}, mas a rodada parou` : `${names} ${verb}`;
    };

    return {
        state,

        toggleNotifications: async () => {
            const s = load();
            if (!supported) return state();
            if (Notification.permission === "default") {
                const result = await Notification.requestPermission();
                s.enabled = result === "granted";
            } else {
                s.enabled = !s.enabled;
            }
            save(s);
            return state();
        },

        toggleSound: () => {
            const s = load();
            s.sound = !s.sound;
            save(s);
            if (s.sound) beep(false);
            return state();
        },

        agentReplied: (chatId) => {
            if (watching() && currentChat() === chatId) return;
            unread++;
            applyTitle();
        },

        roundEnded: (n) => {
            // Já está olhando para este chat: a resposta está na tela.
            if (watching() && currentChat() === n.chatId) return;
            if (!claim(`${n.chatId}|${n.speakers.join(",")}|${n.preview}`)) return;

            const s = load();
            const title = describe(n);
            const body = n.preview ? `${n.chatTitle}: ${n.preview}` : n.chatTitle;
            if (s.sound) beep(n.problem);

            if (watching()) {
                toast(title, body, n.chatId);
                return;
            }
            if (supported && s.enabled && Notification.permission === "granted") {
                const notification = new Notification(title, { body, tag: `ia-${n.chatId}` });
                notification.onclick = () => { notification.close(); openChat(n.chatId); };
            }
        }
    };
})();
