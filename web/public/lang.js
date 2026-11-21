/* global document, location */
// Sets <html lang> from the /bg|/en|/fi URL prefix before React loads (a same-origin file, so the CSP allows it).
(function () {
  var match = /^\/(bg|en|fi)(\/|$)/.exec(location.pathname);
  if (match) document.documentElement.lang = match[1];
})();
