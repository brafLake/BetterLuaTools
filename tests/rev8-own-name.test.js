// Without its translations the store button said "Add via LuaTools", the name of the original program.
const test = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const path = require("node:path");

const src = fs.readFileSync(path.join(__dirname, "..", "frontend", "luatools.js"), "utf8");
const body = /function lt\(text\) \{[\s\S]*?\n  \}/.exec(src)[0];
const make = (strings) => new Function("t", body + "; return lt;")((key, fallback) => strings[key] ?? fallback);

test("a text without a translation says our name", () => {
  const lt = make({});
  assert.equal(lt("Add via LuaTools"), "Add via BetterLuaTools");
  assert.equal(lt("BetterLuaTools didn't answer."), "BetterLuaTools didn't answer.");
  assert.equal(lt("Cancel"), "Cancel");
});

test("a translation is used as it is", () => {
  assert.equal(make({ "Add via LuaTools": "Adicionar via BetterLuaTools" })("Add via LuaTools"), "Adicionar via BetterLuaTools");
});
