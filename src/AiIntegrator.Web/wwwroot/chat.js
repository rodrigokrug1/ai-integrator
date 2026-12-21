// Pequenos ajustes de interface que o Blazor não cobre sozinho.
window.iaChat = {
    scrollToBottom: (element) => {
        if (element) element.scrollTop = element.scrollHeight;
    },
    // Enter envia, Shift+Enter quebra linha. Colar ou arrastar arquivos no compositor vira anexo.
    bindComposer: (textareaId, buttonId, fileInputId, areaId) => {
        const textarea = document.getElementById(textareaId);
        const button = document.getElementById(buttonId);
        const fileInput = document.getElementById(fileInputId);
        const area = document.getElementById(areaId);
        if (!textarea || !button || textarea.dataset.bound) return;
        textarea.dataset.bound = "1";

        // Entrega os arquivos ao InputFile do Blazor, como se tivessem sido escolhidos no botão.
        const attach = (files) => {
            if (!fileInput || !files || files.length === 0) return;
            const transfer = new DataTransfer();
            for (const file of files) {
                // Imagens coladas chegam como "image.png"; dá um nome que não colide.
                const named = file.name === "image.png"
                    ? new File([file], `colado-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, "-")}.png`, { type: file.type })
                    : file;
                transfer.items.add(named);
            }
            fileInput.files = transfer.files;
            fileInput.dispatchEvent(new Event("change", { bubbles: true }));
        };

        textarea.addEventListener("paste", (e) => {
            const files = [...(e.clipboardData?.files ?? [])];
            if (files.length > 0) {
                e.preventDefault();
                attach(files);
            }
        });
        if (area) {
            area.addEventListener("dragover", (e) => { e.preventDefault(); area.classList.add("dragging"); });
            area.addEventListener("dragleave", () => area.classList.remove("dragging"));
            area.addEventListener("drop", (e) => {
                e.preventDefault();
                area.classList.remove("dragging");
                attach([...(e.dataTransfer?.files ?? [])]);
            });
        }
        textarea.addEventListener("keydown", (e) => {
            if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
                e.preventDefault();
                textarea.dispatchEvent(new Event("input", { bubbles: true }));
                button.click();
            }
        });
    }
};

// Links das falas abrem em outra aba.
document.addEventListener("click", (e) => {
    const link = e.target.closest(".md a[href^='http']");
    if (link) link.setAttribute("target", "_blank"), link.setAttribute("rel", "noopener noreferrer");
}, true);
