// Tests for the terminal page: `node --test tests/NetKitty.Tests/Terminal/js`.
// PageScriptTests.cs runs them from `scripts/test.sh` when node is installed.
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const assets = path.resolve(__dirname, "../../../../src/NetKitty.App/Assets/Terminal");
const core = require(path.join(assets, "terminal-core.js"));

test("base64 output decodes to the exact bytes", () => {
  const bytes = core.base64ToBytes(Buffer.from([0, 0x1b, 0x5b, 0xff, 0xe2, 0x94, 0x80]).toString("base64"));
  assert.deepEqual(Array.from(bytes), [0, 0x1b, 0x5b, 0xff, 0xe2, 0x94, 0x80]);
  assert.equal(core.base64ToBytes("").length, 0);
});

test("binary mouse reports go back as base64 bytes", () => {
  const text = "\x1b[M" + String.fromCharCode(32, 200, 255);
  const encoded = core.binaryStringToBase64(text);
  assert.deepEqual(Array.from(Buffer.from(encoded, "base64")), [0x1b, 0x5b, 0x4d, 32, 200, 255]);
});

test("settings become xterm options, ignoring nonsense", () => {
  const options = core.xtermOptions({
    fontFamily: "'Consolas', monospace", fontSize: 15, cursorStyle: "bar", cursorBlink: false,
    scrollback: 5000.7, boldIsBright: true, theme: { background: "#000000" }, readOnly: true,
  });
  assert.deepEqual(options, {
    fontFamily: "'Consolas', monospace", fontSize: 15, cursorStyle: "bar", cursorBlink: false,
    scrollback: 5000, drawBoldTextInBrightColors: true, theme: { background: "#000000" }, disableStdin: true,
  });
  assert.deepEqual(core.xtermOptions({ fontSize: 500, cursorStyle: "beam", scrollback: -1 }), {});
  assert.deepEqual(core.xtermOptions(null), {});
});

const key = (code, mods = {}, keyName) => ({
  code, key: keyName ?? (code.startsWith("Key") ? code.slice(3).toLowerCase() : code), type: "keydown",
  ctrlKey: !!mods.ctrl, shiftKey: !!mods.shift, altKey: !!mods.alt, metaKey: false,
});

test("Ctrl+C and the other control keys stay with the shell", () => {
  for (const letter of "cdzlrawkbsfjeu") {
    assert.equal(core.shortcutFor(key("Key" + letter.toUpperCase(), { ctrl: true })), null, "Ctrl+" + letter);
  }
  assert.equal(core.shortcutFor(key("KeyA")), null);
  assert.equal(core.shortcutFor(key("Enter", {}, "Enter")), null);
});

test("Ctrl+Shift letters are the app's, as in Windows Terminal", () => {
  assert.equal(core.shortcutFor(key("KeyC", { ctrl: true, shift: true })), "copy");
  assert.equal(core.shortcutFor(key("KeyV", { ctrl: true, shift: true })), "paste");
  assert.equal(core.shortcutFor(key("KeyF", { ctrl: true, shift: true })), "find");
  assert.equal(core.shortcutFor(key("KeyB", { ctrl: true, shift: true })), "broadcast");
  assert.equal(core.shortcutFor(key("KeyS", { ctrl: true, shift: true })), "save-workspace");
  assert.equal(core.shortcutFor(key("KeyW", { ctrl: true, shift: true })), "close-tab");
  assert.equal(core.shortcutFor(key("Enter", { ctrl: true, shift: true }, "Enter")), "maximize-pane");
  assert.equal(core.shortcutFor(key("Insert", { shift: true }, "Insert")), "paste");
  assert.equal(core.shortcutFor(key("Insert", { ctrl: true }, "Insert")), "copy");
});

test("Ctrl mode takes the Mac's Command letters, but never Ctrl+C", () => {
  assert.equal(core.shortcutFor(key("KeyF", { ctrl: true }), "ctrl"), "find");
  assert.equal(core.shortcutFor(key("KeyB", { ctrl: true }), "ctrl"), "broadcast");
  assert.equal(core.shortcutFor(key("KeyS", { ctrl: true }), "ctrl"), "save-workspace");
  assert.equal(core.shortcutFor(key("KeyC", { ctrl: true }), "ctrl"), null);
  assert.equal(core.shortcutFor(key("KeyD", { ctrl: true }), "ctrl"), "split-right");
});

