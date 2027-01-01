// Puts data into a built page. Senn does the same in C#, and test/block.json holds both to the same text.

// Where the data goes: nothing stands between these two yet. A built page holds this once, whatever else is in it.
const opening = '<script type="application/json" id="files">';
const closing = '</script>';
export const place = `${opening}${closing}`;

// A browser ends the data at "</script>" wherever it finds it, also inside a name, and "<!--" changes what comes after it. A sign
// outside ASCII does not always arrive: Windows PowerShell reads what a server sends in an old code page. In a JSON text the code of
// a sign is the same sign.
const code = (half: string): string => `\\u${half.charCodeAt(0).toString(16).padStart(4, '0')}`;

// What JSON.stringify writes, and in it these signs and all from U+007F on as four hex digits, one of two halves as its two halves.
export const blockOf = (data: unknown): string => JSON.stringify(data).replace(/[<>&\u007f-\uffff]/g, code);

export const putData = (page: string, data: unknown): string => {
  const [before, after, ...more] = page.split(place);
  if (before === undefined || after === undefined || more.length > 0) {
    throw new Error('A page has to hold the place for the data once');
  }
  return `${before}${opening}${blockOf(data)}${closing}${after}`;
};
