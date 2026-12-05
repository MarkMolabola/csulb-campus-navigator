// Pan / zoom / pinch for the campus SVG map.
// Runs entirely in the browser (no server round-trip per mouse move) by editing the SVG viewBox.
// Blazor renders the initial viewBox once and never changes it, so the two never fight.
//
// It also publishes two CSS custom properties on the <svg>:
//   --u   map units (metres) per screen pixel
//   --bs  walkway band thickness factor (0.35 .. 1)
//   --ms  marker scale: markers/labels are drawn in "screen pixels" and multiplied by this,
//         so they stay readable at every zoom level (slightly smaller when zoomed far out)
// and data-zoom="near|far" so CSS can show all labels only when zoomed in.

const views = new WeakMap();

export function init(svg, minX, minY, width, height) {
    const st = { svg, full: { x: minX, y: minY, w: width, h: height }, vb: { x: minX, y: minY, w: width, h: height },
                 pointers: new Map(), dragged: false, last: null, pinch: null };
    views.set(svg, st);

    const apply = () => {
        const { x, y, w, h } = st.vb;
        svg.setAttribute("viewBox", `${x} ${y} ${w} ${h}`);
        const r = svg.getBoundingClientRect();
        if (!r.width || !r.height) return;
        const u = Math.max(w / r.width, h / r.height);   // preserveAspectRatio = meet
        const s = Math.min(1, Math.max(0.6, 0.9 - 0.2 * Math.log2(u)));
        svg.style.setProperty("--u", u.toFixed(4));
        svg.style.setProperty("--ms", (u * s).toFixed(4));
        // walkway band thickness factor: thinner when zoomed far out so the map stays readable
        svg.style.setProperty("--bs", Math.min(1, Math.max(0.35, 1.15 - 0.3 * Math.log2(u))).toFixed(3));
        svg.dataset.zoom = u < 1.25 ? "near" : "far";
    };
    st.apply = apply;

    // screen px -> map units
    const toMap = (cx, cy) => {
        const r = svg.getBoundingClientRect();
        const u = Math.max(st.vb.w / r.width, st.vb.h / r.height);
        const ox = st.vb.x - (r.width * u - st.vb.w) / 2;     // account for letterboxing
        const oy = st.vb.y - (r.height * u - st.vb.h) / 2;
        return { x: ox + (cx - r.left) * u, y: oy + (cy - r.top) * u, u };
    };

    const zoomAt = (cx, cy, factor) => {
        const r = svg.getBoundingClientRect();
        const curU = Math.max(st.vb.w / r.width, st.vb.h / r.height);
        const fullU = Math.max(st.full.w / r.width, st.full.h / r.height);
        const newU = Math.min(fullU * 1.6, Math.max(0.12, curU / factor));
        factor = curU / newU;
        const p = toMap(cx, cy);
        st.vb.x = p.x - (p.x - st.vb.x) / factor;
        st.vb.y = p.y - (p.y - st.vb.y) / factor;
        st.vb.w /= factor;
        st.vb.h /= factor;
        apply();
    };
    st.zoomAt = zoomAt;

    svg.addEventListener("wheel", e => {
        e.preventDefault();
        zoomAt(e.clientX, e.clientY, Math.exp(-e.deltaY * (e.deltaMode === 1 ? 0.05 : 0.0018)));
    }, { passive: false });

    svg.addEventListener("pointerdown", e => {
        st.pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
        st.dragged = false;
        st.start = { x: e.clientX, y: e.clientY };
        if (st.pointers.size === 2) {
            const [a, b] = [...st.pointers.values()];
            st.pinch = { d: Math.hypot(a.x - b.x, a.y - b.y) };
        }
    });

    svg.addEventListener("pointermove", e => {
        if (!st.pointers.has(e.pointerId)) return;
        const prev = st.pointers.get(e.pointerId);
        st.pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
        if (Math.hypot(e.clientX - st.start.x, e.clientY - st.start.y) > 5 && !st.dragged) {
            st.dragged = true;
            svg.setPointerCapture?.(e.pointerId);
            svg.dataset.panning = "1";
        }
        if (!st.dragged) return;
        if (st.pointers.size === 1) {
            const r = svg.getBoundingClientRect();
            const u = Math.max(st.vb.w / r.width, st.vb.h / r.height);
            st.vb.x -= (e.clientX - prev.x) * u;
            st.vb.y -= (e.clientY - prev.y) * u;
            apply();
        } else if (st.pointers.size === 2 && st.pinch) {
            const [a, b] = [...st.pointers.values()];
            const d = Math.hypot(a.x - b.x, a.y - b.y);
            if (d > 0 && st.pinch.d > 0) zoomAt((a.x + b.x) / 2, (a.y + b.y) / 2, d / st.pinch.d);
            st.pinch.d = d;
        }
    });

    const end = e => {
        st.pointers.delete(e.pointerId);
        if (st.pointers.size < 2) st.pinch = null;
        if (st.pointers.size === 0) delete svg.dataset.panning;
    };
    svg.addEventListener("pointerup", end);
    svg.addEventListener("pointercancel", end);

    // A drag must not also count as a click on a path or building.
    svg.addEventListener("click", e => {
        if (st.dragged) { e.stopPropagation(); e.preventDefault(); st.dragged = false; }
    }, true);

    new ResizeObserver(apply).observe(svg);
    apply();
}

export function zoomBy(svg, factor) {
    const st = views.get(svg);
    if (!st) return;
    const r = svg.getBoundingClientRect();
    st.zoomAt(r.left + r.width / 2, r.top + r.height / 2, factor);
}

export function fitAll(svg) {
    const st = views.get(svg);
    if (!st) return;
    st.vb = { ...st.full };
    st.apply();
}

/** Smoothly frames a rectangle (map units), e.g. the current route. */
export function fitBounds(svg, minX, minY, maxX, maxY, pad) {
    const st = views.get(svg);
    if (!st) return;
    const target = { x: minX - pad, y: minY - pad, w: maxX - minX + 2 * pad, h: maxY - minY + 2 * pad };
    const from = { ...st.vb };
    const t0 = performance.now(), dur = 450;
    const step = now => {
        const t = Math.min(1, (now - t0) / dur), k = 1 - Math.pow(1 - t, 3);
        st.vb = { x: from.x + (target.x - from.x) * k, y: from.y + (target.y - from.y) * k,
                  w: from.w + (target.w - from.w) * k, h: from.h + (target.h - from.h) * k };
        st.apply();
        if (t < 1) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
}
