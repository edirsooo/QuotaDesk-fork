(() => {
  if (window !== top || location.pathname !== '/' || !['127.0.0.1','localhost'].includes(location.hostname) ||
      window.chrome?.webview || /\bElectron\//.test(navigator.userAgent)) return;
  const key = Symbol.for('quotadesk.office');
  const origin = location.origin;
  let render;
  async function poll() {
    if (window[key] && window[key] !== render) return;
    if (!render) {
      /*OFFICE*/(origin, 'PC', 'Mac');
      render = window[key];
    }
    let data = null;
    try {
      const response = await fetch('/api/qd-openbot', {
        mode:'same-origin', credentials:'omit', cache:'no-store', redirect:'error',
        headers: { 'X-QD-Office':'1' }, signal:AbortSignal.timeout(3500)
      });
      if (response.ok) data = await response.json();
    } catch { /* Losing the collector clears the optional room. */ }
    try { render?.([], null, data); } finally { setTimeout(poll, 5000); }
  }
  setTimeout(poll, 650);
})();
