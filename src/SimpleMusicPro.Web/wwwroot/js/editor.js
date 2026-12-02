// The little the C# side cannot do itself: the mouse's place on a page, keys (some kept from the browser),
// Ctrl + wheel for the zoom, saving a file as a download, and a word before leaving with unsaved changes.
// Nothing here talks to any server.
window.smp = (() => {
    let editor = null;          // the C# editor (a DotNetObjectReference)
    let dirty = false;
    let pending = null;         // the last mouse move, sent once per frame

    function pageAt(target) {
        const page = target.closest ? target.closest('.page') : null;
        return page ? { page, index: parseInt(page.dataset.page, 10) } : null;
    }

    function place(e, page) {
        const r = page.getBoundingClientRect();
        return [e.clientX - r.left, e.clientY - r.top];
    }

    // Shapes, editing boxes, the chord list and the menu answer their own clicks.
    function own(target) {
        return target.closest && target.closest('.shape, .editbox, .popup, .menu');
    }

    function start(dotnet) {
        editor = dotnet;
        document.addEventListener('mousemove', e => {
            const at = pageAt(e.target);
            if (!at) return;
            const [x, y] = place(e, at.page);
            const first = pending === null;
            pending = [at.index, x, y];
            if (first) requestAnimationFrame(() => {
                const p = pending;
                pending = null;
                if (p) editor.invokeMethod('PageMouse', p[0], p[1], p[2], 'move');
            });
        });
        document.addEventListener('mouseover', e => {
            // Leaving a page for somewhere that is not a page.
            if (!pageAt(e.target) && !own(e.target) && e.relatedTarget && pageAt(e.relatedTarget)) editor.invokeMethod('PageMouse', -1, 0, 0, 'leave');
        });
        document.addEventListener('mousedown', e => {
            if (e.button !== 0) return;
            if (!own(e.target)) editor.invokeMethod('CloseFloating');
            const at = pageAt(e.target);
            if (!at || own(e.target)) return;
            const [x, y] = place(e, at.page);
            editor.invokeMethod('PageMouse', at.index, x, y, 'down');
        });
        document.addEventListener('contextmenu', e => {
            const at = pageAt(e.target);
            if (!at || own(e.target)) return;
            e.preventDefault();
            const [x, y] = place(e, at.page);
            editor.invokeMethod('PageMouse', at.index, x, y, 'right');
        });
        document.addEventListener('keydown', e => {
            const t = e.target;
            const box = t && t.id ? t.id : '';
            const typing = t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT');
            if (editor.invokeMethod('Key', e.key, e.ctrlKey || e.metaKey, e.shiftKey, box, typing)) e.preventDefault();
        });
        document.addEventListener('wheel', e => {
            if (!(e.ctrlKey || e.metaKey) || !e.target.closest('.preview')) return;
            e.preventDefault();
            editor.invokeMethod('Zoom', e.deltaY < 0 ? 1 : -1);
        }, { passive: false });
        window.addEventListener('beforeunload', e => {
            if (dirty) { e.preventDefault(); e.returnValue = ''; }
        });
    }

    return {
        start,
        setDirty: d => { dirty = d; },
        setTitle: t => { document.title = t; },
        width: selector => { const el = document.querySelector(selector); return el ? el.clientWidth : 0; },
        click: id => { const el = document.getElementById(id); if (el) { el.value = ''; el.click(); } },
        focus: id => { const el = document.getElementById(id); if (el) { el.focus(); if (el.select) el.select(); } },
        confirm: text => window.confirm(text),
        download: (name, type, bytes) => {
            const url = URL.createObjectURL(new Blob([bytes], { type }));
            const a = document.createElement('a');
            a.href = url;
            a.download = name;
            document.body.appendChild(a);
            a.click();
            a.remove();
            setTimeout(() => URL.revokeObjectURL(url), 1000);
        },
    };
})();
