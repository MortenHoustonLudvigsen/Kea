(function () {
  if (window.keaMarkdown) {
    return;
  }

  const QUOTE_SELECTOR = "blockquote, .gmail_quote, .gmail_extra, .gmail_quote_container";
  const SIGNATURE_SELECTOR = ".gmail_signature, [data-smartmail='gmail_signature'], .gmail_signature_prefix";
  const COMPOSE_SELECTOR = [
    'div[aria-label="Message Body"][contenteditable="true"]',
    'div[aria-label="Message Body"][contenteditable="plaintext-only"]',
    'div[aria-label="Meddelelsens tekst"][contenteditable="true"]',
    'div[aria-label="Meddelelsens tekst"][contenteditable="plaintext-only"]',
    'div[g_editable="true"][role="textbox"]',
    'div[role="textbox"][contenteditable="true"]'
  ].join(",");
  const BLOCK_HTML = /<(?:p|div|h[1-6]|ul|ol|li|table|blockquote|pre|hr)\b/i;

  const state = new WeakMap();
  let lastComposeRange = null;
  let htmlPolicy = undefined;

  function post(message) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(message);
    }
  }

  function isVisible(element) {
    if (!element) {
      return false;
    }
    const style = window.getComputedStyle(element);
    return style.display !== "none" && style.visibility !== "hidden" && element.getClientRects().length > 0;
  }

  function findComposeBody() {
    const active = document.activeElement;
    if (active) {
      const fromActive = active.closest && active.closest(COMPOSE_SELECTOR);
      if (fromActive && isVisible(fromActive)) {
        return fromActive;
      }
    }

    const nodes = Array.from(document.querySelectorAll(COMPOSE_SELECTOR)).filter(isVisible);
    return nodes.length ? nodes[nodes.length - 1] : null;
  }

  function closestCompose(node) {
    if (!node) {
      return null;
    }
    const element = node.nodeType === Node.ELEMENT_NODE ? node : node.parentElement;
    return element && element.closest ? element.closest(COMPOSE_SELECTOR) : null;
  }

  function rangeInCompose(range, compose) {
    if (!range || !compose) {
      return false;
    }
    return compose.contains(range.commonAncestorContainer) || range.commonAncestorContainer === compose;
  }

  function currentComposeRange(compose) {
    const selection = window.getSelection();
    if (selection && selection.rangeCount > 0 && !selection.isCollapsed) {
      const range = selection.getRangeAt(0);
      if (rangeInCompose(range, compose) && range.toString().trim()) {
        return range.cloneRange();
      }
    }

    if (lastComposeRange && rangeInCompose(lastComposeRange, compose) && lastComposeRange.toString().trim()) {
      try {
        return lastComposeRange.cloneRange();
      } catch (error) {
        lastComposeRange = null;
      }
    }

    return null;
  }

  function rememberSelection() {
    const compose = findComposeBody();
    const selection = window.getSelection();
    if (!compose || !selection || selection.rangeCount === 0) {
      return;
    }

    const range = selection.getRangeAt(0);
    if (!rangeInCompose(range, compose)) {
      return;
    }

    if (selection.isCollapsed || !range.toString().trim()) {
      lastComposeRange = null;
      return;
    }

    lastComposeRange = range.cloneRange();
  }

  function isDashSeparator(node) {
    if (!node || node.nodeType !== Node.ELEMENT_NODE) {
      return false;
    }
    const text = (node.textContent || "").replace(/\u00a0/g, " ").trim();
    return text === "--" || text === "-- ";
  }

  function nextElement(node) {
    let next = node ? node.nextSibling : null;
    while (next && next.nodeType === Node.TEXT_NODE && !next.textContent.trim()) {
      next = next.nextSibling;
    }
    return next;
  }

  function isSignatureDash(node) {
    if (!isDashSeparator(node)) {
      return false;
    }
    const next = nextElement(node);
    return !!(next && next.nodeType === Node.ELEMENT_NODE && (next.matches(SIGNATURE_SELECTOR) || next.querySelector(SIGNATURE_SELECTOR)));
  }

  function containsProtected(node) {
    if (!node || node.nodeType !== Node.ELEMENT_NODE) {
      return false;
    }
    if (node.matches(QUOTE_SELECTOR) || node.matches(SIGNATURE_SELECTOR) || isSignatureDash(node)) {
      return true;
    }
    return !!(node.querySelector(QUOTE_SELECTOR) || node.querySelector(SIGNATURE_SELECTOR));
  }

  function firstProtectedChild(compose) {
    return Array.from(compose.childNodes).find(containsProtected) || null;
  }

  function bodyNodes(compose) {
    return Array.from(compose.childNodes).filter(function (node) {
      return !containsProtected(node);
    });
  }

  function visibleText(node) {
    const host = document.createElement("div");
    host.style.cssText = "position:absolute;left:-9999px;top:0;white-space:pre-wrap;";
    host.appendChild(node);
    document.body.appendChild(host);
    const text = host.innerText || host.textContent || "";
    document.body.removeChild(host);
    return text.replace(/\u00a0/g, " ").replace(/\n{3,}/g, "\n\n").trimEnd();
  }

  function extractBodyMarkdown(compose) {
    const clone = compose.cloneNode(true);
    clone.querySelectorAll(QUOTE_SELECTOR + ", " + SIGNATURE_SELECTOR).forEach(function (node) {
      node.remove();
    });
    Array.from(clone.querySelectorAll("div, span, p")).forEach(function (node) {
      if (isSignatureDash(node)) {
        node.remove();
      }
    });
    return visibleText(clone);
  }

  function extractRangeMarkdown(range) {
    const holder = document.createElement("div");
    holder.appendChild(range.cloneContents());
    const text = visibleText(holder);
    return text || (range.toString() || "").replace(/\u00a0/g, " ").trimEnd();
  }

  function getHtmlPolicy() {
    if (htmlPolicy !== undefined) {
      return htmlPolicy;
    }
    htmlPolicy = null;
    if (!window.trustedTypes || typeof window.trustedTypes.createPolicy !== "function") {
      return htmlPolicy;
    }
    try {
      htmlPolicy = window.trustedTypes.createPolicy("kea-markdown", {
        createHTML: function (value) {
          return value;
        }
      });
    } catch (error) {
      htmlPolicy = null;
    }
    return htmlPolicy;
  }

  function parseWithInnerHtml(html) {
    const template = document.createElement("template");
    const policy = getHtmlPolicy();
    template.innerHTML = policy ? policy.createHTML(html) : html;
    return template.content;
  }

  function parseHtml(html) {
    const source = html || "";
    try {
      return parseWithInnerHtml(source);
    } catch (error) {
      return htmlToFragment(source);
    }
  }

  function htmlToFragment(html) {
    const fragment = document.createDocumentFragment();
    const wrapped = "<div>" + html + "</div>";
    const tokens = wrapped.match(/<\/?[^>]+>|[^<]+/g) || [];
    const stack = [document.createElement("div")];

    tokens.forEach(function (token) {
      if (token[0] !== "<") {
        stack[stack.length - 1].appendChild(document.createTextNode(decodeEntities(token)));
        return;
      }

      const closing = token[1] === "/";
      const nameMatch = token.match(/^<\/?\s*([a-zA-Z0-9]+)/);
      if (!nameMatch) {
        return;
      }
      const name = nameMatch[1].toLowerCase();
      if (closing) {
        if (stack.length > 1 && stack[stack.length - 1].nodeName.toLowerCase() === name) {
          const finished = stack.pop();
          stack[stack.length - 1].appendChild(finished);
        }
        return;
      }

      const element = document.createElement(name);
      const attrSource = token.replace(/^<\s*[a-zA-Z0-9]+/, "").replace(/\/?\s*>$/, "");
      const attrPattern = /([^\s=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+)))?/g;
      let match;
      while ((match = attrPattern.exec(attrSource))) {
        const attrName = match[1];
        if (!attrName || attrName === "/") {
          continue;
        }
        element.setAttribute(attrName, decodeEntities(match[2] || match[3] || match[4] || ""));
      }

      if (/\/>$/.test(token) || name === "br" || name === "hr" || name === "img") {
        stack[stack.length - 1].appendChild(element);
        return;
      }
      stack.push(element);
    });

    while (stack.length > 1) {
      const finished = stack.pop();
      stack[stack.length - 1].appendChild(finished);
    }

    const root = stack[0];
    while (root.firstChild) {
      fragment.appendChild(root.firstChild);
    }
    return fragment;
  }

  function decodeEntities(value) {
    return String(value || "")
      .replace(/&nbsp;/g, "\u00a0")
      .replace(/&lt;/g, "<")
      .replace(/&gt;/g, ">")
      .replace(/&quot;/g, '"')
      .replace(/&#39;/g, "'")
      .replace(/&amp;/g, "&");
  }

  function notifyInput(compose) {
    compose.dispatchEvent(new Event("input", { bubbles: true }));
  }

  function restore(compose) {
    const snapshot = state.get(compose);
    if (!snapshot || !snapshot.converted) {
      return false;
    }

    if (snapshot.mode === "selection" && snapshot.wrapper && snapshot.wrapper.parentNode) {
      const parent = snapshot.wrapper.parentNode;
      const restored = snapshot.originalFragment;
      parent.insertBefore(restored, snapshot.wrapper);
      parent.removeChild(snapshot.wrapper);
    } else {
      const marker = compose.querySelector("[data-kea-markdown-body='1']");
      const anchor = firstProtectedChild(compose);
      if (marker && marker.parentNode === compose) {
        compose.removeChild(marker);
      } else {
        bodyNodes(compose).forEach(function (node) {
          compose.removeChild(node);
        });
      }
      const original = snapshot.originalFragment;
      if (anchor && anchor.parentNode === compose) {
        compose.insertBefore(original, anchor);
      } else {
        compose.appendChild(original);
      }
    }

    snapshot.converted = false;
    snapshot.wrapper = null;
    lastComposeRange = null;
    notifyInput(compose);
    post({ type: "markdown-status", message: "Restored the original Markdown." });
    return true;
  }

  function applyHtml(compose, html) {
    const snapshot = state.get(compose);
    if (!snapshot) {
      return;
    }

    const fragment = parseHtml(html || "");
    if (snapshot.mode === "selection" && snapshot.range) {
      const range = snapshot.range;
      range.deleteContents();
      const wrapper = document.createElement(BLOCK_HTML.test(html || "") ? "div" : "span");
      wrapper.setAttribute("data-kea-markdown-region", "1");
      wrapper.appendChild(fragment);
      range.insertNode(wrapper);
      snapshot.wrapper = wrapper;
    } else {
      const body = document.createElement("div");
      body.setAttribute("data-kea-markdown-body", "1");
      body.appendChild(fragment);
      const anchor = firstProtectedChild(compose);
      bodyNodes(compose).forEach(function (node) {
        compose.removeChild(node);
      });
      if (anchor && anchor.parentNode === compose) {
        compose.insertBefore(body, anchor);
      } else {
        compose.appendChild(body);
      }
    }

    snapshot.converted = true;
    lastComposeRange = null;
    notifyInput(compose);
    post({ type: "markdown-status", message: "Converted Markdown to HTML." });
  }

  function toggle() {
    const compose = findComposeBody();
    if (!compose) {
      post({ type: "markdown-status", message: "Open a Gmail compose window, then toggle Markdown." });
      return;
    }

    if (restore(compose)) {
      return;
    }

    const range = currentComposeRange(compose);
    const markdown = range ? extractRangeMarkdown(range) : extractBodyMarkdown(compose);
    if (!markdown.trim()) {
      post({ type: "markdown-status", message: "The compose body is empty." });
      return;
    }

    const requestId = String(Date.now()) + "-" + Math.random().toString(16).slice(2);
    const snapshot = {
      converted: false,
      mode: range ? "selection" : "body",
      range: range,
      originalFragment: document.createDocumentFragment(),
      requestId: requestId,
      wrapper: null
    };

    if (range) {
      snapshot.originalFragment = range.cloneContents();
    } else {
      bodyNodes(compose).forEach(function (node) {
        snapshot.originalFragment.appendChild(node.cloneNode(true));
      });
    }

    state.set(compose, snapshot);
    post({
      type: "markdown-request",
      requestId: requestId,
      markdown: markdown
    });
  }

  function onHostMessage(event) {
    const data = event.data || {};
    if (data.type !== "markdown-apply" && data.type !== "markdown-error") {
      return;
    }

    const compose = findComposeBody();
    const nodes = Array.from(document.querySelectorAll(COMPOSE_SELECTOR));
    const match = (compose && state.get(compose) && state.get(compose).requestId === data.requestId)
      ? compose
      : nodes.find(function (node) {
        const item = state.get(node);
        return item && item.requestId === data.requestId;
      });
    if (!match) {
      return;
    }

    if (data.type === "markdown-error") {
      post({ type: "markdown-status", message: data.message || "Markdown conversion failed." });
      return;
    }

    try {
      applyHtml(match, data.html);
    } catch (error) {
      post({ type: "markdown-status", message: error && error.message ? error.message : "Markdown conversion failed." });
    }
  }

  document.addEventListener("selectionchange", rememberSelection);
  document.addEventListener("mouseup", rememberSelection, true);
  document.addEventListener("keyup", rememberSelection, true);

  document.addEventListener("keydown", function (event) {
    if (event.altKey && event.shiftKey && (event.key === "M" || event.key === "m" || event.code === "KeyM")) {
      event.preventDefault();
      event.stopPropagation();
      toggle();
    }
  }, true);

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", onHostMessage);
  }

  window.keaMarkdown = {
    toggle: toggle,
    findComposeBody: findComposeBody
  };
})();