test("tabs, fonts and pane focus", () => {
  assert.equal(core.shortcutFor(key("KeyT", { ctrl: true })), "new-tab");
  assert.equal(core.shortcutFor(key("Digit3", { ctrl: true }, "3")), "tab-3");
  assert.equal(core.shortcutFor(key("Digit0", { ctrl: true }, "0")), "font-reset");
  assert.equal(core.shortcutFor(key("Equal", { ctrl: true }, "=")), "font-bigger");
  assert.equal(core.shortcutFor(key("Minus", { ctrl: true }, "-")), "font-smaller");
  assert.equal(core.shortcutFor(key("Tab", { ctrl: true }, "Tab")), "next-tab");
  assert.equal(core.shortcutFor(key("Tab", { ctrl: true, shift: true }, "Tab")), "previous-tab");
  assert.equal(core.shortcutFor(key("ArrowLeft", { ctrl: true, alt: true }, "ArrowLeft")), "focus-left");
  assert.equal(core.shortcutFor(key("ArrowDown", { ctrl: true, alt: true }, "ArrowDown")), "focus-down");
  assert.equal(core.shortcutFor(key("KeyD", { ctrl: true, alt: true, shift: true })), "split-down");
});

test("AltGr characters are typed, not taken", () => {
  // AltGr+Q is @ on a German layout; Windows reports Ctrl+Alt.
  assert.equal(core.shortcutFor(key("KeyQ", { ctrl: true, alt: true }, "@")), null);
  assert.equal(core.shortcutFor(key("Digit7", { ctrl: true, alt: true }, "{")), null);
});

test("right click copies a selection, else pastes", () => {
  assert.equal(core.rightClickAction("copyorpaste", true), "copy");
  assert.equal(core.rightClickAction("copyorpaste", false), "paste");
  assert.equal(core.rightClickAction("paste", true), "paste");
  assert.equal(core.rightClickAction("menu", false), "menu");
});

test("acks come in batches, and when the queue drains", () => {
  const acks = new core.AckCounter(100);
  assert.equal(acks.parsed(40, false), 0);
  assert.equal(acks.parsed(70, false), 110);
  assert.equal(acks.parsed(5, false), 0);
  assert.equal(acks.parsed(1, true), 6);
  assert.equal(acks.parsed(0, true), 0);
});

test("buffer tail drops trailing blank lines and spaces", () => {
  const lines = ["one  ", "two", "", "three", "", ""];
  assert.equal(core.tailText((i) => lines[i], lines.length, 10), "one\ntwo\n\nthree");
  assert.equal(core.tailText((i) => lines[i], lines.length, 3), "three");
  assert.equal(core.lineBeforeCursor("$ git sta    ", 9), "$ git sta");
});

test("malformed messages are dropped", () => {
  assert.equal(core.parseMessage("{"), null);
  assert.equal(core.parseMessage({ type: "rm -rf" }), null);
  assert.equal(core.parseMessage({ type: "output", data: 5 }), null);
  assert.equal(core.parseMessage({ type: "resizeTo", cols: 0, rows: 5 }), null);
  assert.deepEqual(core.parseMessage('{"type":"output","data":"AA=="}'), { type: "output", data: "AA==" });
});

// ---- The page itself, against fakes of xterm.js, WebView2 and the DOM -------------------

