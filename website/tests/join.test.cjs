const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const vm = require("node:vm");

test("skip link focuses the main content without losing the invite", () => {
  const handlers = {};
  const elements = Object.fromEntries(
    ["invite-code", "copy-status", "invalid-invite", "invite", "copy-code", "main", "skip"].map(id => [
      id,
      { addEventListener: (event, handler) => { handlers[`${id}:${event}`] = handler; } }
    ])
  );
  elements.main.focus = () => { elements.main.focused = true; };
  const location = { hash: "#code=ABCDEFGH" };
  const document = {
    getElementById: id => elements[id],
    querySelector: () => elements.skip
  };
  const window = { addEventListener: (event, handler) => { handlers[event] = handler; } };
  vm.runInNewContext(readFileSync(join(__dirname, "../join/join.js"), "utf8"), { document, window, location });

  let prevented = false;
  handlers["skip:click"]({ preventDefault: () => { prevented = true; } });
  assert.equal(prevented, true);
  assert.equal(elements.main.focused, true);
  assert.equal(location.hash, "#code=ABCDEFGH");
  assert.equal(elements["invite-code"].value, "ABCDEFGH");
  assert.equal(elements.invite.hidden, false);

  location.hash = "#code=INVALID0";
  handlers.hashchange();
  assert.equal(elements.invite.hidden, true);
  assert.equal(elements["invite-code"].value, "");
});
