const assert = require("assert");
const fs = require("fs");
const path = require("path");
const test = require("node:test");
const vm = require("vm");

const source = fs.readFileSync(
  path.join(__dirname, "../src/LuaToolsGui/Services/CefInjectorService.cs"),
  "utf8",
);
const polyfill = /private string BuildInlinePolyfill\(\)\s*\{\s*return @"([\s\S]*?)";\r?\n/.exec(source)[1];

// One page of the tab: each navigation starts the script again in an empty window.
function openPage() {
  const window = {};
  vm.runInNewContext(polyfill, { window, setTimeout: () => 0, clearTimeout: () => {}, Promise, Date, Math, Error });
  return window.Millennium;
}

test("a late answer for the previous page does not settle a request of the next one", async () => {
  const before = openPage();
  before.callServerMethod("luatools", "GetNewDlc", { appid: 1 });
  const [oldId] = Object.keys(before._pending);

  const after = openPage();
  let answer = "none";
  after.callServerMethod("luatools", "GetNewDlc", { appid: 2 }).then((v) => (answer = v));
  after.__ltDeliver(oldId, { v: "DLC of game 1" });
  await new Promise((resolve) => setImmediate(resolve));

  assert.strictEqual(answer, "none");
  after.__ltDeliver(Object.keys(after._pending)[0], { v: "DLC of game 2" });
  await new Promise((resolve) => setImmediate(resolve));
  assert.strictEqual(answer, "DLC of game 2");
});
