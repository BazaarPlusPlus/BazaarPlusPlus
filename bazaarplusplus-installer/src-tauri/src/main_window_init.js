(function (generation, restoreState) {
  if (window !== window.top) return;
  window.__BPP_WINDOW_GENERATION__ = generation;
  const marker = '__bpp_tray_restore_consumed_' + generation;
  let consumed = false;
  try {
    consumed = window.sessionStorage.getItem(marker) === '1';
    if (!consumed) window.sessionStorage.setItem(marker, '1');
  } catch {
    consumed = window.name === marker;
    if (!consumed) window.name = marker;
  }
  if (!consumed) {
    window.__BPP_RESTORE_STATE__ = restoreState;
  }
})(/*__BPP_GEN__*/ 0, /*__BPP_STATE__*/ null);
