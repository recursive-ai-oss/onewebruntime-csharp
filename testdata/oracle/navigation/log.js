// Appends one line per observation to sessionStorage, which survives same-origin navigation, so the order across documents can be read back.
function owrNav(line) { sessionStorage.setItem('log', (sessionStorage.getItem('log') || '') + line + '\n'); }
function owrNavWatch(tag) {
  for (const t of ['beforeunload', 'pagehide', 'unload', 'pageshow', 'load', 'DOMContentLoaded', 'popstate', 'hashchange', 'visibilitychange']) {
    window.addEventListener(t, (e) => owrNav(tag + ' ' + t + ' persisted=' + e.persisted + ' state=' + document.readyState + ' vis=' + document.visibilityState), t === 'load' ? false : false);
  }
  owrNav(tag + ' script history.length=' + history.length);
}
