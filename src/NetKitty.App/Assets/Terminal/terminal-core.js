// NetKitty terminal page: the pure parts, with no DOM and no xterm.js, so that node can test
// them (tests/NetKitty.Tests/Terminal/js). The page loads this before terminal.js; node
// requires it. Nothing here touches the bridge or the terminal.
(function (root, factory) {
  if (typeof module === "object" && module.exports) module.exports = factory();
  else root.NKTerm = factory();
})(typeof self !== "undefined" ? self : this, function () {
  "use strict";

  // ---- Base64 -------------------------------------------------------------------------
  // Output arrives from C# as base64, so that any byte survives the JSON bridge. atob gives a
  // binary string; this turns it into the bytes xterm.js parses as UTF-8.

  function base64ToBytes(text, decode) {
    var binary = (decode || globalThis.atob)(text || "");
    var bytes = new Uint8Array(binary.length);
    for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i) & 0xff;
    return bytes;
  }

  // A binary string from xterm.js's onBinary (mouse reports in X10 mode) to base64. Each
  // character is one byte.
  function binaryStringToBase64(text, encode) {
    var out = "";
    for (var i = 0; i < text.length; i++) out += String.fromCharCode(text.charCodeAt(i) & 0xff);
    return (encode || globalThis.btoa)(out);
  }

  // ---- Options ------------------------------------------------------------------------

  var CURSOR_STYLES = { block: "block", underline: "underline", bar: "bar" };

  // The settings C# sends, as xterm.js options. Unknown or missing values keep xterm's own
  // default rather than failing the page.
  function xtermOptions(settings) {
    var s = settings || {};
    var options = {};
    if (typeof s.fontFamily === "string" && s.fontFamily) options.fontFamily = s.fontFamily;
    if (typeof s.fontSize === "number" && s.fontSize >= 6 && s.fontSize <= 72) options.fontSize = s.fontSize;
    if (s.cursorStyle && CURSOR_STYLES[s.cursorStyle]) options.cursorStyle = CURSOR_STYLES[s.cursorStyle];
    if (typeof s.cursorBlink === "boolean") options.cursorBlink = s.cursorBlink;
    if (typeof s.scrollback === "number" && s.scrollback >= 0) options.scrollback = Math.min(Math.floor(s.scrollback), 1000000);
    if (typeof s.boldIsBright === "boolean") options.drawBoldTextInBrightColors = s.boldIsBright;
    if (s.theme && typeof s.theme === "object") options.theme = Object.assign({}, s.theme);
    if (typeof s.readOnly === "boolean") options.disableStdin = s.readOnly;
    return options;
  }

  // What the search addon draws, from the theme: the accent for the current match, the
  // selection colour for the others.
  function searchDecorations(theme) {
    var t = theme || {};
    var accent = t.cursor || "#2bc4b4";
    var other = t.selectionBackground || "#33365a";
    return {
      matchBackground: other,
      matchOverviewRuler: other,
      activeMatchBackground: accent,
      activeMatchBorder: accent,
      activeMatchColorOverviewRuler: accent,
    };
  }

  // ---- Keys ---------------------------------------------------------------------------
  // Keys the app takes before the shell sees them. WebView2 keeps keyboard focus, so the
  // host never gets these as accelerators: the page names them and hands them over.
  //
  // The Mac uses Command, which no shell sees. On Windows the same letters with Ctrl are
  // control characters the shell needs (Ctrl+W deletes a word, Ctrl+B is tmux's prefix,
  // Ctrl+D ends input), so by default the terminal takes them with Ctrl+Shift, as Windows
  // Terminal does. "ctrl" mode (Settings → Terminal) also takes the plain Ctrl letters,
  // as the Mac takes Command ones. Ctrl+C always stays with the shell.

  var ARROWS = { ArrowLeft: "left", ArrowRight: "right", ArrowUp: "up", ArrowDown: "down" };

  // Letters with Ctrl+Shift, in every mode.
  var CTRL_SHIFT = {
    c: "copy", v: "paste", a: "select-all", f: "find", t: "reopen-tab", w: "close-tab",
    k: "palette", j: "jump", b: "broadcast", s: "save-workspace", d: "split-right",
    r: "reconnect", l: "clear-screen",
  };
  // Plain Ctrl letters the app takes in "ctrl" mode only.
  var CTRL_MAC = {
    f: "find", w: "close-tab", k: "palette", j: "jump", b: "broadcast", s: "save-workspace",
    d: "split-right", r: "reconnect",
  };

  // `event` needs key, code, ctrlKey, shiftKey, altKey, metaKey. `mode` is "ctrl-shift"
  // (the default) or "ctrl". Returns the shortcut's name, or null for a key that goes to
  // the terminal.
  function shortcutFor(event, mode) {
    if (!event) return null;
    var ctrl = !!event.ctrlKey, shift = !!event.shiftKey, alt = !!event.altKey;
    if (event.metaKey) return null;
    var key = event.key || "";
    var code = event.code || "";
    var letter = code.indexOf("Key") === 0 ? code.slice(3).toLowerCase() : null;
    var digit = code.indexOf("Digit") === 0 ? code.slice(5) : null;

    if (ctrl && alt && !shift && ARROWS[key]) return "focus-" + ARROWS[key];
    if (ctrl && alt && shift && letter === "d") return "split-down";
    if (alt) return null; // AltGr arrives as Ctrl+Alt and types characters.

    if (ctrl && shift) {
      if (letter && CTRL_SHIFT[letter]) return CTRL_SHIFT[letter];
      if (key === "Tab") return "previous-tab";
      if (key === "Enter") return "maximize-pane";
      if (code === "Period") return "side-panel";
      return null;
    }
    if (ctrl) {
      if (letter === "t") return "new-tab";
      if (mode === "ctrl" && letter && CTRL_MAC[letter]) return CTRL_MAC[letter];
      if (digit && digit !== "0") return "tab-" + digit;
      if (key === "Tab") return "next-tab";
      if (key === "=" || key === "+" || code === "NumpadAdd") return "font-bigger";
      if (key === "-" || code === "NumpadSubtract") return "font-smaller";
      if (key === "0" || code === "Numpad0") return "font-reset";
      if (key === ",") return "settings";
      if (key === "Insert") return "copy";
      return null;
    }
    if (shift && key === "Insert") return "paste";
    return null;
  }

  // ---- Mouse --------------------------------------------------------------------------

  // What a right click does: copy a selection and clear it, else paste, as Windows Terminal
  // does. "menu" leaves it to the host's context menu.
  function rightClickAction(mode, hasSelection) {
    if (mode === "menu") return "menu";
    if (mode === "paste") return "paste";
    return hasSelection ? "copy" : "paste";
  }

  // ---- Output pacing ------------------------------------------------------------------
  // The page tells C# how many bytes xterm.js has parsed, so that C# keeps no more than a
  // window of output in flight. Acks are batched: one per this many bytes or per write that
  // leaves nothing pending.
  function AckCounter(threshold) {
    this.threshold = threshold || 65536;
    this.pending = 0;
  }
  // Returns the count to acknowledge now, or 0 to wait for more.
  AckCounter.prototype.parsed = function (bytes, queueEmpty) {
    this.pending += bytes;
    if (this.pending >= this.threshold || (queueEmpty && this.pending > 0)) {
      var n = this.pending;
      this.pending = 0;
      return n;
    }
    return 0;
  };

  // ---- Buffer text --------------------------------------------------------------------
  // The last `count` lines of the buffer as text, trailing blanks dropped, for the AI panel
  // and autocomplete. `getLine(i)` returns a line's text or null.
  function tailText(getLine, length, count) {
    var lines = [];
    var start = Math.max(0, length - Math.max(0, count | 0));
    for (var i = start; i < length; i++) {
      var line = getLine(i);
      lines.push(line == null ? "" : String(line).replace(/\s+$/, ""));
    }
    while (lines.length && lines[lines.length - 1] === "") lines.pop();
    return lines.join("\n");
  }

  // The text left of the cursor on its line, for autocomplete: what the user has typed after
  // the prompt, give or take the prompt itself.
  function lineBeforeCursor(lineText, cursorX) {
    if (lineText == null) return "";
    return String(lineText).slice(0, Math.max(0, cursorX | 0));
  }

  // ---- Autocomplete -------------------------------------------------------------------

  // The cursor's line as autocomplete reads it: the text before and after the cursor, with
  // the rows a long command wrapped from (up to four) in front. `buffer` is xterm.js's
  // active buffer (type, baseY, cursorX, cursorY, getLine(i) with isWrapped and
  // translateToString).
  function readLine(buffer) {
    if (!buffer) return null;
    var row = buffer.baseY + buffer.cursorY;
    var line = buffer.getLine(row);
    if (!line) return null;
    var text = line.translateToString(false);
    var column = Math.min(Math.max(0, buffer.cursorX), text.length);
    var before = text.slice(0, column);
    var after = text.slice(column).replace(/\s+$/, "");
    var current = row;
    var joined = 0;
    while (joined < 4 && current > 0) {
      var here = buffer.getLine(current);
      if (!here || !here.isWrapped) break;
      current--;
      joined++;
      var previous = buffer.getLine(current);
      before = (previous ? previous.translateToString(false) : "") + before;
    }
    return { before: before, after: after, alt: buffer.type === "alternate" };
  }

  // What a key does while suggestions show: "accept", "dismiss", or null to let it through.
  // Only plain Tab, → and Esc are held back, as on the Mac.
  function suggestionKey(event) {
    if (!event || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey) return null;
    if (event.key === "Tab" || event.key === "ArrowRight") return "accept";
    if (event.key === "Escape") return "dismiss";
    return null;
  }

  // ---- Messages -----------------------------------------------------------------------

  // Checks a message from C#. Returns it, or null for anything malformed; the page ignores
  // those rather than throwing inside the message handler.
  var KNOWN = {
    init: 1, options: 1, output: 1, text: 1, paste: 1, focus: 1, blur: 1, search: 1,
    searchClear: 1, selectAll: 1, clearSelection: 1, copy: 1, clear: 1, reset: 1,
    scrollToBottom: 1, fit: 1, getText: 1, resizeTo: 1, flash: 1, overlay: 1,
    readLine: 1, suggestions: 1, hideSuggestions: 1,
  };
  function parseMessage(data) {
    var message = data;
    if (typeof data === "string") {
      try { message = JSON.parse(data); } catch (e) { return null; }
    }
    if (!message || typeof message !== "object" || typeof message.type !== "string") return null;
    if (!KNOWN[message.type]) return null;
    if (message.type === "output" && typeof message.data !== "string") return null;
    if ((message.type === "text" || message.type === "paste") && typeof message.text !== "string") return null;
    if (message.type === "resizeTo" && !(message.cols > 0 && message.rows > 0)) return null;
    return message;
  }

  return {
    base64ToBytes: base64ToBytes,
    binaryStringToBase64: binaryStringToBase64,
    xtermOptions: xtermOptions,
    searchDecorations: searchDecorations,
    shortcutFor: shortcutFor,
    rightClickAction: rightClickAction,
    AckCounter: AckCounter,
    tailText: tailText,
    lineBeforeCursor: lineBeforeCursor,
    parseMessage: parseMessage,
    readLine: readLine,
    suggestionKey: suggestionKey,
  };
});
