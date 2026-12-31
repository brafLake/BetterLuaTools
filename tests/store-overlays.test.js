const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../frontend/luatools.js'), 'utf8').replace(/\r\n/g, '\n');
const start = source.indexOf('  function topmostOverlay(');
const code = source.slice(start, source.indexOf('\n  }\n', start) + 5);
function top(found) {
  const context = { document: { querySelectorAll: () => found }, parseInt };
  vm.runInNewContext(code + '\nresult = topmostOverlay([".a"]);', context);
  return context.result && context.result.name;
}
const box = (name, zIndex, width = 10) => ({ name, style: { zIndex }, getBoundingClientRect: () => ({ width, height: width }) });

test('the overlay in front is the one closed, whatever order they were opened in', () => {
  assert.equal(top([box('confirm', '100001'), box('popup', '99999')]), 'confirm');
  assert.equal(top([box('alert', '99999'), box('popup', '99999')]), 'popup');
  assert.equal(top([box('popup', '99999'), box('hidden', '100001', 0)]), 'popup');
  assert.equal(top([]), null);
});
test('every language describes the mouse mode of Big Picture', () => {
  for (const line of source.split('\n')) {
    const m = line.match(/^\s*"([\w-]+)": ("\{.*\}"),?\s*$/);
    if (!m) continue;
    const tip = JSON.parse(JSON.parse(m[2]))['bigpicture.mouseTip'];
    if (tip) assert.doesNotMatch(tip, /SteamDB/, m[1]);
  }
});
