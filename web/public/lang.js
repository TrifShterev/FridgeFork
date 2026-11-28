/* global document, location, localStorage */
// Runs in <head> before first paint (a same-origin file, so the CSP allows it without a hash).
// 1. Sets <html lang> from the /bg|/en|/fi URL prefix before React loads.
// 2. Marks browsers that had a session (the non-secret hint written by src/api/authToken.ts), so the prerendered landing page
//    is replaced by the first-paint skeleton instead of flashing the guest landing (see global.css).
(function () {
  var match = /^\/(bg|en|fi)(\/|$)/.exec(location.pathname);
  if (match) document.documentElement.lang = match[1];
  try {
    if (localStorage.getItem('ff.session-hint.v1') === '1') document.documentElement.classList.add('ffSession');
  } catch {
    // Storage blocked: treated as a guest.
  }
})();
