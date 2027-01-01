const assert = require("assert");
const fs = require("fs");
const path = require("path");
const test = require("node:test");
const vm = require("vm");

const source = fs.readFileSync(
  path.join(__dirname, "../src/LuaToolsGui/Services/CefInjectorService.cs"),
  "utf8",
);

// The script that takes the waiting requests, as the C# literals spell it.
function takePendingScript() {
  const block = /const string TakePendingScript =([\s\S]*?);\r?\n\r?\n/.exec(source)[1];
  return block.match(/"(?:[^"\\]|\\.)*"/g).map((s) => JSON.parse(s)).join("");
}

function take(protocol, hostname) {
  const window = {
    location: { protocol, hostname },
    Millennium: { _pending: { a: { method: "DeleteLuaToolsForApp", args: { appid: 1 } } } },
  };
  return JSON.parse(vm.runInNewContext(takePendingScript(), { window }));
}

test("a site the tab moved to cannot queue requests", () => {
  assert.deepStrictEqual(take("https:", "evil.example"), []);
  assert.deepStrictEqual(take("https:", "steamloopback.host.evil.example"), []);
});

test("the store and Steam's own windows are still answered", () => {
  assert.strictEqual(take("https:", "store.steampowered.com").length, 1);
  assert.strictEqual(take("about:", "").length, 1);
  // What the library and Big Picture windows really report, although the target list says about:blank.
  assert.strictEqual(take("https:", "steamloopback.host").length, 1);
});