function loadPage() {
  const posted = [];
  const listeners = {};
  const hostListeners = {};
  const written = [];
  let lastTerminal = null;
  class FakeTerminal {
    constructor(options) {
      this.options = Object.assign({}, options);
      this.cols = 80; this.rows = 24; this.unicode = {}; this.handlers = {};
      this.selection = ""; this.textarea = { addEventListener() {} };
      this.buffer = { active: { length: 2, baseY: 0, cursorY: 1, cursorX: 4, getLine: (i) => ({ translateToString: () => ["hello", "$ ls"][i] }) } };
      lastTerminal = this;
    }
    loadAddon() {}
    open() {}
    on(name) { return (fn) => { this.handlers[name] = fn; }; }
    get onData() { return this.on("data"); }
    get onBinary() { return this.on("binary"); }
    get onResize() { return this.on("resize"); }
    get onTitleChange() { return this.on("title"); }
    get onBell() { return this.on("bell"); }
    get onSelectionChange() { return this.on("selection"); }
    attachCustomKeyEventHandler(fn) { this.keyHandler = fn; }
    write(data, done) { written.push(typeof data === "string" ? data : Array.from(data)); if (done) done(); }
    paste(text) { this.handlers.data("\x1b[200~" + text + "\x1b[201~"); }
    hasSelection() { return this.selection.length > 0; }
    getSelection() { return this.selection; }
    clearSelection() { this.selection = ""; }
    focus() {} blur() {} clear() {} reset() {} scrollToBottom() {} selectAll() {}
    resize(cols, rows) { this.cols = cols; this.rows = rows; }
  }
  const window = {
    NKTerm: core,
    Terminal: FakeTerminal,
    FitAddon: { FitAddon: class { proposeDimensions() { return { cols: 100, rows: 30 }; } fit() { lastTerminal.resize(100, 30); lastTerminal.handlers.resize({ cols: 100, rows: 30 }); } } },
    SearchAddon: { SearchAddon: class { onDidChangeResults(fn) { this.results = fn; } findNext() { this.results({ resultIndex: 0, resultCount: 3 }); } findPrevious() {} clearDecorations() {} } },
    Unicode11Addon: { Unicode11Addon: class {} },
    WebglAddon: { WebglAddon: class { constructor() { throw new Error("no WebGL"); } } },
    chrome: { webview: {
      postMessage: (m) => posted.push(JSON.parse(JSON.stringify(m))),
      addEventListener: (name, fn) => { listeners[name] = fn; },
    } },
    addEventListener() {},
  };
  const element = (id) => ({
    id, clientWidth: 800, clientHeight: 600, style: {},
    classList: { add() {}, remove() {} },
    addEventListener: (name, fn) => { hostListeners[name] = fn; },
  });
  const context = {
    window, self: window, console,
    document: {
      getElementById: element,
      documentElement: { style: { setProperty() {} } },
      fonts: { load: () => ({ then: (ok) => ok() }) },
    },
    ResizeObserver: class { observe() {} },
    requestAnimationFrame: (fn) => fn(),
    setTimeout: () => 0,
    atob: (s) => Buffer.from(s, "base64").toString("binary"),
    btoa: (s) => Buffer.from(s, "binary").toString("base64"),
  };
  context.globalThis = context;
  Object.assign(window, { atob: context.atob, btoa: context.btoa });
  vm.createContext(context);
  vm.runInContext(fs.readFileSync(path.join(assets, "terminal.js"), "utf8"), context);
  const send = (message) => listeners.message({ data: message });
  return { posted, send, written, hostListeners, term: () => lastTerminal };
}

test("the page says ready, then starts on init with the fitted size", () => {
  const page = loadPage();
  assert.deepEqual(page.posted[0], { type: "ready" });
  page.send({ type: "init", options: { fontSize: 14, fontFamily: "Consolas", theme: { background: "#151728" } } });
  const started = page.posted.find((m) => m.type === "started");
  assert.deepEqual(started, { type: "started", cols: 100, rows: 30, renderer: "dom" });
  assert.ok(page.posted.some((m) => m.type === "resize" && m.cols === 100));
});

test("output is written as bytes and acknowledged", () => {
  const page = loadPage();
  page.send({ type: "init", options: {} });
  page.send({ type: "output", data: Buffer.from("héllo").toString("base64") });
  assert.deepEqual(page.written.at(-1), Array.from(Buffer.from("héllo")));
  assert.deepEqual(page.posted.at(-1), { type: "ack", bytes: 6 });
});

