const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const { runInNewContext } = require("node:vm");

const source = readFileSync(join(__dirname, "extension", "background.js"), "utf8");
const manifest = require("./extension/manifest.json");
const url = "https://fixture.invalid/question";
const tab = { active: true, id: 2, url };
const selection = "Which planet is closest to the Sun?\nA. Earth\nB. Mercury";

function fixture() {
  let handler;
  const calls = { reads: 0, injections: 0, native: [], statuses: [] };
  const state = { enabled: false, focused: true, visible: true, rangeCount: 1, selected: selection, redirect: false, editable: false };
  const context = {
    setTimeout: () => 1, clearTimeout: () => {},
    window: {
      location: { href: url },
      getSelection() {
        return {
          isCollapsed: !state.selected,
          rangeCount: state.rangeCount,
          toString() { calls.reads++; return state.selected; }
        };
      }
    },
    document: {
      get visibilityState() { return state.visible ? "visible" : "hidden"; },
      hasFocus: () => state.focused,
      activeElement: { matches: () => state.editable },
      get body() { assert.fail("Must not touch the page body or a neighboring/overlaid question"); }
    },
    browser: {
      action: { setTitle: async value => { calls.statuses.push(value.title); }, setBadgeText: async () => {} },
      storage: { local: { get: async () => ({ enabled: state.enabled }) } },
      commands: { onCommand: { addListener: listener => { handler = listener; } } },
      scripting: {
        async executeScript({ target, func, args }) {
          calls.injections++;
          assert.equal(target.tabId, tab.id);
          assert.equal(String(target.frameIds), "0");
          if (state.redirect) context.window.location.href = "https://fixture.invalid/other";
          const result = func(...args);
          if (state.optOutWhileReading) state.enabled = false;
          return [{ result }];
        }
      },
      runtime: {
        async sendNativeMessage(host, data) {
          calls.native.push([host, JSON.parse(JSON.stringify(data))]);
          if (state.failNative) throw Error("Do not show this internal error");
          await state.stall;
          return { accepted: true };
        }
      }
    }
  };
  runInNewContext(source, context);
  return { calls, state, run: (command = "answer-selection", target = tab) => handler(command, target) };
}

test("no host-wide permissions, persistent scripts, or automatic shortcut", () => {
  assert.deepEqual(manifest.permissions, ["activeTab", "scripting", "storage", "nativeMessaging"]);
  assert.equal(manifest.host_permissions, undefined);
  assert.equal(manifest.content_scripts, undefined);
  assert.equal(manifest.commands["answer-selection"].suggested_key, undefined);
});

test("neither startup, opt-in alone, unrelated commands, nor opt-out reads or sends", async () => {
  const { calls, state, run } = fixture();
  assert.equal(calls.injections, 0);
  await run();
  state.enabled = true;
  await run("unrelated");
  assert.equal(calls.injections, 0);
  assert.equal(calls.reads, 0);
  assert.deepEqual(calls.native, []);
});

test("one eligible command sends exactly the explicit selection, no URL or other data", async () => {
  const { calls, state, run } = fixture();
  state.enabled = true;
  await run();
  assert.equal(calls.reads, 1);
  assert.deepEqual(calls.native, [["app.nabyscape.zen_selection", { selection }]]);
});

test("private and non-web tabs never receive injected code", async () => {
  const { calls, state, run } = fixture();
  state.enabled = true;
  for (const target of [{ ...tab, incognito: true }, { ...tab, url: "about:config" }, { ...tab, active: false }])
    await run("answer-selection", target);
  assert.equal(calls.injections, 0);
  assert.deepEqual(calls.native, []);
});

test("hidden, unfocused, redirected, editable, empty and multiple ranges do not read text", async () => {
  for (const override of [{ visible: false }, { focused: false }, { redirect: true }, { editable: true }, { selected: "" }, { rangeCount: 2 }]) {
    const { calls, state, run } = fixture();
    Object.assign(state, { enabled: true }, override);
    await run();
    assert.equal(calls.injections, 1);
    assert.equal(calls.reads, 0);
    assert.deepEqual(calls.native, []);
  }
});

test("oversized selections and revocation before native handoff do not send", async () => {
  for (const override of [{ selected: "x".repeat(2501) }, { optOutWhileReading: true }]) {
    const { calls, state, run } = fixture();
    Object.assign(state, { enabled: true }, override);
    await run();
    assert.deepEqual(calls.native, []);
  }
});

test("concurrent commands are suppressed; native errors disclose no details", async () => {
  const { calls, state, run } = fixture();
  state.enabled = true;
  let release;
  state.stall = new Promise(resolve => { release = resolve; });
  const pending = run();
  await run();
  release();
  await pending;
  assert.equal(calls.native.length, 1);
  state.failNative = true;
  await run();
  assert.match(calls.statuses.at(-1), /^Selected-text answer unavailable/);
  assert.doesNotMatch(calls.statuses.at(-1), /internal error/);
});
