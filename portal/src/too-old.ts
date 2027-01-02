// A script of its own, before the style and the big one, for two cases in which that one does not run. Without it the page would be
// empty, and look as if Senn had found nothing. The browser can be too old for it, so this is in the oldest JavaScript there is. Or
// the file ends too early: a script without its end is not run, and nobody is told. build.ts puts the sentences in, from words.ts.
declare var tooOld: string;
declare var cutOff: string;

document.documentElement.className = 'has-script';

function sayWhenEmpty(text: string) {
  // When the file ends in the style, there is no <main>, and the browser makes an empty body.
  var page = document.getElementById('page');
  var withoutPage = !page;
  if (!page) {
    page = document.body;
  }
  var first = page && page.firstElementChild;
  // Whatever goes wrong once something is drawn is not for these sentences.
  if (page && (withoutPage || !first || first.nodeName === 'NOSCRIPT' || first.className === 'preview')) {
    var sentence = document.createElement('p');
    sentence.textContent = text;
    page.textContent = '';
    page.appendChild(sentence);
  }
}

addEventListener('error', function () { sayWhenEmpty(tooOld); });
// The browser has read all there is, however slowly it came. In a whole file the big script has run by now and has drawn something.
document.addEventListener('DOMContentLoaded', function () { sayWhenEmpty(cutOff); });