test("typing, pasting and shortcuts reach C#", () => {
  const page = loadPage();
  page.send({ type: "init", options: {} });
  const term = page.term();
  term.handlers.data("ls\r");
  assert.deepEqual(page.posted.at(-1), { type: "input", data: "ls\r" });
  page.send({ type: "paste", text: "echo hi" });
  assert.deepEqual(page.posted.at(-1), { type: "input", data: "\x1b[200~echo hi\x1b[201~" });

  const prevented = { value: false };
  const event = Object.assign(key("KeyB", { ctrl: true, shift: true }), { preventDefault: () => { prevented.value = true; } });
  assert.equal(term.keyHandler(event), false);
  assert.ok(prevented.value);
  assert.deepEqual(page.posted.at(-1), { type: "shortcut", name: "broadcast" });

  const ctrlC = Object.assign(key("KeyC", { ctrl: true }), { preventDefault() {} });
  assert.equal(term.keyHandler(ctrlC), true, "Ctrl+C goes to xterm.js, which sends ^C");
});

test("Ctrl+Shift+C copies the selection; right click copies, then pastes", () => {
  const page = loadPage();
  page.send({ type: "init", options: { rightClick: "copyorpaste" } });
  const term = page.term();
  term.selection = "secret-free text";
  term.keyHandler(Object.assign(key("KeyC", { ctrl: true, shift: true }), { preventDefault() {} }));
  assert.deepEqual(page.posted.at(-1), { type: "copy", text: "secret-free text" });

  page.hostListeners.contextmenu({ preventDefault() {}, clientX: 1, clientY: 2 });
  assert.deepEqual(page.posted.at(-1), { type: "copy", text: "secret-free text" });
  assert.equal(term.selection, "", "a right-click copy clears the selection");
  page.hostListeners.contextmenu({ preventDefault() {}, clientX: 1, clientY: 2 });
  assert.deepEqual(page.posted.at(-1), { type: "shortcut", name: "paste" });
});

test("search reports results and the buffer can be read back", () => {
  const page = loadPage();
  page.send({ type: "init", options: {} });
  page.send({ type: "search", query: "err", direction: "next" });
  assert.deepEqual(page.posted.at(-1), { type: "searchResults", index: 0, count: 3 });
  page.send({ type: "getText", id: 7, lines: 50 });
  assert.deepEqual(page.posted.at(-1), { type: "bufferText", id: 7, text: "hello\n$ ls", line: "$ ls" });
});

test("a fixed size stops fitting until fit is asked for again", () => {
  const page = loadPage();
  page.send({ type: "init", options: {} });
  page.send({ type: "resizeTo", cols: 120, rows: 40 });
  assert.equal(page.term().cols, 120);
});

test("the bell flashes or rings as set", () => {
  const page = loadPage();
  page.send({ type: "init", options: { bell: "none" } });
  page.term().handlers.bell();
  assert.notEqual(page.posted.at(-1).type, "bell");
  page.send({ type: "options", options: { bell: "sound" } });
  page.term().handlers.bell();
  assert.deepEqual(page.posted.at(-1), { type: "bell" });
});

test("the cursor's line reads back with the rows it wrapped from", () => {
  const rows = [
    { text: "user@web:~$ echo aaaa", isWrapped: false },
    { text: "bbbb  ", isWrapped: true },
  ];
  const buffer = {
    type: "normal", baseY: 0, cursorY: 1, cursorX: 4,
    getLine: (i) => rows[i] && { isWrapped: rows[i].isWrapped, translateToString: () => rows[i].text },
  };
  assert.deepEqual(core.readLine(buffer), { before: "user@web:~$ echo aaaabbbb", after: "", alt: false });
  buffer.type = "alternate";
  assert.equal(core.readLine(buffer).alt, true);
  assert.equal(core.readLine(null), null);
});

test("only plain Tab, right arrow and Esc are held back while suggesting", () => {
  assert.equal(core.suggestionKey({ key: "Tab" }), "accept");
  assert.equal(core.suggestionKey({ key: "ArrowRight" }), "accept");
  assert.equal(core.suggestionKey({ key: "Escape" }), "dismiss");
  assert.equal(core.suggestionKey({ key: "Tab", shiftKey: true }), null);
  assert.equal(core.suggestionKey({ key: "Enter" }), null);
  assert.equal(core.suggestionKey({ key: "ArrowUp" }), null);
});
