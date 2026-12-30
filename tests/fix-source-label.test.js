const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('each fix names the source it comes from', () => {
  const script = fs.readFileSync(path.join(__dirname, '../frontend/luatools-bpm.js'), 'utf8');
  const marker = '  var api = {';
  assert.equal(script.split(marker).length, 2);
  const window = {};
  const document = { readyState: 'loading', body: {}, addEventListener() {}, querySelectorAll: () => [] };
  vm.runInNewContext(script.replace(marker, `window.title = fixPickerTitle;\n${marker}`),
    { window, document, navigator: { language: 'en' }, setTimeout, clearTimeout, setInterval, clearInterval, console });

  const tags = [{ name: 'Online Fix' }];
  assert.equal(window.title({ id: 'onlinefix:Game/Game_Fix.rar', provider: 'onlinefix', title: 'Game_Fix', tags }),
    'Online-Fix.me \u00b7 Online Fix \u2014 Game_Fix');
  assert.match(window.title({ id: 'online-fix:0bf1', provider: 'luatools', title: '1', tags }), /^LuaTools Fix/);
  assert.match(window.title({ id: 'ryuu:a.zip', provider: 'ryuu', title: 'a', tags }), /^Ryuu's Manifest Fix/);
});
