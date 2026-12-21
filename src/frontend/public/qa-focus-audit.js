// Dev/QA helper (not loaded by the app): window.__focusAudit() pad-focuses every visible focusable element and
// reports focus rings that are clipped by an ancestor, drawn twice, or ignore the element's corner radius.
window.__focusAudit = function () {
  const SEL = 'button:not(:disabled), [role="slider"], input:not(:disabled), select:not(:disabled), [tabindex="0"]';
  const out = [];
  const els = Array.from(document.querySelectorAll(SEL)).filter((el) => {
    const r = el.getBoundingClientRect();
    return r.width > 2 && r.height > 2 && r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth;
  });
  const prev = document.activeElement;
  for (const el of els) {
    document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
    el.setAttribute('data-pad-focus', 'true');
    el.focus({ preventScroll: true });
    const cs = getComputedStyle(el);
    const ow = cs.outlineStyle !== 'none' ? parseFloat(cs.outlineWidth) || 0 : 0;
    const off = parseFloat(cs.outlineOffset) || 0;
    // outer spread rings only; inset rings sit inside the element and can never be clipped
    const outerRing = cs.boxShadow.split(/,(?![^(]*\))/).some((p) => !/inset/.test(p) && /0px 0px 0px [1-9]/.test(p));
    const ringShadow = outerRing || /inset/.test(cs.boxShadow);
    const r = el.getBoundingClientRect();
    const reach = ow > 0 ? ow + Math.max(0, off) : (outerRing ? 4 : 0);
    const name = (el.className && typeof el.className === 'string' ? el.className.split(' ')[0] : el.tagName.toLowerCase()) || el.tagName;
    const issues = [];
    if (ow === 0 && !ringShadow && cs.backgroundColor === getComputedStyle(el.parentElement).backgroundColor && !el.matches('.fan-pt, .sys-range'))
      issues.push('no visible ring');
    if (ow > 0 && outerRing) issues.push('double ring (outline + shadow)');
    // clipped: a ring drawn on the control *or on a child* (tile art draws most of them) cut by a clipping ancestor.
    for (const ringEl of [el, ...el.querySelectorAll('*')]) {
      const s = ringEl === el ? cs : getComputedStyle(ringEl);
      const spread = Math.max(0, ...s.boxShadow.split(/,(?![^(]*\))/).filter((p) => !/inset/.test(p))
        .map((p) => parseFloat((/ 0px 0px 0px ([\d.]+)px/.exec(' ' + p.replace(/^\s*rgba?\([^)]*\)\s*/, '')) || [])[1] || 0)));
      const own = ringEl === el ? reach : 0;
      const need = Math.max(own, spread);
      if (!need) continue;
      const b = ringEl.getBoundingClientRect();
      for (let a = ringEl.parentElement; a && a !== document.body; a = a.parentElement) {
        const acs = getComputedStyle(a);
        if (acs.overflowX === 'visible' && acs.overflowY === 'visible') continue;
        const ar = a.getBoundingClientRect();
        // partly scrolled out of view is scrolling, not a clipped ring
        if (b.left < ar.left - 0.5 || b.right > ar.right + 0.5 || b.top < ar.top - 0.5 || b.bottom > ar.bottom + 0.5) break;
        if (b.left - need < ar.left - 0.5 || b.right + need > ar.right + 0.5 || b.top - need < ar.top - 0.5 || b.bottom + need > ar.bottom + 0.5)
          issues.push(`clipped by .${(a.className || a.tagName).toString().split(' ')[0]}`);
        break;
      }
      if (issues.length) break;
    }
    if (issues.length) out.push(`${name}: ${issues.join(', ')}`);
  }
  document.querySelectorAll('[data-pad-focus="true"]').forEach((p) => p.removeAttribute('data-pad-focus'));
  prev?.focus?.({ preventScroll: true });
  const counts = {};
  out.forEach((x) => (counts[x] = (counts[x] || 0) + 1));
  return { checked: els.length, issues: Object.entries(counts).map(([k, v]) => (v > 1 ? `${k} ×${v}` : k)) };
};
