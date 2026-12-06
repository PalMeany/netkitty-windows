// NetKitty terminal page: xterm.js wired to the C# host (TerminalView) through
// window.chrome.webview. Everything that can be tested without a browser is in
// terminal-core.js (NKTerm).
//
// C# → page (JSON):
//   init {options}            create the terminal; options as TerminalView sends them
//   options {options}         change them live (theme, font, size, cursor, ...)
//   output {data}             base64 bytes from the shell; acknowledged with "ack"
//   text {text}               local text, such as "--- reconnecting ---"
//   paste {text}              paste as the user would (bracketed paste when asked for)
//   focus / blur, fit, resizeTo {cols, rows}, clear, reset, scrollToBottom, selectAll,
//   clearSelection, copy, flash, search {query, direction, caseSensitive, regex,
//   wholeWord, incremental}, searchClear, getText {id, lines}
// Page → C#:
//   ready, started {cols, rows, renderer}, input {data}, binary {data: base64},
//   resize {cols, rows}, ack {bytes}, title {title}, bell, copy {text}, selection
//   {hasSelection}, shortcut {name}, contextMenu {x, y, hasSelection}, focus {focused},
//   searchResults {index, count}, bufferText {id, text, line}, renderer {name}, error {message}
(function () {
  "use strict";

  var core = window.NKTerm;
  var webview = window.chrome && window.chrome.webview;
  var host = document.getElementById("terminal");
  var flashLayer = document.getElementById("flash");

  var term = null;
  var fitAddon = null;
  var searchAddon = null;
  var webglAddon = null;
  var settings = {};
  var autoFit = true;
  var fitScheduled = false;
  var early = [];
  var writesInFlight = 0;
  var acks = new core.AckCounter(64 * 1024);
  var suggestionBox = document.getElementById("suggestions");
  var suggesting = null; // { count, selected } while suggestions show

  function post(message) {
    if (webview) webview.postMessage(message);
  }

  window.addEventListener("error", function (event) {
    post({ type: "error", message: String(event && event.message || "error") });
  });

  // ---- Creating ---------------------------------------------------------------------

  function create(options) {
    settings = options || {};
    var xtermOptions = core.xtermOptions(settings);
    xtermOptions.allowProposedApi = true; // unicode11 and search decorations need it
    xtermOptions.allowTransparency = false;
    xtermOptions.convertEol = false;
    xtermOptions.rightClickSelectsWord = false;
    xtermOptions.macOptionIsMeta = false;
    xtermOptions.windowsPty = undefined; // a remote shell, not ConPTY: no reflow hacks
    term = new window.Terminal(xtermOptions);

    fitAddon = new window.FitAddon.FitAddon();
    term.loadAddon(fitAddon);
    searchAddon = new window.SearchAddon.SearchAddon();
    term.loadAddon(searchAddon);
    var unicode = new window.Unicode11Addon.Unicode11Addon();
    term.loadAddon(unicode);
    term.unicode.activeVersion = "11";

    applyPageColors(settings.theme);
    term.open(host);
    loadRenderer();
    wire();

    whenFontReady(settings.fontFamily, settings.fontSize, function () {
      if (term.clearTextureAtlas) term.clearTextureAtlas();
      fitNow();
      post({ type: "started", cols: term.cols, rows: term.rows, renderer: webglAddon ? "webgl" : "dom" });
      var queued = early;
      early = [];
      queued.forEach(handle);
    });

    new ResizeObserver(scheduleFit).observe(host);
  }

  // The GPU renderer, or xterm.js's DOM renderer when WebGL is not there (a remote desktop
  // session, a blocked GPU) or its context is lost.
  function loadRenderer() {
    try {
      var addon = new window.WebglAddon.WebglAddon();
      addon.onContextLoss(function () {
        addon.dispose();
        webglAddon = null;
        post({ type: "renderer", name: "dom" });
      });
      term.loadAddon(addon);
      webglAddon = addon;
    } catch (e) {
      webglAddon = null;
    }
  }

  // Measuring cells before the font has loaded gives the fallback's metrics, so wait for
  // it, but never for long.
  function whenFontReady(family, size, done) {
    var finished = false;
    function finish() {
      if (finished) return;
      finished = true;
      done();
    }
    try {
      var first = String(family || "").split(",")[0].trim();
      if (first && document.fonts && document.fonts.load) {
        document.fonts.load((size || 14) + "px " + first).then(finish, finish);
        setTimeout(finish, 800);
        return;
      }
    } catch (e) { /* measure with what there is */ }
    finish();
  }

  function applyPageColors(theme) {
    if (!theme) return;
    var style = document.documentElement.style;
    if (theme.background) style.setProperty("--nk-bg", theme.background);
    if (theme.foreground) style.setProperty("--nk-fg", theme.foreground);
    if (theme.selectionBackground) style.setProperty("--nk-scroll", theme.selectionBackground);
    if (theme.cursor) style.setProperty("--nk-accent", theme.cursor);
  }

  // ---- Events to C# -------------------------------------------------------------------

  function wire() {
    term.onData(function (data) { post({ type: "input", data: data }); });
    term.onBinary(function (data) { post({ type: "binary", data: core.binaryStringToBase64(data) }); });
    term.onResize(function (size) { post({ type: "resize", cols: size.cols, rows: size.rows }); });
    term.onTitleChange(function (title) { post({ type: "title", title: String(title || "") }); });
    term.onBell(function () {
      if (settings.bell === "visual") flash();
      if (settings.bell !== "none") post({ type: "bell" });
    });
    term.onSelectionChange(function () { post({ type: "selection", hasSelection: term.hasSelection() }); });
    searchAddon.onDidChangeResults(function (results) {
      post({ type: "searchResults", index: results.resultIndex, count: results.resultCount });
    });

    // The shell reports its folder with OSC 7; autocomplete lists files from there.
    if (term.parser && term.parser.registerOscHandler) {
      term.parser.registerOscHandler(7, function (data) {
        post({ type: "cwd", data: String(data || "") });
        return false;
      });
    }

    term.attachCustomKeyEventHandler(function (event) {
      if (suggesting) {
        var held = core.suggestionKey(event);
        if (held) {
          if (event.type === "keydown") {
            post({ type: "suggestKey", key: held, index: suggesting.selected });
            hideSuggestions();
          }
          event.preventDefault();
          return false;
        }
      }
      var name = core.shortcutFor(event, settings.appKeys);
      if (!name) return true;
      if (event.type === "keydown") {
        if (name === "copy") copySelection(false);
        else if (name === "select-all") term.selectAll();
        else if (name === "clear-screen") term.clear();
        else post({ type: "shortcut", name: name });
      }
      event.preventDefault();
      return false;
    });

    host.addEventListener("contextmenu", function (event) {
      event.preventDefault();
      var action = core.rightClickAction(settings.rightClick, term.hasSelection());
      if (action === "copy") copySelection(true);
      else if (action === "paste") post({ type: "shortcut", name: "paste" });
      else post({ type: "contextMenu", x: event.clientX, y: event.clientY, hasSelection: term.hasSelection() });
    });

    host.addEventListener("mouseup", function (event) {
      if (event.button === 0 && settings.selectToCopy && term.hasSelection()) copySelection(false);
    });

    // A click in a pane focuses it in the workspace.
    var textarea = term.textarea;
    if (textarea) {
      textarea.addEventListener("focus", function () { post({ type: "focus", focused: true }); });
      textarea.addEventListener("blur", function () { post({ type: "focus", focused: false }); });
    }
  }

  function copySelection(clear) {
    if (!term.hasSelection()) return;
    post({ type: "copy", text: term.getSelection() });
    if (clear) term.clearSelection();
  }

  function flash() {
    flashLayer.classList.add("on");
    setTimeout(function () { flashLayer.classList.remove("on"); }, 90);
  }

  // ---- Fitting ------------------------------------------------------------------------

  function scheduleFit() {
    if (fitScheduled || !autoFit) return;
    fitScheduled = true;
    requestAnimationFrame(function () {
      fitScheduled = false;
      fitNow();
    });
  }

  function fitNow() {
    if (!term || !autoFit) return;
    // A hidden tab has no size; fitting it would shrink the shell to nothing.
    if (host.clientWidth < 4 || host.clientHeight < 4) return;
    var proposed = fitAddon.proposeDimensions();
    if (!proposed || !(proposed.cols > 1) || !(proposed.rows > 0)) return;
    if (proposed.cols !== term.cols || proposed.rows !== term.rows) fitAddon.fit();
  }

  // ---- Messages from C# ---------------------------------------------------------------

  function setOptions(options) {
    var next = core.xtermOptions(options);
    var fontChanged = (next.fontFamily && next.fontFamily !== term.options.fontFamily)
      || (next.fontSize && next.fontSize !== term.options.fontSize);
    Object.keys(options || {}).forEach(function (key) { settings[key] = options[key]; });
    Object.keys(next).forEach(function (key) { term.options[key] = next[key]; });
    if (next.theme) applyPageColors(next.theme);
    if (fontChanged) {
      whenFontReady(term.options.fontFamily, term.options.fontSize, function () {
        if (term.clearTextureAtlas) term.clearTextureAtlas();
        fitNow();
      });
    }
  }

  function write(base64) {
    var bytes = core.base64ToBytes(base64);
    if (!bytes.length) return;
    writesInFlight++;
    term.write(bytes, function () {
      writesInFlight--;
      var count = acks.parsed(bytes.length, writesInFlight === 0);
      if (count) post({ type: "ack", bytes: count });
    });
  }

  function search(message) {
    var query = String(message.query || "");
    if (!query) {
      searchAddon.clearDecorations();
      term.clearSelection();
      post({ type: "searchResults", index: -1, count: 0 });
      return;
    }
    var options = {
      caseSensitive: !!message.caseSensitive,
      regex: !!message.regex,
      wholeWord: !!message.wholeWord,
      incremental: !!message.incremental,
      decorations: core.searchDecorations(term.options.theme),
    };
    try {
      if (message.direction === "previous") searchAddon.findPrevious(query, options);
      else searchAddon.findNext(query, options);
    } catch (e) {
      // A regular expression that does not parse finds nothing.
      post({ type: "searchResults", index: -1, count: 0 });
    }
  }

  // ---- Autocomplete -------------------------------------------------------------------

  function cellSize() {
    var screen = host.querySelector(".xterm-screen");
    if (!screen || !term.cols || !term.rows) return null;
    return { width: screen.clientWidth / term.cols, height: screen.clientHeight / term.rows, left: screen.offsetLeft, top: screen.offsetTop };
  }

  function showSuggestions(message) {
    var items = Array.isArray(message.items) ? message.items : [];
    if (!items.length && !message.aiPending) return hideSuggestions();
    var cell = cellSize();
    var buffer = term.buffer.active;
    suggesting = { count: items.length, selected: Math.max(0, Math.min(message.selected | 0, items.length - 1)) };
    suggestionBox.textContent = "";
    items.forEach(function (item, index) {
      var row = document.createElement("div");
      row.className = "suggestion" + (index === suggesting.selected ? " selected" : "");
      var kind = document.createElement("span");
      kind.className = "kind";
      kind.textContent = String(item.source || "");
      var text = document.createElement("span");
      text.className = "text";
      text.textContent = String(item.text || "");
      row.appendChild(text);
      row.appendChild(kind);
      row.addEventListener("mousedown", function (event) {
        event.preventDefault();
        post({ type: "suggestKey", key: "accept", index: index });
        hideSuggestions();
      });
      suggestionBox.appendChild(row);
    });
    if (message.aiPending) {
      var thinking = document.createElement("div");
      thinking.className = "suggestion pending";
      thinking.textContent = "Asking AI…";
      suggestionBox.appendChild(thinking);
    }
    if (cell) {
      var hostBox = host.getBoundingClientRect();
      var x = hostBox.left + cell.left + buffer.cursorX * cell.width;
      var y = hostBox.top + cell.top + (buffer.cursorY + 1) * cell.height + 2;
      suggestionBox.style.left = Math.max(4, Math.min(x, window.innerWidth - 320)) + "px";
      suggestionBox.style.top = y + "px";
      suggestionBox.style.fontSize = (term.options.fontSize || 14) + "px";
      suggestionBox.style.fontFamily = term.options.fontFamily || "monospace";
    }
    suggestionBox.style.display = "block";
    // Above the cursor when there is no room below.
    if (cell && suggestionBox.offsetTop + suggestionBox.offsetHeight > window.innerHeight) {
      suggestionBox.style.top = Math.max(4, suggestionBox.offsetTop - suggestionBox.offsetHeight - cell.height - 4) + "px";
    }
  }

  function hideSuggestions() {
    suggesting = null;
    if (suggestionBox) {
      suggestionBox.style.display = "none";
      suggestionBox.textContent = "";
    }
  }

  function handle(message) {
    switch (message.type) {
      case "readLine": {
        var reading = core.readLine(term.buffer.active) || { before: "", after: "", alt: false };
        post({ type: "line", id: message.id, before: reading.before, after: reading.after, alt: reading.alt });
        break;
      }
      case "suggestions": showSuggestions(message); break;
      case "hideSuggestions": hideSuggestions(); break;
      case "output": write(message.data); break;
      case "text": term.write(message.text); break;
      case "paste": term.paste(message.text); break;
      case "options": setOptions(message.options); break;
      case "focus": term.focus(); break;
      case "blur": term.blur(); break;
      case "fit": autoFit = true; fitNow(); break;
      case "resizeTo": autoFit = false; term.resize(message.cols, message.rows); break;
      case "clear": term.clear(); break;
      case "reset": term.reset(); break;
      case "scrollToBottom": term.scrollToBottom(); break;
      case "selectAll": term.selectAll(); break;
      case "clearSelection": term.clearSelection(); break;
      case "copy": copySelection(false); break;
      case "flash": flash(); break;
      case "search": search(message); break;
      case "searchClear":
        searchAddon.clearDecorations();
        term.clearSelection();
        break;
      case "getText": {
        var buffer = term.buffer.active;
        var text = core.tailText(function (i) {
          var line = buffer.getLine(i);
          return line ? line.translateToString(true) : null;
        }, buffer.length, message.lines || 200);
        var cursorLine = buffer.getLine(buffer.baseY + buffer.cursorY);
        post({
          type: "bufferText",
          id: message.id,
          text: text,
          line: core.lineBeforeCursor(cursorLine ? cursorLine.translateToString(false) : "", buffer.cursorX),
        });
        break;
      }
    }
  }

  if (webview) {
    webview.addEventListener("message", function (event) {
      var message = core.parseMessage(event.data);
      if (!message) return;
      if (message.type === "init") {
        if (!term) create(message.options);
        return;
      }
      if (!term) {
        early.push(message);
        return;
      }
      handle(message);
    });
  }

  post({ type: "ready" });
})();
